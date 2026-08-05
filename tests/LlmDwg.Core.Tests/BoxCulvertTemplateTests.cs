using System.Collections.Generic;
using System.IO;
using System.Linq;
using LlmDwg.Core.Script;
using LlmDwg.Core.Templates;

namespace LlmDwg.Core.Tests;

/// <summary>
/// The shipped template library, exercised from its real source files.
/// </summary>
public class TemplateStoreTests
{
    internal static string Directory => Path.Combine(AppContext.BaseDirectory, "Templates");

    internal static TemplateStore Store => TemplateStore.Load(Directory);

    [Fact]
    public void LoadsShippedTemplatesCleanly()
    {
        TemplateStore store = Store;
        Assert.Empty(store.LoadErrors);
        Assert.NotEmpty(store.Templates);
        Assert.All(store.Templates, t => Assert.Empty(t.Header.Errors));
    }

    [Fact]
    public void FindsByIdCaseInsensitively()
    {
        Assert.NotNull(Store.Find("box-culvert"));
        Assert.NotNull(Store.Find("BOX-CULVERT"));
        Assert.Null(Store.Find("no-such-template"));
    }

    /// <summary>
    /// The catalog is what the model reads to decide whether an object is
    /// already registered. It must carry the ids, the search terms and the
    /// parameter names — and none of the drawing commands, which the model has
    /// no reason to see.
    /// </summary>
    [Fact]
    public void CatalogDescribesTemplatesWithoutTheirBodies()
    {
        string catalog = Store.BuildCatalog();

        Assert.Contains("id: box-culvert", catalog);
        Assert.Contains("암거", catalog);
        Assert.Contains("param B", catalog);
        Assert.Contains("내폭", catalog);

        // No geometry leaked into the prompt.
        Assert.DoesNotContain("polygon", catalog);
        Assert.DoesNotContain("rect", catalog);
        Assert.DoesNotContain("hdim", catalog);
    }

    /// <summary>Later directories shadow earlier ones so a user copy can win.</summary>
    [Fact]
    public void UserDirectoryShadowsBuiltIn()
    {
        string userDir = Path.Combine(Path.GetTempPath(), "llmdwg-test-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(userDir);
        try
        {
            File.WriteAllText(Path.Combine(userDir, "box-culvert.dsl"),
                "#meta name: 내 암거\n#param B = 1\nrect (0,0) (B,B)\n");

            TemplateStore merged = TemplateStore.Load(new[] { Directory, userDir });
            Assert.Equal("내 암거", merged.Find("box-culvert")!.DisplayName);
        }
        finally
        {
            System.IO.Directory.Delete(userDir, recursive: true);
        }
    }
}

/// <summary>
/// 헌치 포함 1련 박스암거. Defaults are a 2.0 x 2.0 m box.
/// </summary>
public class BoxCulvertTemplateTests
{
    private static Template Culvert => TemplateStoreTests.Store.Find("box-culvert")!;

    private static ScriptParseResult Draw(IReadOnlyDictionary<string, double>? overrides = null)
    {
        ScriptParseResult r = Culvert.Parse(overrides);
        Assert.True(r.Errors.Count == 0,
            "unexpected errors: " + string.Join("; ", r.Errors.Select(e => e.ToString())));
        return r;
    }

    private static PolylineDef Opening(ScriptParseResult r) =>
        Assert.Single(r.Entities.OfType<PolylineDef>());

    [Fact]
    public void DeclaresTheSevenSizesThatDefineTheSection() =>
        Assert.Equal(
            new[] { "B", "H", "Tw", "Tt", "Tb", "Ht", "Hb" },
            Culvert.Header.Parameters.Select(p => p.Name));

    [Fact]
    public void DrawsOutlineOpeningAndEightDimensions()
    {
        ScriptParseResult r = Draw();

        Assert.Single(r.Entities.OfType<RectDef>());
        Assert.Single(r.Entities.OfType<PolylineDef>());
        // Overall width and height, plus a three-part chain across each.
        Assert.Equal(8, r.Entities.OfType<DimensionDef>().Count());
        Assert.Equal(10, r.Entities.Count);

        // The opening is one closed object, not eight loose lines — so it can be
        // hatched, area-measured and selected in a single pick.
        Assert.True(Opening(r).Closed);
    }

