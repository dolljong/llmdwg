using System.Collections.Generic;
using LlmDwg.Core.Script;

namespace LlmDwg.Core.Tests;

/// <summary>
/// Covers the expression evaluator, with emphasis on the places where a
/// literal C# translation of expression.js would silently behave differently.
/// </summary>
public class ExpressionTests
{
    private static Dictionary<string, Value> Scope() =>
        new(System.StringComparer.Ordinal);

    private static double Number(string expr) => Expression.Evaluate(expr).AsNumber();

    private static double Number(string expr, Dictionary<string, Value> scope) =>
        Expression.Evaluate(expr, scope).AsNumber();

    // ─── Arithmetic ─────────────────────────────────────────────────────────

    [Theory]
    [InlineData("1 + 2", 3)]
    [InlineData("2 + 3 * 4", 14)]
    [InlineData("(2 + 3) * 4", 20)]
    [InlineData("10 / 4", 2.5)]
    [InlineData("10 % 3", 1)]
    [InlineData("-5 + 2", -3)]
    [InlineData("- -5", 5)]
    [InlineData("+3", 3)]
    [InlineData(".5 * 4", 2)]
    [InlineData("1e3", 1000)]
    [InlineData("1.5e-2", 0.015)]
    public void EvaluatesArithmetic(string expr, double expected) =>
        Assert.Equal(expected, Number(expr), 10);

    /// <summary>`**` is right-associative in JS, so 2**3**2 is 2**9, not 8**2.</summary>
    [Fact]
    public void PowerIsRightAssociative() => Assert.Equal(512d, Number("2 ** 3 ** 2"), 10);

    [Fact]
    public void UnaryMinusBindsLooserThanPower() =>
        // -(2**2). Note this is *not* JS behaviour — real JS rejects `-2 ** 2`
        // as a syntax error. The hand-written grammar in expression.js accepts
        // it, and the port keeps that, so scripts already in the wild still run.
        Assert.Equal(-4d, Number("-2 ** 2"), 10);

    [Theory]
    [InlineData("1 / 0")]
    [InlineData("1 % 0")]
    public void DivisionByZeroIsRejected(string expr) =>
        Assert.Equal("Division by zero", Assert.Throws<ScriptError>(() => Number(expr)).Message);

    // ─── JS semantics that C# does not share ────────────────────────────────

    /// <summary>
    /// JS Math.round is round-half-up; Math.Round in .NET is banker's rounding.
    /// A naive port turns round(2.5) into 2 and round(-1.5) into -2.
    /// </summary>
    [Theory]
    [InlineData("round(2.5)", 3)]
    [InlineData("round(3.5)", 4)]
    [InlineData("round(-1.5)", -1)]
    [InlineData("round(-2.5)", -2)]
    [InlineData("round(2.4)", 2)]
    public void RoundMatchesJavaScript(string expr, double expected) =>
        Assert.Equal(expected, Number(expr), 10);

    /// <summary>
    /// .NET's \w matches Unicode letters. Identifiers must stay ASCII-only or
    /// the tokenizer accepts names the JS original rejects.
    /// </summary>
    [Fact]
    public void RejectsNonAsciiIdentifiers()
    {
        var ex = Assert.Throws<ScriptError>(() => Number("높이 + 1"));
        Assert.Contains("Unexpected character", ex.Message);
    }

    [Fact]
    public void RejectsMalformedNumber() =>
        Assert.Equal("Invalid number: 1.2.3",
            Assert.Throws<ScriptError>(() => Number("1.2.3")).Message);

    // ─── Functions ──────────────────────────────────────────────────────────

    [Theory]
    [InlineData("sqrt(16)", 4)]
    [InlineData("hypot(3, 4)", 5)]
    [InlineData("hypot(2, 3, 6)", 7)]
    [InlineData("min(3, 1, 2)", 1)]
    [InlineData("max(3, 1, 2)", 3)]
    [InlineData("abs(-7)", 7)]
    [InlineData("int(2.9)", 2)]
    [InlineData("int(-2.9)", -2)]
    [InlineData("ceil(2.1)", 3)]
    [InlineData("floor(2.9)", 2)]
    [InlineData("degrees(pi)", 180)]
    [InlineData("atan2(1, 1)", 0.7853981633974483)]
    public void EvaluatesFunctions(string expr, double expected) =>
        Assert.Equal(expected, Number(expr), 10);

