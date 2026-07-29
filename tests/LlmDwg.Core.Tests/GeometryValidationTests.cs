using LlmDwg.Core.Script;

namespace LlmDwg.Core.Tests;

/// <summary>
/// Sizes that cannot become geometry. These are rejected at parse time, where
/// the line number is still known — AutoCAD would otherwise throw partway
/// through the drawing transaction with nothing to point the user at.
/// </summary>
public class GeometryValidationTests
{
    private static string ErrorFor(string script) =>
        Assert.Single(ScriptParser.Parse(script).Errors).Message;

    [Theory]
    [InlineData("circle (0,0) 0", "circle radius must be greater than 0, got 0")]
    [InlineData("circle (0,0) -5", "circle radius must be greater than 0, got -5")]
    [InlineData("arc (0,0) 0 0 90", "arc radius must be greater than 0, got 0")]
    [InlineData("arc (0,0) -3 0 90", "arc radius must be greater than 0, got -3")]
    [InlineData("text (0,0) 0 \"x\"", "text height must be greater than 0, got 0")]
    [InlineData("text (0,0) CM -2 \"x\"", "text height must be greater than 0, got -2")]
    [InlineData("donut (0,0) -1 100", "donut inner diameter must not be negative, got -1")]
    public void RejectsUnbuildableSizes(string script, string expected) =>
        Assert.Equal(expected, ErrorFor(script));

    /// <summary>A zero inner diameter is a filled dot, which is a real thing to want.</summary>
    [Fact]
    public void DonutWithZeroInnerDiameterIsAllowed()
    {
        ScriptParseResult r = ScriptParser.Parse("donut (0,0) 0 100");
        Assert.Empty(r.Errors);
        Assert.Equal(0d, Assert.IsType<DonutDef>(Assert.Single(r.Entities)).InnerDiameter, 10);
    }

    [Fact]
    public void RejectsDonutWithOuterNotGreaterThanInner() =>
        Assert.Equal("outer diameter must be greater than inner diameter",
            ErrorFor("donut (0,0) 100 100"));

    /// <summary>The size comes from an expression, so the check must run after evaluation.</summary>
    [Fact]
    public void ValidatesComputedSizes() =>
        Assert.Equal("circle radius must be greater than 0, got -250",
            ErrorFor("H = 1000\ncircle (0,0) -H/4"));
}

/// <summary>
/// Dimension text sizes itself from what it measures, so hdim/ldim/adim take no
/// height argument. Shared by every backend — the AutoCAD generator and a DXF
/// writer must produce the same size for the same span.
/// </summary>
public class DimensionTextHeightTests
{
    private static DimensionDef Dim(double x1, double y1, double x2, double y2) =>
        new(DimensionKind.Aligned, new Point(x1, y1), new Point(x2, y2), 0d);

    [Theory]
    [InlineData(0, 0, 5000, 0, 200)]     // 5000 * 0.04
    [InlineData(0, 0, 0, 2000, 80)]      // 2000 * 0.04
    [InlineData(0, 0, 3, 4, 1)]          // span 5 → 0.2, floored at 1
    [InlineData(0, 0, 100000, 0, 4000)]  // scales with the drawing
    public void FourPercentOfSpanFlooredAtOne(
        double x1, double y1, double x2, double y2, double expected) =>
        Assert.Equal(expected, Dim(x1, y1, x2, y2).TextHeight, 10);

    /// <summary>
    /// Height follows the true distance even for hdim/ldim, which measure only
    /// one component of it — matching esc_dwg, where the same hypot feeds both.
    /// </summary>
    [Fact]
    public void UsesTrueDistanceNotTheMeasuredComponent()
    {
        var horizontal = new DimensionDef(
            DimensionKind.Horizontal, new Point(0, 0), new Point(3000, 4000), 100);
        Assert.Equal(5000d, horizontal.Span, 10);
        Assert.Equal(200d, horizontal.TextHeight, 10);
    }
}
