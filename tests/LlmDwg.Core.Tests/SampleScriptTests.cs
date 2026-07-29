using System.IO;
using System.Linq;
using LlmDwg.Core.Script;

namespace LlmDwg.Core.Tests;

/// <summary>
/// Regression baseline: scripts written against esc_dwg must keep parsing
/// identically here. If the port drifts, these break before anything reaches
/// AutoCAD.
/// </summary>
public class SampleScriptTests
{
    private static string Load(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    private static ScriptParseResult ParseFixture(string name)
    {
        ScriptParseResult r = ScriptParser.Parse(Load(name));
        Assert.True(r.Errors.Count == 0,
            name + " produced errors: " + string.Join("; ", r.Errors.Select(e => e.ToString())));
        return r;
    }

    /// <summary>
    /// Star.txt: ten named points built from trig expressions, closed with a
    /// single 11-point `line`.
    /// </summary>
    [Fact]
    public void StarParsesToTenSegments()
    {
        ScriptParseResult r = ParseFixture("Star.txt");

        Assert.Equal(10, r.Entities.Count);
        Assert.All(r.Entities, e => Assert.IsType<LineDef>(e));

        // p1 sits at 90° on a radius-500 circle; the script uses 3.14 rather than
        // pi, so the apex lands a hair off the Y axis.
        var first = (LineDef)r.Entities[0];
        Assert.Equal(500d, first.Start.Y, 2);
        Assert.Equal(0d, first.Start.X, 0);

        // Closed outline: the last segment returns to where the first began.
        var last = (LineDef)r.Entities[^1];
        Assert.Equal(first.Start.X, last.End.X, 10);
        Assert.Equal(first.Start.Y, last.End.Y, 10);
    }

    /// <summary>
    /// BMD.txt: Korean comments, chained point assignments using .x/.y,
    /// multi-point lines, aligned text and a dimension — the broadest single
    /// exercise of the grammar available.
    /// </summary>
    [Fact]
    public void BmdParsesToExpectedEntityMix()
    {
        ScriptParseResult r = ParseFixture("BMD.txt");

        Assert.Equal(18, r.Entities.OfType<LineDef>().Count());
        Assert.Equal(3, r.Entities.OfType<TextDef>().Count());
        Assert.Single(r.Entities.OfType<DimensionDef>());
        Assert.Equal(22, r.Entities.Count);
    }

    /// <summary>
    /// AllEntities.txt exercises every command in the grammar once. The counts
    /// asserted here are the same ones tools/smoke.ps1 checks after drawing into
    /// AutoCAD, so a mismatch between parsing and drawing shows up as one of the
    /// two failing rather than as a silently wrong drawing.
    /// </summary>
    [Fact]
    public void AllEntitiesCoversEveryCommand()
    {
        ScriptParseResult r = ParseFixture("AllEntities.txt");

        Assert.Equal(2, r.Entities.OfType<LineDef>().Count());
        Assert.Single(r.Entities.OfType<RectDef>());
        Assert.Single(r.Entities.OfType<CircleDef>());
        Assert.Single(r.Entities.OfType<ArcDef>());
        Assert.Single(r.Entities.OfType<DonutDef>());
        Assert.Equal(2, r.Entities.OfType<SolidDef>().Count());
        Assert.Equal(2, r.Entities.OfType<TextDef>().Count());
        Assert.Equal(3, r.Entities.OfType<DimensionDef>().Count());

        // One open (pline) and one closed (polygon) — both are PolylineDef.
        PolylineDef[] polylines = r.Entities.OfType<PolylineDef>().ToArray();
        Assert.Equal(2, polylines.Length);
        Assert.Single(polylines, p => p.Closed);
        Assert.Single(polylines, p => !p.Closed);

        Assert.Equal(15, r.Entities.Count);

        // Every EntityKind the parser can produce is represented.
        Assert.Equal(
            Enum.GetValues(typeof(EntityKind)).Length,
            r.Entities.Select(e => e.Kind).Distinct().Count());
    }

    [Fact]
    public void AllEntitiesCoversBothSolidShapes()
    {
        ScriptParseResult r = ParseFixture("AllEntities.txt");
        int[] cornerCounts = r.Entities.OfType<SolidDef>()
            .Select(s => s.Points.Count).OrderBy(n => n).ToArray();

        // A triangle and a quadrilateral: the two forms SOLID accepts, and the
        // pair the Z-order vertex swap in CadGenerator has to get right.
        Assert.Equal(new[] { 3, 4 }, cornerCounts);
    }

    [Fact]
    public void AllEntitiesUsesEveryDimensionKind()
    {
        ScriptParseResult r = ParseFixture("AllEntities.txt");
        Assert.Equal(
            new[] { DimensionKind.Horizontal, DimensionKind.Vertical, DimensionKind.Aligned },
            r.Entities.OfType<DimensionDef>().Select(d => d.Dimension).ToArray());
    }

    [Fact]
    public void BmdResolvesDerivedCoordinates()
    {
        ScriptParseResult r = ParseFixture("BMD.txt");

        // line nodeA nodeB — the beam, L = 5000 long on the X axis.
        var beam = (LineDef)r.Entities[0];
        Assert.Equal(0d, beam.Start.X, 10);
        Assert.Equal(0d, beam.Start.Y, 10);
        Assert.Equal(5000d, beam.End.X, 10);

        // hdim nodeA nodeB 2500
        var dim = r.Entities.OfType<DimensionDef>().Single();
        Assert.Equal(DimensionKind.Horizontal, dim.Dimension);
        Assert.Equal(5000d, dim.P2.X, 10);
        Assert.Equal(2500d, dim.Offset, 10);

        // text txtbmd C 250 "BMD" — txtbmd = L/2, BMDBaseY + BMDHeight + TextGap
        TextDef bmdLabel = r.Entities.OfType<TextDef>().Single(t => t.Content == "BMD");
        Assert.Equal(2500d, bmdLabel.Position.X, 10);
        Assert.Equal(-800d, bmdLabel.Position.Y, 10);
        Assert.Equal(250d, bmdLabel.Height, 10);
        Assert.Equal(HorizontalAlign.Center, bmdLabel.Horizontal);
    }
}