    /// <summary>
    /// Each chain of member dimensions adds up to the overall dimension beside
    /// it: Tw + B + Tw = W across, Tb + H + Tt = D up.
    /// </summary>
    /// <remarks>
    /// This is what a reader checks a section drawing with, so it is worth
    /// pinning. A chain built from the wrong corner still draws three plausible
    /// dimensions — it just quietly stops adding up, and the arithmetic is the
    /// only thing that catches it.
    /// </remarks>
    [Theory]
    [InlineData(2000, 2000, 350, 350, 400)]   // the defaults
    [InlineData(3000, 2500, 400, 300, 500)]
    [InlineData(1200, 900, 200, 200, 200)]
    public void MemberChainsAddUpToTheOverallSizes(
        double b, double h, double tw, double tt, double tb)
    {
        ScriptParseResult r = Draw(new Dictionary<string, double>
        {
            ["B"] = b, ["H"] = h, ["Tw"] = tw, ["Tt"] = tt, ["Tb"] = tb,
        });

        List<DimensionDef> dims = r.Entities.OfType<DimensionDef>().ToList();

        double Measure(DimensionDef d) => d.Dimension == DimensionKind.Horizontal
            ? Math.Abs(d.P2.X - d.P1.X)
            : Math.Abs(d.P2.Y - d.P1.Y);

        List<double> across = dims
            .Where(d => d.Dimension == DimensionKind.Horizontal).Select(Measure).ToList();
        List<double> up = dims
            .Where(d => d.Dimension == DimensionKind.Vertical).Select(Measure).ToList();

        // The overall is the largest of the four in each direction; the other
        // three are the chain.
        Assert.Equal(b + (2 * tw), across.Max(), 10);
        Assert.Equal(across.Max(), across.Sum() - across.Max(), 10);

        Assert.Equal(h + tt + tb, up.Max(), 10);
        Assert.Equal(up.Max(), up.Sum() - up.Max(), 10);

        // And the chain measures the members themselves, not something adjacent.
        Assert.Equal(new[] { tw, tw, b }.OrderBy(v => v),
            across.Where(v => v < across.Max()).OrderBy(v => v));
        Assert.Equal(new[] { tb, tt, h }.OrderBy(v => v),
            up.Where(v => v < up.Max()).OrderBy(v => v));
    }

    /// <summary>
    /// Every dimension is measured from the outer outline and placed beyond it.
    /// </summary>
    /// <remarks>
    /// An extension line runs from the point it measures to the dimension line,
    /// so a chain measured at the opening corners drags its extension lines
    /// straight across the slabs and walls. Measuring the same distances from
    /// the outer outline keeps them clear — hdim reads only the horizontal gap
    /// and ldim only the vertical one, so the values do not change.
    /// </remarks>
    [Fact]
    public void DimensionsAreMeasuredFromTheOutlineAndPlacedOutsideIt()
    {
        ScriptParseResult r = Draw();
        RectDef outer = Assert.Single(r.Entities.OfType<RectDef>());
        double w = outer.P2.X;
        double d = outer.P2.Y;

        static bool Is(double a, double b) => Math.Abs(a - b) < 1e-9;

        foreach (DimensionDef dim in r.Entities.OfType<DimensionDef>())
        {
            foreach (Point p in new[] { dim.P1, dim.P2 })
            {
                Assert.True(
                    Is(p.X, 0) || Is(p.X, w) || Is(p.Y, 0) || Is(p.Y, d),
                    $"({p.X}, {p.Y}) is not on the outer outline 0,0–{w},{d}");
            }

            bool horizontal = dim.Dimension == DimensionKind.Horizontal;
            double line = horizontal ? dim.P1.Y + dim.Offset : dim.P1.X + dim.Offset;
            double limit = horizontal ? d : w;

            Assert.True(line < 0 || line > limit,
                $"{dim.Dimension} dimension line at {line} sits within 0..{limit}");
        }
    }

