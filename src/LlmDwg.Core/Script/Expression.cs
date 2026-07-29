using System;
using System.Collections.Generic;
using System.Globalization;

namespace LlmDwg.Core.Script
{
    /// <summary>
    /// Expression evaluator for the llmdwg script language.
    /// Port of esc_dwg's <c>web/src/expression.js</c>.
    /// </summary>
    /// <remarks>
    /// The language understood here is arithmetic over numbers and points, and
    /// nothing else: no property access beyond <c>.x</c> and <c>.y</c>, no
    /// strings, no indexing, no assignment, and only whitelisted functions.
    ///
    /// The original was a hardening rewrite of a <c>new Function(...)</c>
    /// "sandbox" that reached every JS global. C# has no equivalent escape
    /// hatch, but the whitelist is kept for a second reason that still applies
    /// here: scripts are written by a language model, and a closed grammar means
    /// an unknown name is a diagnostic the repair loop can act on rather than a
    /// silently different drawing.
    ///
    /// <b>Porting notes — JavaScript semantics that C# does not share:</b>
    /// <list type="bullet">
    /// <item><c>Math.round</c> in JS is round-half-up (<c>Math.round(-1.5) === -1</c>),
    /// while <see cref="Math.Round(double)"/> is banker's rounding
    /// (<c>Math.Round(2.5) == 2</c>). Implemented as <c>Floor(x + 0.5)</c>.</item>
    /// <item>Identifier characters are spelled out as <c>[A-Za-z0-9_]</c>. .NET's
    /// <c>\w</c> matches Unicode letters, which would quietly admit Korean
    /// identifiers that the JS tokenizer rejects.</item>
    /// <item>Number parsing is pinned to <see cref="CultureInfo.InvariantCulture"/>.</item>
    /// </list>
    /// </remarks>
    public static class Expression
    {
        // ─── Whitelisted names ──────────────────────────────────────────────

        private static readonly Dictionary<string, double> Constants =
            new Dictionary<string, double>(StringComparer.Ordinal)
            {
                ["pi"] = Math.PI,
            };

        private delegate Value ScriptFunction(double[] args);

        /// <summary>Fixed-arity functions. -1 means variadic (one or more).</summary>
        private static readonly Dictionary<string, int> Arity =
            new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["abs"] = 1, ["round"] = 1, ["int"] = 1, ["float"] = 1,
                ["sin"] = 1, ["cos"] = 1, ["tan"] = 1,
                ["asin"] = 1, ["acos"] = 1, ["atan"] = 1,
                ["sqrt"] = 1, ["ceil"] = 1, ["floor"] = 1,
                ["radians"] = 1, ["degrees"] = 1,
                ["atan2"] = 2, ["Point"] = 2,
                ["min"] = -1, ["max"] = -1, ["hypot"] = -1,
            };

        private static readonly Dictionary<string, ScriptFunction> Functions =
            new Dictionary<string, ScriptFunction>(StringComparer.Ordinal)
            {
                ["abs"] = a => Num(Math.Abs(a[0])),
                // JS Math.round is round-half-up, not banker's rounding.
                ["round"] = a => Num(Math.Floor(a[0] + 0.5)),
                ["int"] = a => Num(Math.Truncate(a[0])),
                ["float"] = a => Num(a[0]),
                ["sin"] = a => Num(Math.Sin(a[0])),
                ["cos"] = a => Num(Math.Cos(a[0])),
                ["tan"] = a => Num(Math.Tan(a[0])),
                ["asin"] = a => Num(Math.Asin(a[0])),
                ["acos"] = a => Num(Math.Acos(a[0])),
                ["atan"] = a => Num(Math.Atan(a[0])),
                ["atan2"] = a => Num(Math.Atan2(a[0], a[1])),
                ["sqrt"] = a => Num(Math.Sqrt(a[0])),
                ["ceil"] = a => Num(Math.Ceiling(a[0])),
                ["floor"] = a => Num(Math.Floor(a[0])),
                ["radians"] = a => Num(a[0] * Math.PI / 180d),
                ["degrees"] = a => Num(a[0] * 180d / Math.PI),
                ["min"] = a => Num(Reduce(a, Math.Min, double.PositiveInfinity)),
                ["max"] = a => Num(Reduce(a, Math.Max, double.NegativeInfinity)),
                ["hypot"] = a => Num(Hypot(a)),
                ["Point"] = a => Value.FromPoint(a[0], a[1]),
            };

        private static Value Num(double d) => Value.FromNumber(d);

        private static double Reduce(double[] args, Func<double, double, double> fn, double seed)
        {
            double acc = seed;
            for (int i = 0; i < args.Length; i++)
            {
                acc = fn(acc, args[i]);
            }

            return acc;
        }

        private static double Hypot(double[] args)
        {
            double sum = 0d;
            for (int i = 0; i < args.Length; i++)
            {
                sum += args[i] * args[i];
            }

            return Math.Sqrt(sum);
        }

        // ─── Tokenizer ──────────────────────────────────────────────────────

        private enum TokenType
        {
            Number,
            Name,
            Op,
        }