    [Fact]
    public void TrigTakesRadians()
    {
        Assert.Equal(1d, Number("sin(radians(90))"), 10);
        Assert.Equal(0d, Number("cos(radians(90))"), 10);
    }

    [Fact]
    public void PointFunctionReturnsAPoint()
    {
        Value v = Expression.Evaluate("Point(3, 4)");
        Assert.True(v.IsPoint);
        Assert.Equal(3d, v.AsPoint().X, 10);
        Assert.Equal(4d, v.AsPoint().Y, 10);
    }

    [Fact]
    public void RejectsUnknownFunction() =>
        Assert.Equal("Unknown function: nope()",
            Assert.Throws<ScriptError>(() => Number("nope(1)")).Message);

    /// <summary>
    /// Divergence from JS, which passed `undefined` for a missing argument and
    /// produced NaN somewhere downstream instead of naming the real problem.
    /// </summary>
    [Fact]
    public void RejectsWrongArgumentCount()
    {
        Assert.Equal("sqrt() takes 1 argument, got 2",
            Assert.Throws<ScriptError>(() => Number("sqrt(1, 2)")).Message);
        Assert.Equal("atan2() takes 2 arguments, got 1",
            Assert.Throws<ScriptError>(() => Number("atan2(1)")).Message);
        Assert.Equal("hypot() needs at least 1 argument",
            Assert.Throws<ScriptError>(() => Number("hypot()")).Message);
    }

    // ─── Scope and points ───────────────────────────────────────────────────

    [Fact]
    public void ReadsVariablesFromScope()
    {
        var scope = Scope();
        scope["H"] = Value.FromNumber(1000);
        scope["B"] = Value.FromNumber(2000);
        Assert.Equal(3000d, Number("H + B", scope), 10);
    }

    [Fact]
    public void AccessesPointComponents()
    {
        var scope = Scope();
        scope["p1"] = Value.FromPoint(30, 40);
        Assert.Equal(30d, Number("p1.x", scope), 10);
        Assert.Equal(40d, Number("p1.y", scope), 10);
        Assert.Equal(70d, Number("p1.x + p1.y", scope), 10);
    }

    [Fact]
    public void RejectsPropertiesOtherThanXAndY()
    {
        var scope = Scope();
        scope["p1"] = Value.FromPoint(1, 2);
        Assert.Equal("Unknown property '.z' — only .x and .y exist",
            Assert.Throws<ScriptError>(() => Number("p1.z", scope)).Message);
    }

    [Fact]
    public void RejectsComponentAccessOnANumber()
    {
        var scope = Scope();
        scope["H"] = Value.FromNumber(5);
        Assert.Equal("'.x' can only be used on a point",
            Assert.Throws<ScriptError>(() => Number("H.x", scope)).Message);
    }

    [Fact]
    public void RejectsArithmeticOnAPoint()
    {
        var scope = Scope();
        scope["p1"] = Value.FromPoint(1, 2);
        Assert.Equal("A point is not a number — use .x or .y",
            Assert.Throws<ScriptError>(() => Number("p1 + 1", scope)).Message);
    }

    [Fact]
    public void ScopeShadowsConstants()
    {
        var scope = Scope();
        scope["pi"] = Value.FromNumber(3);
        Assert.Equal(3d, Number("pi", scope), 10);
    }

    [Fact]
    public void RejectsUnknownName() =>
        Assert.Equal("Unknown name: nope",
            Assert.Throws<ScriptError>(() => Number("nope")).Message);

    [Fact]
    public void RejectsTrailingJunk() =>
        Assert.Equal("Unexpected ')' after end of expression",
            Assert.Throws<ScriptError>(() => Number("1 + 2)")).Message);

    [Fact]
    public void RejectsEmptyExpression() =>
        Assert.Equal("Empty expression",
            Assert.Throws<ScriptError>(() => Number("   ")).Message);

    [Fact]
    public void RejectsUnbalancedParenthesis() =>
        Assert.Equal("Expected ')' but found end of expression",
            Assert.Throws<ScriptError>(() => Number("(1 + 2")).Message);
}
