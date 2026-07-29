using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace LlmDwg.Core.Script
{
    /// <summary>The outcome of parsing a script: resolved geometry plus per-line faults.</summary>
    public sealed class ScriptParseResult
    {
        public ScriptParseResult(
            IReadOnlyList<EntityDef> entities,
            IReadOnlyList<ScriptDiagnostic> errors,
            MetaHeader header)
        {
            Entities = entities;
            Errors = errors;
            Header = header;
        }

        public IReadOnlyList<EntityDef> Entities { get; }

        public IReadOnlyList<ScriptDiagnostic> Errors { get; }

        /// <summary>
        /// The script's declaration block. Empty for a plain script — every
        /// script has a header, most just declare nothing in it.
        /// </summary>
        public MetaHeader Header { get; }

        /// <summary>
        /// True when the script both parsed cleanly and drew something. The agent
        /// loop uses exactly this condition: a script that parses but emits no
        /// geometry is a failed generation, not a success.
        /// </summary>
        public bool Ok => Errors.Count == 0 && Entities.Count > 0;
    }

    /// <summary>
    /// Parses llmdwg script text into <see cref="EntityDef"/> geometry.
    /// Port of esc_dwg's <c>web/src/script-parser.js</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A parse failure is never fatal: bad lines are collected as
    /// <see cref="ScriptDiagnostic"/> and the rest of the script still runs. That
    /// is what makes the parser usable as the verifier in the generate-repair
    /// loop — the model gets every problem in one round trip instead of one per
    /// attempt.
    /// </para>
    /// <para>
    /// <b>Intentional divergences from the JavaScript original.</b> Each replaces
    /// a silent failure with a diagnostic. The JS behaviour produced NaN
    /// coordinates or missing geometry with no error, which costs the repair loop
    /// an entire round trip to notice — and sometimes never notices at all:
    /// </para>
    /// <list type="bullet">
    /// <item>Calling a function with the wrong number of arguments is an error
    /// (JS ignored extras and passed <c>undefined</c> for missing ones).</item>
    /// <item><c>q = p1, p2</c> where both are points is an error (JS produced
    /// <c>Point(NaN, NaN)</c> via <c>Number(Point)</c>).</item>
    /// <item>A polyline with fewer than two points is an error (JS dropped the
    /// command without reporting anything).</item>
    /// <item>A zero or negative radius, text height, or donut inner diameter is
    /// an error (JS emitted a degenerate entity; AutoCAD rejects it later, with
    /// no line number to report).</item>
    /// </list>
    /// <para>
    /// Everything else — including the exact wording of every message, which the
    /// model reads — is unchanged.
    /// </para>
    /// </remarks>
    public static class ScriptParser
    {
        // ─── Text alignment ─────────────────────────────────────────────────

        private readonly struct Align
        {
            public Align(HorizontalAlign h, VerticalAlign v)
            {
                H = h;
                V = v;
            }

            public HorizontalAlign H { get; }

            public VerticalAlign V { get; }
        }

        private static readonly Dictionary<string, Align> AlignMap =
            new Dictionary<string, Align>(StringComparer.Ordinal)
            {
                ["LB"] = new Align(HorizontalAlign.Left, VerticalAlign.Bottom),
                ["CB"] = new Align(HorizontalAlign.Center, VerticalAlign.Bottom),
                ["RB"] = new Align(HorizontalAlign.Right, VerticalAlign.Bottom),
                ["LM"] = new Align(HorizontalAlign.Left, VerticalAlign.Middle),
                ["CM"] = new Align(HorizontalAlign.Center, VerticalAlign.Middle),
                ["RM"] = new Align(HorizontalAlign.Right, VerticalAlign.Middle),
                ["LT"] = new Align(HorizontalAlign.Left, VerticalAlign.Top),
                ["CT"] = new Align(HorizontalAlign.Center, VerticalAlign.Top),
                ["RT"] = new Align(HorizontalAlign.Right, VerticalAlign.Top),
                ["L"] = new Align(HorizontalAlign.Left, VerticalAlign.Bottom),
                ["C"] = new Align(HorizontalAlign.Center, VerticalAlign.Bottom),
                ["R"] = new Align(HorizontalAlign.Right, VerticalAlign.Bottom),
            };

        // Two-character keys must precede the one-character ones, or `LB` matches
        // as `L` and leaves a stray `B`. This is the JS `sort by length desc`
        // expressed as a literal.
        private const string AlignKeys = "LB|CB|RB|LM|CM|RM|LT|CT|RT|L|C|R";

        private static readonly Regex TextWithAlign = new Regex(
            @"^text\s+(.+?)\s+(" + AlignKeys + @")\s+(\S+)\s+""(.+?)""\s*$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex TextAlignNoHeight = new Regex(
            @"^text\s+(.+?)\s+(" + AlignKeys + @")\s+""(.+?)""\s*$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex TextPlain = new Regex(
            @"^text\s+(.+?)\s+(\S+)\s+""(.+?)""\s*$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // `\w` is spelled out: .NET's \w matches Unicode letters, so `가 = 5`
        // would be accepted here but rejected by the expression tokenizer.
        private static readonly Regex Assignment = new Regex(
            @"^([A-Za-z_][A-Za-z0-9_]*)\s*=\s*(.+)$",
            RegexOptions.CultureInvariant);

        private static readonly Regex ParenPoint = new Regex(
            @"^\((.+)\)$", RegexOptions.CultureInvariant);

        private static readonly char[] Whitespace = { ' ', '\t' };

        // ─── Helpers ────────────────────────────────────────────────────────

        /// <summary>
        /// Drop a trailing <c>#</c> comment, ignoring any '#' inside a quoted string.
        /// </summary>
        /// <remarks>
        /// Models write <c>rect p1 p3   # top flange</c> no matter how firmly the
        /// spec says comments must own their line, and rejecting that is pointless
        /// strictness.
        /// </remarks>
        internal static string StripComment(string line)
        {
            bool inQuote = false;
            for (int i = 0; i < line.Length; i++)
            {
                char ch = line[i];
                if (ch == '"')
                {
                    inQuote = !inQuote;
                }
                else if (ch == '#' && !inQuote)
                {
                    return line.Substring(0, i);
                }
            }

            return line;
        }

        /// <summary>Split a string on top-level commas — those outside any parentheses.</summary>
        internal static List<string> SplitCommaTop(string s)
        {
            int depth = 0;
            var parts = new List<string>();
            var cur = new StringBuilder();

            foreach (char ch in s)
            {
                if (ch == '(')
                {
                    depth++;
                    cur.Append(ch);
                }
                else if (ch == ')')
                {
                    depth--;
                    cur.Append(ch);
                }
                else if (ch == ',' && depth == 0)
                {
                    parts.Add(cur.ToString());
                    cur.Clear();
                }
                else
                {
                    cur.Append(ch);
                }
            }

            parts.Add(cur.ToString());
            return parts;
        }

        /// <summary>Split an argument string on whitespace, keeping parenthesised groups whole.</summary>
        internal static List<string> TokeniseArgs(string argsStr)
        {
            var tokens = new List<string>();
            string s = argsStr.Trim();
            int i = 0;

            while (i < s.Length)
            {
                if (s[i] == '(')
                {
                    int depth = 1;
                    int j = i + 1;
                    while (j < s.Length && depth > 0)
                    {
                        if (s[j] == '(')
                        {
                            depth++;
                        }
                        else if (s[j] == ')')
                        {
                            depth--;
                        }

                        j++;
                    }

                    tokens.Add(s.Substring(i, j - i));
                    i = j;
                }
                else if (s[i] == ' ' || s[i] == '\t')
                {
                    i++;
                }
                else
                {
                    int j = i;
                    while (j < s.Length && s[j] != ' ' && s[j] != '\t' && s[j] != '(')
                    {
                        j++;
                    }

                    tokens.Add(s.Substring(i, j - i));
                    i = j;
                }
            }

            return tokens;
        }

        /// <summary>Resolve a single point token — either <c>(expr, expr)</c> or a named point.</summary>
        private static Point ResolvePoint(string token, IReadOnlyDictionary<string, Value> variables)
        {
            token = token.Trim();

            Match m = ParenPoint.Match(token);
            if (m.Success)
            {
                List<string> parts = SplitCommaTop(m.Groups[1].Value);
                if (parts.Count != 2)
                {
                    throw new ScriptError(
                        "Expected 2 coordinates, got " + parts.Count + ": " + token);
                }

                double x = Expression.Evaluate(parts[0].Trim(), variables).AsNumber();
                double y = Expression.Evaluate(parts[1].Trim(), variables).AsNumber();
                return new Point(x, y);
            }

            Value val = Expression.Evaluate(token, variables);
            if (val.IsPoint)
            {
                return val.AsPoint();
            }

            // Reported against the token the author wrote, not the value it
            // evaluated to — that is what they need to go and fix.
            throw new ScriptError("Not a point: " + token);
        }

        private static List<Point> ParsePointArgs(string argsStr, IReadOnlyDictionary<string, Value> variables)
        {
            List<string> tokens = TokeniseArgs(argsStr);
            var points = new List<Point>(tokens.Count);
            foreach (string t in tokens)
            {
                points.Add(ResolvePoint(t, variables));
            }

            return points;
        }

        /// <summary>
        /// Peel a leading point off an argument string, returning it plus the
        /// remaining whitespace-separated tokens.
        /// </summary>
        private static void ExtractPointAndRest(
            string remainder,
            IReadOnlyDictionary<string, Value> variables,
            out Point point,
            out string[] rest)
        {
            remainder = remainder.Trim();

            if (remainder.StartsWith("(", StringComparison.Ordinal))
            {
                int depth = 1;
                int j = 1;
                while (j < remainder.Length && depth > 0)
                {
                    if (remainder[j] == '(')
                    {
                        depth++;
                    }
                    else if (remainder[j] == ')')
                    {
                        depth--;
                    }

                    j++;
                }

                point = ResolvePoint(remainder.Substring(0, j), variables);
                rest = remainder.Substring(j).Trim()
                    .Split(Whitespace, StringSplitOptions.RemoveEmptyEntries);
                return;
            }

            string[] parts = remainder.Split(Whitespace, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
            {
                throw new ScriptError("Empty expression");
            }

            point = ResolvePoint(parts[0], variables);
            rest = new string[parts.Length - 1];
            Array.Copy(parts, 1, rest, 0, rest.Length);
        }

        private static double Eval(string expr, IReadOnlyDictionary<string, Value> variables) =>
            Expression.Evaluate(expr, variables).AsNumber();

        /// <summary>
        /// Reject a size that geometry cannot be built from.
        /// </summary>
        /// <remarks>
        /// Another divergence from the JS original, in the same direction as the
        /// rest: <c>circle p 0</c> and <c>circle p -5</c> were accepted there and
        /// became a degenerate or invalid DXF entity. AutoCAD rejects them at
        /// construction, so without this the failure would surface as a
        /// mid-transaction exception naming no line number — useless both to the
        /// user and to the repair loop.
        /// </remarks>
        private static double RequirePositive(double value, string what)
        {
            if (value <= 0d)
            {
                throw new ScriptError(what + " must be greater than 0, got " + FormatNumber(value));
            }

            return value;
        }

        // ─── Main parser ────────────────────────────────────────────────────

        /// <summary>Parse a script into geometry plus per-line diagnostics.</summary>
        public static ScriptParseResult Parse(string script) => Parse(script, null);

        /// <summary>
        /// Parse a script, binding its declared <c>#param</c> inputs to the
        /// supplied values.
        /// </summary>
        /// <remarks>
        /// This is the "registered template" path: the caller supplies sizes and
        /// the drawing commands are executed untouched. A name that the template
        /// never declared is reported rather than ignored — silently dropping it
        /// would produce a correct-looking drawing at the wrong size, which is
        /// the one failure nobody catches by looking.
        /// </remarks>
        /// <param name="script">Template or plain script source.</param>
        /// <param name="parameterOverrides">
        /// Values to bind, by parameter name. Null or empty uses every declared
        /// default.
        /// </param>
        public static ScriptParseResult Parse(
            string script, IReadOnlyDictionary<string, double>? parameterOverrides)
        {
            var variables = new Dictionary<string, Value>(StringComparer.Ordinal);
            var entities = new List<EntityDef>();
            var errors = new List<ScriptDiagnostic>();

            MetaHeader header = MetaHeader.Parse(script);
            foreach (ScriptDiagnostic headerError in header.Errors)
            {
                errors.Add(headerError);
            }

            var declared = new HashSet<string>(StringComparer.Ordinal);
            foreach (TemplateParameter parameter in header.Parameters)
            {
                declared.Add(parameter.Name);
                variables[parameter.Name] = Value.FromNumber(parameter.DefaultValue);
            }

            if (parameterOverrides != null)
            {
                foreach (KeyValuePair<string, double> supplied in parameterOverrides)
                {
                    TemplateParameter? match = header.Find(supplied.Key);
                    if (match == null)
                    {
                        string known = header.Parameters.Count == 0
                            ? "this script declares none"
                            : "declared: " + header.ParameterNameList();
                        errors.Add(new ScriptDiagnostic(0,
                            "unknown parameter '" + supplied.Key + "' (" + known + ")"));
                        continue;
                    }

                    if (double.IsNaN(supplied.Value) || double.IsInfinity(supplied.Value))
                    {
                        errors.Add(new ScriptDiagnostic(match.Line,
                            "parameter '" + supplied.Key + "' must be a finite number"));
                        continue;
                    }

                    variables[supplied.Key] = Value.FromNumber(supplied.Value);
                }
            }

            string[] lines = (script ?? string.Empty).Replace("\r\n", "\n").Split('\n');

            for (int idx = 0; idx < lines.Length; idx++)
            {
                int lineNo = idx + 1;
                string line = StripComment(lines[idx]).Trim();
                if (line.Length == 0)
                {
                    continue;
                }

                try
                {
                    string[] head = line.Split(Whitespace, StringSplitOptions.RemoveEmptyEntries);
                    string cmdWord = head[0].ToLowerInvariant();

                    switch (cmdWord)
                    {
                        // ── line ────────────────────────────────────────────
                        case "line":
                        {
                            List<Point> pts = ParsePointArgs(line.Substring(4), variables);
                            if (pts.Count < 2)
                            {
                                throw new ScriptError(
                                    "line expects at least 2 points, got " + pts.Count);
                            }

                            for (int i = 0; i < pts.Count - 1; i++)
                            {
                                entities.Add(new LineDef(pts[i], pts[i + 1]));
                            }

                            continue;
                        }

                        // ── circle ──────────────────────────────────────────
                        case "circle":
                        {
                            ExtractPointAndRest(line.Substring(6), variables,
                                out Point center, out string[] rest);
                            double radius = RequirePositive(
                                Eval(string.Join(" ", rest), variables), "circle radius");
                            entities.Add(new CircleDef(center, radius));
                            continue;
                        }

                        // ── arc ─────────────────────────────────────────────
                        case "arc":
                        {
                            ExtractPointAndRest(line.Substring(3), variables,
                                out Point center, out string[] rest);
                            if (rest.Length != 3)
                            {
                                throw new ScriptError(
                                    "arc expects: arc <pt> <radius> <startAngle> <endAngle>");
                            }

                            double radius = RequirePositive(Eval(rest[0], variables), "arc radius");
                            double sa = Eval(rest[1], variables);
                            double ea = Eval(rest[2], variables);
                            entities.Add(new ArcDef(center, radius, sa, ea));
                            continue;
                        }

                        // ── rect ────────────────────────────────────────────
                        case "rect":
                        {
                            List<Point> pts = ParsePointArgs(line.Substring(4), variables);
                            if (pts.Count != 2)
                            {
                                throw new ScriptError("rect expects 2 points, got " + pts.Count);
                            }

                            entities.Add(new RectDef(pts[0], pts[1]));
                            continue;
                        }

                        // ── polyline / pline (open), polygon (closed) ───────
                        case "polyline":
                        case "pline":
                        case "polygon":
                        {
                            bool closed = cmdWord == "polygon";
                            int minimum = closed ? 3 : 2;

                            List<Point> pts = ParsePointArgs(line.Substring(cmdWord.Length), variables);
                            if (pts.Count < minimum)
                            {
                                // Divergence from JS for the open forms, which
                                // dropped the command in silence. See the class
                                // remarks.
                                throw new ScriptError(
                                    cmdWord + " expects at least " + minimum + " points, got " +
                                    pts.Count);
                            }

                            entities.Add(new PolylineDef(pts, closed));
                            continue;
                        }

                        // ── donut ───────────────────────────────────────────
                        case "donut":
                        {
                            ExtractPointAndRest(line.Substring(5), variables,
                                out Point center, out string[] rest);
                            if (rest.Length != 2)
                            {
                                throw new ScriptError(
                                    "donut expects: donut <center> <innerDia> <outerDia>");
                            }

                            double innerD = Eval(rest[0], variables);
                            double outerD = Eval(rest[1], variables);

                            // Inner may be exactly 0 — that is a filled dot, and a
                            // legitimate thing to want.
                            if (innerD < 0d)
                            {
                                throw new ScriptError(
                                    "donut inner diameter must not be negative, got " +
                                    FormatNumber(innerD));
                            }

                            if (outerD <= innerD)
                            {
                                throw new ScriptError(
                                    "outer diameter must be greater than inner diameter");
                            }

                            entities.Add(new DonutDef(center, innerD, outerD));
                            continue;
                        }

                        // ── solid ───────────────────────────────────────────
                        case "solid":
                        {
                            List<Point> pts = ParsePointArgs(line.Substring(5), variables);
                            if (pts.Count != 3 && pts.Count != 4)
                            {
                                throw new ScriptError(
                                    "solid expects 3 or 4 points, got " + pts.Count);
                            }

                            entities.Add(new SolidDef(pts));
                            continue;
                        }

                        // ── text ────────────────────────────────────────────
                        case "text":
                        {
                            entities.Add(ParseText(line, variables));
                            continue;
                        }

                        // ── hdim / ldim / adim ──────────────────────────────
                        case "hdim":
                        case "ldim":
                        case "adim":
                        {
                            entities.Add(ParseDimension(cmdWord, line, variables));
                            continue;
                        }
                    }

                    // ── variable / point assignment ─────────────────────────
                    Match assign = Assignment.Match(line);
                    if (assign.Success)
                    {
                        string varName = assign.Groups[1].Value;
                        string exprStr = assign.Groups[2].Value.Trim();

                        // A body that reassigns its own #param defeats every
                        // override silently: the caller sets B, the script
                        // overwrites it, and the drawing comes out the default
                        // size with nothing to show why.
                        if (declared.Contains(varName))
                        {
                            errors.Add(new ScriptDiagnostic(lineNo,
                                "'" + varName + "' is declared with #param and cannot be " +
                                "reassigned in the body — use a different name for the " +
                                "derived value"));
                            continue;
                        }

                        // Point assignment: two comma-separated scalar expressions.
                        List<string> parts = SplitCommaTop(exprStr);
                        if (parts.Count == 2)
                        {
                            try
                            {
                                double px = Eval(parts[0].Trim(), variables);
                                double py = Eval(parts[1].Trim(), variables);
                                variables[varName] = Value.FromPoint(px, py);
                                continue;
                            }
                            catch (ScriptError)
                            {
                                // Fall through to the scalar form. JS coerced a
                                // failed component with Number(), silently
                                // yielding Point(NaN, NaN); here the scalar
                                // attempt below reports the real problem.
                            }
                        }

                        variables[varName] = Expression.Evaluate(exprStr, variables);
                        continue;
                    }

                    errors.Add(new ScriptDiagnostic(lineNo, "Unknown command: " + line));
                }
                catch (ScriptError e)
                {
                    errors.Add(new ScriptDiagnostic(lineNo, e.Message));
                }
            }

            return new ScriptParseResult(entities, errors, header);
        }

        private static TextDef ParseText(string line, IReadOnlyDictionary<string, Value> variables)
        {
            // With alignment: text <pt> AL height "content"
            Match m = TextWithAlign.Match(line);
            if (m.Success)
            {
                Point pos = ResolvePoint(m.Groups[1].Value, variables);
                Align align = AlignMap[m.Groups[2].Value.ToUpperInvariant()];
                double height = RequirePositive(Eval(m.Groups[3].Value, variables), "text height");
                return new TextDef(pos, height, m.Groups[4].Value, align.H, align.V);
            }

            // Alignment given but height omitted. Caught explicitly, because
            // otherwise this falls through to the no-align form and reports a
            // baffling "Unknown name: CM".
            Match noHeight = TextAlignNoHeight.Match(line);
            if (noHeight.Success)
            {
                throw new ScriptError(
                    "text is missing its height: text " + noHeight.Groups[1].Value + " " +
                    noHeight.Groups[2].Value + " <height> \"" + noHeight.Groups[3].Value + "\"");
            }

            // Without alignment: text <pt> height "content"
            Match plain = TextPlain.Match(line);
            if (plain.Success)
            {
                Point pos = ResolvePoint(plain.Groups[1].Value, variables);
                double height = RequirePositive(Eval(plain.Groups[2].Value, variables), "text height");
                Align def = AlignMap["LB"];
                return new TextDef(pos, height, plain.Groups[3].Value, def.H, def.V);
            }

            throw new ScriptError(
                "text syntax: text <point> [LB|CB|RB|LM|CM|RM|LT|CT|RT|L|C|R] height \"content\"");
        }

        /// <summary>
        /// Parse <c>hdim</c> / <c>ldim</c> / <c>adim</c>, all of which take
        /// <c>&lt;pt1&gt; &lt;pt2&gt; &lt;offset&gt;</c>. How the offset is
        /// interpreted differs per command and is resolved by the CAD backend,
        /// which needs the raw points anyway.
        /// </summary>
        private static DimensionDef ParseDimension(
            string cmdWord, string line, IReadOnlyDictionary<string, Value> variables)
        {
            List<string> tokens = TokeniseArgs(line.Substring(cmdWord.Length));
            if (tokens.Count != 3)
            {
                throw new ScriptError(
                    cmdWord + " expects: " + cmdWord + " <pt1> <pt2> <offset>, got " +
                    tokens.Count + " arguments");
            }

            Point p1 = ResolvePoint(tokens[0], variables);
            Point p2 = ResolvePoint(tokens[1], variables);

            Value offsetValue = Expression.Evaluate(tokens[2], variables);
            if (offsetValue.IsPoint || double.IsNaN(offsetValue.RawNumber) ||
                double.IsInfinity(offsetValue.RawNumber))
            {
                throw new ScriptError(cmdWord + " offset must be a number");
            }

            double offset = offsetValue.RawNumber;

            DimensionKind kind =
                cmdWord == "hdim" ? DimensionKind.Horizontal :
                cmdWord == "ldim" ? DimensionKind.Vertical :
                DimensionKind.Aligned;

            // A dimension whose two points collapse along the measured direction
            // has no geometry. Rejected here, where the line number is known,
            // rather than left for the renderer to shrug at.
            double span =
                kind == DimensionKind.Horizontal ? Math.Abs(p2.X - p1.X) :
                kind == DimensionKind.Vertical ? Math.Abs(p2.Y - p1.Y) :
                Math.Sqrt(((p2.X - p1.X) * (p2.X - p1.X)) + ((p2.Y - p1.Y) * (p2.Y - p1.Y)));

            if (span == 0d)
            {
                string what =
                    kind == DimensionKind.Horizontal ? "horizontal " :
                    kind == DimensionKind.Vertical ? "vertical " : string.Empty;
                throw new ScriptError(
                    cmdWord + " measures zero " + what + "distance between the two points");
            }

            return new DimensionDef(kind, p1, p2, offset);
        }

        /// <summary>
        /// Format a number the way diagnostics, template listings and
        /// round-tripped scripts should: invariant culture, no trailing zeros.
        /// </summary>
        public static string FormatNumber(double d) =>
            d.ToString("R", CultureInfo.InvariantCulture);
    }
}
