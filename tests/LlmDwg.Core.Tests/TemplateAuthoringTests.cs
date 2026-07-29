using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LlmDwg.Core.Llm;
using LlmDwg.Core.Script;
using LlmDwg.Core.Templates;

namespace LlmDwg.Core.Tests;

/// <summary>
/// Turning a one-off script into a registered object. The check that matters is
/// that the defaults still draw the original — a template which quietly dropped
/// a command would be reused for months before anyone noticed.
/// </summary>
public class TemplateAuthoringTests
{
    private const string OneOff = """
        rect (0, 0) (800, 400)
        circle (400, 200) 100
        """;

    private static Agent AgentWith(params string[] replies) =>
        new(new ScriptedChatClient(replies), TemplateStoreTests.Store);

    [Fact]
    public async Task LiftsTheDefiningNumbersIntoAHeader()
    {
        const string authored = """
            #meta name: 구멍 뚫린 판
            #meta tags: 판, plate
            #param B = 800 : 폭
            #param H = 400 : 높이
            #param R = 100 : 구멍 반지름
            rect (0, 0) (B, H)
            circle (B/2, H/2) R
            """;

        string? result = await AgentWith(authored).AuthorTemplateAsync(OneOff);

        Assert.NotNull(result);
        MetaHeader header = ScriptParser.Parse(result!).Header;
        Assert.Equal("구멍 뚫린 판", header.Name);
        Assert.Equal(new[] { "B", "H", "R" }, header.Parameters.Select(p => p.Name));
    }

    /// <summary>
    /// A template whose defaults draw something different from the script it
    /// came from is silently wrong forever after. Rejected and fed back.
    /// </summary>
    [Fact]
    public async Task RejectsATemplateThatLosesGeometry()
    {
        const string lostTheCircle = """
            #meta name: 판
            #param B = 800 : 폭
            rect (0, 0) (B, 400)
            """;

        const string corrected = """
            #meta name: 판
            #param B = 800 : 폭
            rect (0, 0) (B, 400)
            circle (B/2, 200) 100
            """;

        var client = new ScriptedChatClient(lostTheCircle, corrected);
        string? result = await new Agent(client, TemplateStoreTests.Store)
            .AuthorTemplateAsync(OneOff);

        Assert.NotNull(result);
        Assert.Equal(2, client.CallCount);
        Assert.Contains("draws 1 entities, but the original script drew 2",
            client.Requests[1].Last().Content);
    }

    [Fact]
    public async Task RejectsATemplateWithNoParameters()
    {
        var client = new ScriptedChatClient(
            "#meta name: 판\nrect (0,0) (800,400)\ncircle (400,200) 100",
            "#meta name: 판\n#param B = 800\nrect (0,0) (B,400)\ncircle (B/2,200) 100");

        Assert.NotNull(await new Agent(client, TemplateStoreTests.Store).AuthorTemplateAsync(OneOff));
        Assert.Contains("declares no #param", client.Requests[1].Last().Content);
    }

    [Fact]
    public async Task RejectsATemplateWithNoName()
    {
        var client = new ScriptedChatClient(
            "#param B = 800\nrect (0,0) (B,400)\ncircle (B/2,200) 100",
            "#meta name: 판\n#param B = 800\nrect (0,0) (B,400)\ncircle (B/2,200) 100");

        Assert.NotNull(await new Agent(client, TemplateStoreTests.Store).AuthorTemplateAsync(OneOff));
        Assert.Contains("no `#meta name:` line", client.Requests[1].Last().Content);
    }

    [Fact]
    public async Task GivesUpRatherThanRegisteringSomethingBroken()
    {
        var client = new ScriptedChatClient("nonsense", "still nonsense", "nonsense again");
        Assert.Null(await new Agent(client, TemplateStoreTests.Store).AuthorTemplateAsync(OneOff));
    }

    /// <summary>The authored template must actually be resizable afterwards.</summary>
    [Fact]
    public async Task AuthoredTemplateBindsItsParameters()
    {
        const string authored = """
            #meta name: 판
            #param B = 800 : 폭
            #param H = 400 : 높이
            rect (0, 0) (B, H)
            circle (B/2, H/2) 100
            """;

        string? result = await AgentWith(authored).AuthorTemplateAsync(OneOff);

        ScriptParseResult resized = ScriptParser.Parse(
            result!, new Dictionary<string, double> { ["B"] = 2000 });

        Assert.Empty(resized.Errors);
        Assert.Equal(2000d, Assert.Single(resized.Entities.OfType<RectDef>()).P2.X, 10);
    }
}

public class TemplateSaveTests
{
    [Theory]
    [InlineData("box-culvert")]
    [InlineData("plate_v2")]
    [InlineData("A1")]
    public void AcceptsFilenameSafeIds(string id) => Assert.True(TemplateStore.IsValidId(id));

    /// <summary>
    /// The id becomes a file name and is typed at the AutoCAD command line, so
    /// path separators, spaces and non-ASCII are all out.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("박스암거")]
    [InlineData("my template")]
    [InlineData("../escape")]
    [InlineData("a/b")]
    [InlineData("a.b")]
    public void RejectsUnsafeIds(string id) => Assert.False(TemplateStore.IsValidId(id));

    [Fact]
    public void RejectsAnIdThatIsTooLong() =>
        Assert.False(TemplateStore.IsValidId(new string('a', 65)));

    [Fact]
    public void SavesAndReloads()
    {
        string dir = Path.Combine(Path.GetTempPath(), "llmdwg-save-" + Guid.NewGuid().ToString("N"));
        try
        {
            const string source = "#meta name: 시험용\n#param B = 10 : 폭\nrect (0,0) (B,B)\n";
            string path = TemplateStore.Save(dir, "test-plate", source);

            Assert.True(File.Exists(path));
            Assert.EndsWith("test-plate.dsl", path);

            Template saved = TemplateStore.Load(dir).Find("test-plate")!;
            Assert.Equal("시험용", saved.DisplayName);
            Assert.Equal(10d, saved.Header.Find("B")!.DefaultValue, 10);
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [Fact]
    public void SaveRefusesAnUnsafeId() =>
        Assert.Throws<ArgumentException>(
            () => TemplateStore.Save(Path.GetTempPath(), "../evil", "rect (0,0) (1,1)"));
}