        private readonly struct Token
        {
            public Token(TokenType type, string text, double number)
            {
                Type = type;
                Text = text;
                Number = number;
            }

            public TokenType Type { get; }

            /// <summary>Display form, used verbatim in diagnostics.</summary>
            public string Text { get; }

            public double Number { get; }
        }

        private const string Symbols = "+-*/%(),.";

        private static bool IsDigit(char c) => c >= '0' && c <= '9';

        private static bool IsIdentStart(char c) =>
            (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || c == '_';

        private static bool IsIdentPart(char c) => IsIdentStart(c) || IsDigit(c);

        private static List<Token> Tokenize(string src)
        {
            var tokens = new List<Token>();
            int i = 0;

            while (i < src.Length)
            {
                char c = src[i];

                if (c == ' ' || c == '\t')
                {
                    i++;
                    continue;
                }

                // Number, including a leading-dot form like .5
                if (IsDigit(c) || (c == '.' && i + 1 < src.Length && IsDigit(src[i + 1])))
                {
                    int j = i;
                    while (j < src.Length && (IsDigit(src[j]) || src[j] == '.'))
                    {
                        j++;
                    }

                    if (j < src.Length && (src[j] == 'e' || src[j] == 'E'))
                    {
                        int k = j + 1;
                        if (k < src.Length && (src[k] == '+' || src[k] == '-'))
                        {
                            k++;
                        }

                        if (k < src.Length && IsDigit(src[k]))
                        {
                            while (k < src.Length && IsDigit(src[k]))
                            {
                                k++;
                            }

                            j = k;
                        }
                    }

                    string text = src.Substring(i, j - i);
                    if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                        || double.IsNaN(value) || double.IsInfinity(value))
                    {
                        throw new ScriptError("Invalid number: " + text);
                    }

                    tokens.Add(new Token(
                        TokenType.Number, value.ToString("R", CultureInfo.InvariantCulture), value));
                    i = j;
                    continue;
                }

                if (IsIdentStart(c))
                {
                    int j = i;
                    while (j < src.Length && IsIdentPart(src[j]))
                    {
                        j++;
                    }

                    tokens.Add(new Token(TokenType.Name, src.Substring(i, j - i), 0d));
                    i = j;
                    continue;
                }

                if (c == '*' && i + 1 < src.Length && src[i + 1] == '*')
                {
                    tokens.Add(new Token(TokenType.Op, "**", 0d));
                    i += 2;
                    continue;
                }

                if (Symbols.IndexOf(c) >= 0)
                {
                    tokens.Add(new Token(TokenType.Op, c.ToString(), 0d));
                    i++;
                    continue;
                }

                throw new ScriptError("Unexpected character '" + c + "'");
            }

            return tokens;
        }

        // ─── Recursive-descent evaluator ────────────────────────────────────

        private sealed class Evaluator
        {
            private readonly List<Token> _tokens;
            private readonly IReadOnlyDictionary<string, Value> _scope;

            public Evaluator(List<Token> tokens, IReadOnlyDictionary<string, Value> scope)
            {
                _tokens = tokens;
                _scope = scope;
            }

            public int Position { get; private set; }

            public int Count => _tokens.Count;

            public Token TokenAt(int index) => _tokens[index];

            private bool TryPeek(out Token token)
            {
                if (Position < _tokens.Count)
                {
                    token = _tokens[Position];
                    return true;
                }

                token = default;
                return false;
            }

            private Token Next() => _tokens[Position++];

            private bool IsOp(string value) =>
                TryPeek(out Token t) && t.Type == TokenType.Op && t.Text == value;

            private void ExpectOp(string value)
            {
                if (!IsOp(value))
                {
                    string found = TryPeek(out Token t) ? "'" + t.Text + "'" : "end of expression";
                    throw new ScriptError("Expected '" + value + "' but found " + found);
                }

                Position++;
            }

            // additive := multiplicative (('+' | '-') multiplicative)*
            public Value ParseExpression()
            {
                Value left = ParseMultiplicative();
                while (IsOp("+") || IsOp("-"))
                {
                    string op = Next().Text;
                    double right = ParseMultiplicative().AsNumber();
                    double l = left.AsNumber();
                    left = Value.FromNumber(op == "+" ? l + right : l - right);
                }

                return left;
            }

            // multiplicative := unary (('*' | '/' | '%') unary)*
            private Value ParseMultiplicative()
            {
                Value left = ParseUnary();
                while (IsOp("*") || IsOp("/") || IsOp("%"))
                {
                    string op = Next().Text;
                    double right = ParseUnary().AsNumber();
                    double l = left.AsNumber();
                    if ((op == "/" || op == "%") && right == 0d)
                    {
                        throw new ScriptError("Division by zero");
                    }

                    left = Value.FromNumber(
                        op == "*" ? l * right : op == "/" ? l / right : l % right);
                }

                return left;
            }

            // unary := ('-' | '+') unary | power
            private Value ParseUnary()
            {
                if (IsOp("-") || IsOp("+"))
                {
                    string op = Next().Text;
                    double v = ParseUnary().AsNumber();
                    return Value.FromNumber(op == "-" ? -v : v);
                }

                return ParsePower();
            }

