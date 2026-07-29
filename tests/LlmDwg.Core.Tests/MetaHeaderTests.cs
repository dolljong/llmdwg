using System.Collections.Generic;
using System.Linq;
using LlmDwg.Core.Script;

namespace LlmDwg.Core.Tests;

public class MetaHeaderTests
{
    private const string Sample = """
        #meta name: 박스암거 (헌치 포함)
        #meta desc: 1련 철근콘크리트 박스암거 횡단면
        #meta tags: 암거, 박스암거, culvert, box culvert
        #param B  = 2000 : 내폭
        #param Tw = 350  : 측벽 두께
        #param Ht = 250
        rect (0,0) (B, 100)
        """;

    [Fact]
    public void ReadsNameDescriptionAndTags()
    {
        MetaHeader header = MetaHeader.Parse(Sample);

        Assert.Empty(header.Errors);
        Assert.Equal("박스암거 (헌치 포함)", header.Name);
        Assert.Equal("1련 철근콘크리트 박스암거 횡단면", header.Description);
        Assert.Equal(new[] { "암거", "박스암거", "culvert", "box culvert" }, header.Tags);
        Assert.True(header.IsTemplate);
    }

    [Fact]
    public void ReadsParametersInDeclarationOrder()
    {
        MetaHeader header = MetaHeader.Parse(Sample);

        Assert.Equal(new[] { "B", "Tw", "Ht" }, header.Parameters.Select(p => p.Name));
        Assert.Equal(2000d, header.Parameters[0].DefaultValue, 10);
        Assert.Equal("내폭", header.Parameters[0].Description);
        Assert.Equal("B, Tw, Ht", header.ParameterNameList());
    }

    /// <summary>The description is optional; the value is not.</summary>
    [Fact]
    public void ParameterDescriptionIsOptional()
    {
        TemplateParameter ht = MetaHeader.Parse(Sample).Find("Ht")!;
        Assert.Equal(250d, ht.DefaultValue, 10);
        Assert.Equal(string.Empty, ht.Description);
    }

    /// <summary>
    /// Every directive is a `#` comment, so a script written before templates
    /// existed still parses — and a template is still an ordinary script.
    /// </summary>
    [Fact]
    public void PlainScriptHasAnEmptyHeader()
    {
        MetaHeader header = MetaHeader.Parse("# just a comment\nH = 5\ncircle (0,0) H");

        Assert.Empty(header.Errors);
        Assert.Empty(header.Parameters);
        Assert.Equal(string.Empty, header.Name);
        Assert.False(header.IsTemplate);
    }

    /// <summary>
    /// A default computed from another parameter would go stale the moment that
    /// parameter is overridden, so only plain numbers are accepted.
    /// </summary>
    [Theory]
    [InlineData("#param R = B/2", "#param R default must be a plain number, got 'B/2'")]
    [InlineData("#param R = wide", "#param R default must be a plain number, got 'wide'")]
    public void RejectsComputedDefaults(string line, string expected) =>
        Assert.Equal(expected, Assert.Single(MetaHeader.Parse(line).Errors).Message);

    [Fact]
    public void RejectsDuplicateParameter() =>
        Assert.Equal("duplicate #param 'B'",
            Assert.Single(MetaHeader.Parse("#param B = 1\n#param B = 2").Errors).Message);

    [Fact]
    public void RejectsUnknownMetaKey() =>
        Assert.Equal("unknown #meta key 'author'. known keys: name, desc, tags",
            Assert.Single(MetaHeader.Parse("#meta author: someone").Errors).Message);

    /// <summary>
    /// A mistyped directive must not be waved through as a comment — the author
    /// believes they declared a parameter.
    /// </summary>
    [Theory]
    [InlineData("#param B 2000", "#param syntax: #param <NAME> = <number> : <description>")]
    [InlineData("#meta name 박스암거", "#meta syntax: #meta <key>: <value>")]
    public void RejectsMalformedDirective(string line, string expected) =>
        Assert.Equal(expected, Assert.Single(MetaHeader.Parse(line).Errors).Message);

    [Fact]
    public void OrdinaryCommentsAreNotDirectives() =>
        Assert.Empty(MetaHeader.Parse("# 제원\n#### 구획선\n# param 처럼 보이는 산문").Errors);
}