    /// <summary>Outer size is the clear opening plus the surrounding members.</summary>
    [Fact]
    public void OuterOutlineIsOpeningPlusMemberThicknesses()
    {
        RectDef outer = Assert.Single(Draw().Entities.OfType<RectDef>());

        Assert.Equal(0d, outer.P1.X, 10);
        Assert.Equal(0d, outer.P1.Y, 10);
        Assert.Equal(2000 + (2 * 350), outer.P2.X, 10);   // B + 2*Tw
        Assert.Equal(2000 + 350 + 400, outer.P2.Y, 10);   // H + Tt + Tb
    }

    /// <summary>
    /// Haunches cut the four inner corners at 45°, so the opening is an octagon.
    /// </summary>
    [Fact]
    public void OpeningIsAnOctagonWithHaunchedCorners()
    {
        PolylineDef opening = Opening(Draw());

        Assert.Equal(8, opening.Points.Count);

        // xl = 350, xr = 2350, yb = 400, yt = 2400, haunch legs 250.
        var expected = new[]
        {
            (600d, 400d),    // bottom edge, left end
            (2100d, 400d),   // bottom edge, right end
            (2350d, 650d),   // right edge, bottom
            (2350d, 2150d),  // right edge, top
            (2100d, 2400d),  // top edge, right end
            (600d, 2400d),   // top edge, left end
            (350d, 2150d),   // left edge, top
            (350d, 650d),    // left edge, bottom
        };

        for (int i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i].Item1, opening.Points[i].X, 10);
            Assert.Equal(expected[i].Item2, opening.Points[i].Y, 10);
        }
    }

    [Fact]
    public void ResizingChangesOnlyTheNumbers()
    {
        ScriptParseResult r = Draw(new Dictionary<string, double>
        {
            ["B"] = 3000,
            ["H"] = 2500,
            ["Tw"] = 400,
        });

        RectDef outer = Assert.Single(r.Entities.OfType<RectDef>());
        Assert.Equal(3000 + (2 * 400), outer.P2.X, 10);
        Assert.Equal(2500 + 350 + 400, outer.P2.Y, 10);

        // Same commands, same entity mix — only the coordinates moved.
        Assert.Equal(10, r.Entities.Count);
        Assert.Equal(8, Opening(r).Points.Count);
    }

    /// <summary>
    /// A haunch larger than half the opening would fold the outline over itself.
    /// The template clamps instead, because the script language has no way to
    /// reject a value — a smaller haunch than asked for beats a self-intersecting
    /// section.
    /// </summary>
    [Theory]
    [InlineData(250, 250)]      // the default
    [InlineData(0, 0)]          // no haunch at all
    [InlineData(1000, 1000)]    // exactly half the opening
    [InlineData(5000, 5000)]    // absurd — must clamp
    [InlineData(-100, 250)]     // negative — must clamp to zero
    [InlineData(250, 9999)]     // only one of them absurd
    public void HaunchesNeverFoldTheOpeningOverItself(double ht, double hb)
    {
        PolylineDef opening = Opening(Draw(new Dictionary<string, double>
        {
            ["Ht"] = ht,
            ["Hb"] = hb,
        }));

        IReadOnlyList<Point> p = opening.Points;

        // Each straight run between two haunches must not reverse direction.
        Assert.True(p[0].X <= p[1].X, "bottom edge reversed");
        Assert.True(p[2].Y <= p[3].Y, "right edge reversed");
        Assert.True(p[5].X <= p[4].X, "top edge reversed");
        Assert.True(p[7].Y <= p[6].Y, "left edge reversed");

        // And the opening still sits inside the outer outline.
        RectDef outer = Assert.Single(Draw(new Dictionary<string, double>
        {
            ["Ht"] = ht,
            ["Hb"] = hb,
        }).Entities.OfType<RectDef>());

        Assert.All(p, pt =>
        {
            Assert.InRange(pt.X, outer.P1.X, outer.P2.X);
            Assert.InRange(pt.Y, outer.P1.Y, outer.P2.Y);
        });
    }

    [Fact]
    public void UnknownSizeNameIsRefused()
    {
        ScriptParseResult r = Culvert.Parse(new Dictionary<string, double> { ["Width"] = 3000 });
        Assert.Contains(r.Errors, e => e.Message.Contains("unknown parameter 'Width'"));
        Assert.False(r.Ok);
    }
}