            // power := postfix ('**' unary)?   — right-associative, as in JS
            private Value ParsePower()
            {
                Value baseValue = ParsePostfix();
                if (IsOp("**"))
                {
                    Next();
                    return Value.FromNumber(Math.Pow(baseValue.AsNumber(), ParseUnary().AsNumber()));
                }

                return baseValue;
            }

            // postfix := primary ('.' ('x' | 'y'))*
            private Value ParsePostfix()
            {
                Value value = ParsePrimary();
                while (IsOp("."))
                {
                    Next();
                    if (Position >= _tokens.Count)
                    {
                        throw new ScriptError("Expected a property name after '.'");
                    }

                    Token prop = Next();
                    if (prop.Type != TokenType.Name)
                    {
                        throw new ScriptError("Expected a property name after '.'");
                    }

                    // The whitelist is the point of this method: no constructor,
                    // no arbitrary traversal.
                    if (prop.Text != "x" && prop.Text != "y")
                    {
                        throw new ScriptError(
                            "Unknown property '." + prop.Text + "' — only .x and .y exist");
                    }

                    if (!value.IsPoint)
                    {
                        throw new ScriptError(
                            "'." + prop.Text + "' can only be used on a point");
                    }

                    Point p = value.AsPoint();
                    value = Value.FromNumber(prop.Text == "x" ? p.X : p.Y);
                }

                return value;
            }

            // primary := NUMBER | '(' expression ')' | NAME | NAME '(' args ')'
            private Value ParsePrimary()
            {
                if (Position >= _tokens.Count)
                {
                    throw new ScriptError("Unexpected end of expression");
                }

                Token t = Next();

                if (t.Type == TokenType.Number)
                {
                    return Value.FromNumber(t.Number);
                }

                if (t.Type == TokenType.Op && t.Text == "(")
                {
                    Value v = ParseExpression();
                    ExpectOp(")");
                    return v;
                }

                if (t.Type == TokenType.Name)
                {
                    if (IsOp("("))
                    {
                        return ParseCall(t.Text);
                    }

                    // Scope before constants, matching JS: a variable named `pi`
                    // shadows the constant.
                    if (_scope.TryGetValue(t.Text, out Value scoped))
                    {
                        return scoped;
                    }

                    if (Constants.TryGetValue(t.Text, out double constant))
                    {
                        return Value.FromNumber(constant);
                    }

                    throw new ScriptError("Unknown name: " + t.Text);
                }

                throw new ScriptError("Unexpected '" + t.Text + "'");
            }

            private Value ParseCall(string name)
            {
                ExpectOp("(");
                var args = new List<Value>();
                if (!IsOp(")"))
                {
                    while (true)
                    {
                        args.Add(ParseExpression());
                        if (IsOp(","))
                        {
                            Next();
                            continue;
                        }

                        break;
                    }
                }

                ExpectOp(")");

                // Only whitelisted functions are callable — never a value from scope.
                if (!Functions.TryGetValue(name, out ScriptFunction fn))
                {
                    throw new ScriptError("Unknown function: " + name + "()");
                }

                // Arity is checked here, unlike the JS original which let a wrong
                // count through and produced NaN somewhere downstream. A precise
                // message costs nothing and is what the repair loop acts on.
                int expected = Arity[name];
                if (expected >= 0 && args.Count != expected)
                {
                    throw new ScriptError(
                        name + "() takes " + expected + " argument" + (expected == 1 ? "" : "s") +
                        ", got " + args.Count);
                }

                if (expected < 0 && args.Count == 0)
                {
                    throw new ScriptError(name + "() needs at least 1 argument");
                }

                var numbers = new double[args.Count];
                for (int i = 0; i < args.Count; i++)
                {
                    numbers[i] = args[i].AsNumber();
                }

                return fn(numbers);
            }
        }

        // ─── Entry point ────────────────────────────────────────────────────

        /// <summary>Evaluate a single expression against a variable scope.</summary>
        /// <param name="expr">The expression source.</param>
        /// <param name="scope">Variables by name; values are numbers or points.</param>
        /// <exception cref="ScriptError">The expression is malformed or references an unknown name.</exception>
        public static Value Evaluate(string expr, IReadOnlyDictionary<string, Value> scope)
        {
            string src = (expr ?? string.Empty).Trim();
            if (src.Length == 0)
            {
                throw new ScriptError("Empty expression");
            }

            List<Token> tokens = Tokenize(src);
            var ev = new Evaluator(tokens, scope);
            Value value = ev.ParseExpression();

            if (ev.Position < ev.Count)
            {
                throw new ScriptError(
                    "Unexpected '" + ev.TokenAt(ev.Position).Text + "' after end of expression");
            }

            return value;
        }

        /// <summary>Convenience overload for an expression with no variables.</summary>
        public static Value Evaluate(string expr) =>
            Evaluate(expr, new Dictionary<string, Value>(StringComparer.Ordinal));
    }
}
