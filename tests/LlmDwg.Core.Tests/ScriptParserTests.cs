using System.Linq;
using LlmDwg.Core.Script;

namespace LlmDwg.Core.Tests;

public class ScriptParserTests
{
    private static ScriptParseResult Parse(string script) => ScriptParser.Parse(script);

    /// <summary>Parse and assert there were no diagnostics, reporting them if there were.</summary>
    private static ScriptParseResult ParseClean(string script)
    {
        ScriptParseResult r = Parse(script);
        Assert.True(r.Errors.Count == 0,
            "unexpected errors: " + string.Join("; ", r.Errors.Select(e => e.ToString())));
        return r;
    }

    private static T Single<T>(string script) where T : EntityDef =>
        Assert.IsType<T>(Assert.Single(ParseClean(script).Entities));

    // ─── Entities ───────────────────────────────────────────────────────────

    [Fact]
    public void ParsesLineBetweenTwoPoints()
    {
        LineDef line = Single<LineDef>("line (0,0) (100,200)");
        Assert.Equal(0d, line.Start.X, 10);
        Assert.Equal(100d, line.End.X, 10);
        Assert.Equal(200d, line.End.Y, 10);
    }

    /// <summary>A polyline-style `line` expands to one segment per adjacent pair.</summary>
    [Fact]
    public void LineWithManyPointsBecomesSegments()
    {
        ScriptParseResult r = ParseClean("line (0,0) (1,0) (1,1) (0,1)");
        Assert.Equal(3, r.Entities.Count);
        Assert.All(r.Entities, e => Assert.IsType<LineDef>(e));
    }

    [Fact]
    public void ParsesCircle()
    {
        CircleDef c = Single<CircleDef>("circle (50, 60) 25");
        Assert.Equal(50d, c.Center.X, 10);
        Assert.Equal(25d, c.Radius, 10);
    }

    [Fact]
    public void CircleRadiusMayBeAnExpression()
    {
        CircleDef c = Single<CircleDef>("H = 1000\ncircle (0,0) H/4");
        Assert.Equal(250d, c.Radius, 10);
    }

    /// <summary>Arc angles stay in degrees; converting to radians is the backend's job.</summary>
    [Fact]
    public void ParsesArcAnglesAsDegrees()
    {
        ArcDef a = Single<ArcDef>("arc (0,0) 200 0 90");
        Assert.Equal(200d, a.Radius, 10);
        Assert.Equal(0d, a.StartAngle, 10);
        Assert.Equal(90d, a.EndAngle, 10);
    }

    [Fact]
    public void ParsesRect()
    {
        RectDef r = Single<RectDef>("rect (0,0) (2000,1000)");
        Assert.Equal(2000d, r.P2.X, 10);
        Assert.Equal(1000d, r.P2.Y, 10);
    }

    [Theory]
    [InlineData("polyline")]
    [InlineData("pline")]
    public void ParsesPolylineUnderBothNames(string keyword)
    {
        PolylineDef p = Single<PolylineDef>($"{keyword} (0,0) (1,0) (1,1)");
        Assert.Equal(3, p.Points.Count);
        Assert.False(p.Closed);
    }

    /// <summary>
    /// `polygon` is a closed polyline through the listed points — not AutoCAD's
    /// POLYGON command, which draws a regular n-gon from a centre and radius.
    /// </summary>
    [Fact]
    public void ParsesPolygonAsAClosedPolyline()
    {
        PolylineDef p = Single<PolylineDef>("polygon (0,0) (100,0) (100,100) (0,100)");
        Assert.Equal(4, p.Points.Count);
        Assert.True(p.Closed);

        // The closing edge is implied: the author lists each corner once and the
        // first point is not repeated at the end.
        Point first = p.Points[0];
        Point last = p.Points[^1];
        Assert.False(first.X == last.X && first.Y == last.Y,
            "polygon must not repeat its first point to close");
        Assert.Equal(0d, last.X, 10);
        Assert.Equal(100d, last.Y, 10);
    }