public class ParameterBindingTests
{
    private const string Template = """
        #meta name: 사각형
        #param W = 100 : 폭
        #param H = 50  : 높이
        rect (0, 0) (W, H)
        """;

    private static RectDef ParseRect(IReadOnlyDictionary<string, double>? overrides)
    {
        ScriptParseResult r = ScriptParser.Parse(Template, overrides);
        Assert.Empty(r.Errors);
        return Assert.IsType<RectDef>(Assert.Single(r.Entities));
    }

    [Fact]
    public void UsesDeclaredDefaultsWhenNothingIsSupplied()
    {
        RectDef rect = ParseRect(null);
        Assert.Equal(100d, rect.P2.X, 10);
        Assert.Equal(50d, rect.P2.Y, 10);
    }

    [Fact]
    public void SuppliedValuesReplaceDefaults()
    {
        RectDef rect = ParseRect(new Dictionary<string, double> { ["W"] = 2500 });
        Assert.Equal(2500d, rect.P2.X, 10);
        Assert.Equal(50d, rect.P2.Y, 10);   // untouched parameter keeps its default
    }

    [Fact]
    public void ResultCarriesTheHeaderForTheCaller()
    {
        ScriptParseResult r = ScriptParser.Parse(Template, null);
        Assert.Equal("사각형", r.Header.Name);
        Assert.Equal(2, r.Header.Parameters.Count);
    }

    /// <summary>
    /// The failure this whole design exists to prevent: a value that lands
    /// nowhere would give a valid drawing at the wrong size.
    /// </summary>
    [Fact]
    public void UnknownParameterIsReportedNotIgnored()
    {
        ScriptParseResult r = ScriptParser.Parse(
            Template, new Dictionary<string, double> { ["Width"] = 2500 });

        ScriptDiagnostic error = Assert.Single(r.Errors);
        Assert.Equal("unknown parameter 'Width' (declared: W, H)", error.Message);
        Assert.Equal(0, error.Line);
        Assert.Equal("unknown parameter 'Width' (declared: W, H)", error.ToString());
    }

    [Fact]
    public void UnknownParameterOnAPlainScriptSaysSo() =>
        Assert.Equal("unknown parameter 'W' (this script declares none)",
            Assert.Single(ScriptParser
                .Parse("rect (0,0) (1,1)", new Dictionary<string, double> { ["W"] = 5 })
                .Errors).Message);

    /// <summary>
    /// A body that reassigns its own parameter defeats every override in
    /// silence — the caller sets W and gets the default width anyway.
    /// </summary>
    [Fact]
    public void BodyMayNotReassignAParameter()
    {
        ScriptParseResult r = ScriptParser.Parse(
            "#param W = 100\nW = 999\nrect (0,0) (W, 10)",
            new Dictionary<string, double> { ["W"] = 2500 });

        ScriptDiagnostic error = Assert.Single(r.Errors);
        Assert.Equal(2, error.Line);
        Assert.Contains("cannot be reassigned", error.Message);

        // The supplied value survives the rejected assignment.
        Assert.Equal(2500d, Assert.IsType<RectDef>(Assert.Single(r.Entities)).P2.X, 10);
    }

    [Fact]
    public void DerivedValuesUnderADifferentNameAreFine()
    {
        ScriptParseResult r = ScriptParser.Parse(
            "#param W = 100\nhalf = W/2\ncircle (0,0) half",
            new Dictionary<string, double> { ["W"] = 800 });

        Assert.Empty(r.Errors);
        Assert.Equal(400d, Assert.IsType<CircleDef>(Assert.Single(r.Entities)).Radius, 10);
    }

    /// <summary>
    /// Binding replaces a number, never a drawing command — which is why the
    /// registered-template path cannot produce broken geometry.
    /// </summary>
    [Theory]
    [InlineData(1000, 2000)]
    [InlineData(50, 25)]
    [InlineData(12345.678, 0.5)]
    public void GeometryStaysValidAcrossSizes(double w, double h)
    {
        RectDef rect = ParseRect(new Dictionary<string, double> { ["W"] = w, ["H"] = h });
        Assert.Equal(w, rect.P2.X, 10);
        Assert.Equal(h, rect.P2.Y, 10);
    }
}