    /// <summary>Two points make a line, not an area.</summary>
    [Fact]
    public void PolygonNeedsThreePoints() =>
        Assert.Equal("polygon expects at least 3 points, got 2",
            Assert.Single(Parse("polygon (0,0) (100,0)").Errors).Message);

    [Fact]
    public void PolylineNeedsTwoPoints() =>
        Assert.Equal("pline expects at least 2 points, got 1",
            Assert.Single(Parse("pline (0,0)").Errors).Message);

    [Fact]
    public void ParsesDonutAsDiameters()
    {
        DonutDef d = Single<DonutDef>("donut (0,0) 100 200");
        Assert.Equal(100d, d.InnerDiameter, 10);
        Assert.Equal(200d, d.OuterDiameter, 10);
    }

    [Theory]
    [InlineData("solid (0,0) (1,0) (1,1)", 3)]
    [InlineData("solid (0,0) (1,0) (1,1) (0,1)", 4)]
    public void ParsesSolid(string script, int expectedPoints) =>
        Assert.Equal(expectedPoints, Single<SolidDef>(script).Points.Count);

    // ─── Text ───────────────────────────────────────────────────────────────

    [Fact]
    public void ParsesTextWithAlignment()
    {
        TextDef t = Single<TextDef>("text (0,0) CM 80 \"CENTER\"");
        Assert.Equal("CENTER", t.Content);
        Assert.Equal(80d, t.Height, 10);
        Assert.Equal(HorizontalAlign.Center, t.Horizontal);
        Assert.Equal(VerticalAlign.Middle, t.Vertical);
    }

    [Fact]
    public void TextDefaultsToLeftBottom()
    {
        TextDef t = Single<TextDef>("text (0,0) 50 \"hello\"");
        Assert.Equal(HorizontalAlign.Left, t.Horizontal);
        Assert.Equal(VerticalAlign.Bottom, t.Vertical);
    }

    /// <summary>Single-letter alignment must not be swallowed by the two-letter forms.</summary>
    [Fact]
    public void ParsesSingleLetterAlignment()
    {
        TextDef t = Single<TextDef>("text (0,0) C 250 \"10kN\"");
        Assert.Equal(HorizontalAlign.Center, t.Horizontal);
        Assert.Equal(VerticalAlign.Bottom, t.Vertical);
    }

    [Fact]
    public void TextContentMayBeKorean() =>
        Assert.Equal("암거", Single<TextDef>("text (0,0) 100 \"암거\"").Content);

    /// <summary>
    /// The single most common generation mistake. It must produce a message that
    /// names the fix, not "Unknown name: CM" from falling through to the
    /// alignment-less form.
    /// </summary>
    [Fact]
    public void MissingTextHeightIsDiagnosedSpecifically()
    {
        ScriptDiagnostic e = Assert.Single(Parse("text (0,0) CM \"CENTER\"").Errors);
        Assert.Equal("text is missing its height: text (0,0) CM <height> \"CENTER\"", e.Message);
    }

    // ─── Dimensions ─────────────────────────────────────────────────────────

    [Theory]
    [InlineData("hdim", DimensionKind.Horizontal)]
    [InlineData("ldim", DimensionKind.Vertical)]
    [InlineData("adim", DimensionKind.Aligned)]
    public void ParsesDimensions(string keyword, DimensionKind expected)
    {
        DimensionDef d = Single<DimensionDef>($"{keyword} (0,0) (100,100) -150");
        Assert.Equal(expected, d.Dimension);
        Assert.Equal(-150d, d.Offset, 10);
    }

    [Theory]
    [InlineData("hdim (0,0) (0,100) 50", "hdim measures zero horizontal distance between the two points")]
    [InlineData("ldim (0,0) (100,0) 50", "ldim measures zero vertical distance between the two points")]
    [InlineData("adim (0,0) (0,0) 50", "adim measures zero distance between the two points")]
    public void ZeroSpanDimensionIsRejected(string script, string expected) =>
        Assert.Equal(expected, Assert.Single(Parse(script).Errors).Message);

    [Fact]
    public void DimensionRequiresExactlyThreeArguments() =>
        Assert.Equal("hdim expects: hdim <pt1> <pt2> <offset>, got 2 arguments",
            Assert.Single(Parse("hdim (0,0) (100,0)").Errors).Message);

    // ─── Variables and points ───────────────────────────────────────────────

    [Fact]
    public void ResolvesNamedPointsAndComponents()
    {
        ScriptParseResult r = ParseClean(
            """
            L = 5000
            nodeA = 0, 0
            nodeB = L, 0
            top = nodeA.x + L/2, nodeA.y + 1000
            line nodeA nodeB
            line nodeA top
            """);

        Assert.Equal(2, r.Entities.Count);
        var second = (LineDef)r.Entities[1];
        Assert.Equal(2500d, second.End.X, 10);
        Assert.Equal(1000d, second.End.Y, 10);
    }

    [Fact]
    public void ScalarAssignmentAcceptsAPointCopy()
    {
        ScriptParseResult r = ParseClean("p1 = 3, 4\np2 = p1\nline p1 p2");
        var line = (LineDef)Assert.Single(r.Entities);
        Assert.Equal(3d, line.End.X, 10);
    }

    /// <summary>
    /// Divergence from JS, which coerced each component with Number() and
    /// silently produced Point(NaN, NaN).
    /// </summary>
    [Fact]
    public void PointAssignmentFromTwoPointsIsRejected()
    {
        ScriptParseResult r = Parse("p1 = 1, 2\np2 = 3, 4\nq = p1, p2");
        ScriptDiagnostic e = Assert.Single(r.Errors);
        Assert.Equal(3, e.Line);
    }

    [Fact]
    public void ForwardReferenceIsRejected() =>
        Assert.Equal("Unknown name: H", Assert.Single(Parse("circle (0,0) H").Errors).Message);

    // ─── Comments, whitespace, unknown input ────────────────────────────────

    [Fact]
    public void IgnoresCommentsAndBlankLines()
    {
        ScriptParseResult r = ParseClean(
            """
            # 제원
            H = 100

               # indented comment
            circle (0,0) H   # trailing comment
            """);

        Assert.Equal(100d, Assert.IsType<CircleDef>(Assert.Single(r.Entities)).Radius, 10);
    }

    /// <summary>A '#' inside quoted text is content, not the start of a comment.</summary>
    [Fact]
    public void HashInsideQuotesIsNotAComment() =>
        Assert.Equal("D#1", Single<TextDef>("text (0,0) 50 \"D#1\"").Content);

    [Fact]
    public void UnknownCommandIsReportedWithItsLine()
    {
        ScriptDiagnostic e = Assert.Single(Parse("H = 5\nspline (0,0) (1,1)").Errors);
        Assert.Equal(2, e.Line);
        Assert.Equal("Unknown command: spline (0,0) (1,1)", e.Message);
    }

    /// <summary>
    /// One bad line must not abort the rest. The repair loop depends on getting
    /// every fault in a single round trip.
    /// </summary>
    [Fact]
    public void CollectsAllErrorsAndKeepsGoing()
    {
        ScriptParseResult r = Parse(
            """
            line (0,0) (10,0)
            circle (0,0) nope
            rect (0,0) (5,5)
            """);

        Assert.Equal(2, r.Entities.Count);
        ScriptDiagnostic e = Assert.Single(r.Errors);
        Assert.Equal(2, e.Line);
        Assert.False(r.Ok);
    }

    [Fact]
    public void OkRequiresBothCleanParseAndGeometry()
    {
        Assert.True(Parse("line (0,0) (1,1)").Ok);
        Assert.False(Parse("H = 5").Ok);          // parsed, drew nothing
        Assert.False(Parse("circle (0,0) x").Ok); // failed
    }

    [Fact]
    public void HandlesCrLfLineEndings()
    {
        ScriptParseResult r = Parse("H = 5\r\ncircle (0,0) H\r\nnonsense\r\n");
        Assert.Single(r.Entities);
        Assert.Equal(3, Assert.Single(r.Errors).Line);
    }

    [Fact]
    public void KeywordsAreCaseInsensitive() =>
        Assert.IsType<CircleDef>(Assert.Single(ParseClean("CIRCLE (0,0) 5").Entities));
}
