using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LlmDwg.Core.Llm;
using LlmDwg.Core.Script;
using LlmDwg.Core.Templates;

namespace LlmDwg.Core.Tests;

/// <summary>
/// A chat client that replays a fixed list of replies.
/// </summary>
/// <remarks>
/// The whole reason <see cref="IChatClient"/> is one method: the router, the
/// repair loop and both draw paths are exercised here with no network, no API
/// key and no AutoCAD. What is left untested by this file is the HTTP call
/// itself, which is the part with the least logic in it.
/// </remarks>
internal sealed class ScriptedChatClient : IChatClient
{
    private readonly Queue<string> _replies;

    public ScriptedChatClient(params string[] replies) => _replies = new Queue<string>(replies);

    public string ModelId => "scripted/test";

    /// <summary>Every conversation the agent sent, in order.</summary>
    public List<IReadOnlyList<ChatMessage>> Requests { get; } = new();

    public int CallCount => Requests.Count;

    public Task<string> CompleteAsync(
        IReadOnlyList<ChatMessage> messages, CancellationToken cancellationToken)
    {
        Requests.Add(messages);
        if (_replies.Count == 0)
        {
            throw new ChatException("the fake client ran out of scripted replies");
        }

        return Task.FromResult(_replies.Dequeue());
    }
}

public class RouteDecisionTests
{
    [Fact]
    public void ReadsTemplateAndParameters()
    {
        RouteDecision d = RouteDecision.Parse("template: box-culvert\nparams: B=2500 H=2200");

        Assert.True(d.Matched);
        Assert.Equal("box-culvert", d.TemplateId);
        Assert.Equal(2500d, d.Parameters["B"], 10);
        Assert.Equal(2200d, d.Parameters["H"], 10);
        Assert.Empty(d.Problems);
    }

    [Fact]
    public void ParametersAreOptional()
    {
        RouteDecision d = RouteDecision.Parse("template: box-culvert");
        Assert.True(d.Matched);
        Assert.Empty(d.Parameters);
    }

    [Theory]
    [InlineData("template: none")]
    [InlineData("template: NONE")]
    [InlineData("template: 없음")]
    [InlineData("template: null")]
    [InlineData("아무것도 없습니다")]
    [InlineData("")]
    public void RecognisesNoMatch(string reply) => Assert.False(RouteDecision.Parse(reply).Matched);

    /// <summary>
    /// A small model wraps, capitalises and re-punctuates its answer without
    /// changing what it decided. None of that is worth a round trip to correct.
    /// </summary>
    [Theory]
    [InlineData("```\ntemplate: box-culvert\nparams: B=2500\n```")]
    [InlineData("Template = box-culvert\nParams = B=2500")]
    [InlineData("- template: \"box-culvert\"\n- params: B=2500")]
    [InlineData("template: box-culvert.\nparams: B=2500")]
    public void ToleratesFormattingNoise(string reply)
    {
        RouteDecision d = RouteDecision.Parse(reply);
        Assert.Equal("box-culvert", d.TemplateId);
        Assert.Equal(2500d, d.Parameters["B"], 10);
    }

    [Fact]
    public void UnreadableValuesAreReportedNotDropped()
    {
        RouteDecision d = RouteDecision.Parse("template: box-culvert\nparams: B=2.5m H=2200");

        Assert.Equal(2200d, d.Parameters["H"], 10);
        Assert.False(d.Parameters.ContainsKey("B"));
        Assert.Single(d.Problems);
    }
}

public class AgentTests
{
    private static TemplateStore Templates => TemplateStoreTests.Store;

    private static TemplateStore NoTemplates =>
        TemplateStore.Load(Path.Combine(Path.GetTempPath(), "llmdwg-empty-" + Guid.NewGuid().ToString("N")));

    // ── Path A: a registered object ─────────────────────────────────────────

    [Fact]
    public async Task RoutesToATemplateAndBindsItsParameters()
    {
        var client = new ScriptedChatClient("template: box-culvert\nparams: B=2500 H=2200");
        var agent = new Agent(client, Templates);

        DrawRequestResult result = await agent.DrawAsync("내폭 2500 내높이 2200 박스암거 그려줘");

        Assert.True(result.Ok);
        Assert.Equal(DrawPath.Template, result.Path);
        Assert.Equal("box-culvert", result.TemplateId);
        Assert.Equal(1, client.CallCount);   // one call, no script generation

        // The template's own geometry, resized: outer width is B + 2*Tw.
        RectDef outer = Assert.Single(result.Parsed!.Entities.OfType<RectDef>());
        Assert.Equal(2500 + (2 * 350), outer.P2.X, 10);
    }

    /// <summary>
    /// The catalog is what makes routing possible, so it has to reach the model.
    /// </summary>
    [Fact]
    public async Task RoutingPromptCarriesTheCatalog()
    {
        var client = new ScriptedChatClient("template: none", "circle (0,0) 100");
        await new Agent(client, Templates).DrawAsync("아무거나");

        string systemPrompt = client.Requests[0].First(m => m.Role == ChatMessage.SystemRole).Content;
        Assert.Contains("box-culvert", systemPrompt);
        Assert.Contains("param B", systemPrompt);
    }

    /// <summary>
    /// A hallucinated parameter name is refused by the parser, and the retry
    /// tells the model exactly which names exist.
    /// </summary>
    [Fact]
    public async Task RepairsAnInventedParameterName()
    {
        var client = new ScriptedChatClient(
            "template: box-culvert\nparams: Width=2500",
            "template: box-culvert\nparams: B=2500");

        DrawRequestResult result = await new Agent(client, Templates).DrawAsync("박스암거");

        Assert.True(result.Ok);
        Assert.Equal(DrawPath.Template, result.Path);
        Assert.Equal(2, client.CallCount);

        string correction = client.Requests[1].Last().Content;
        Assert.Contains("unknown parameter 'Width'", correction);
        Assert.Contains("B, H, Tw, Tt, Tb, Ht, Hb", correction);
    }

    /// <summary>
    /// When routing cannot be salvaged, writing a script is the fallback —
    /// better than refusing outright.
    /// </summary>
    [Fact]
    public async Task FallsThroughToGenerationWhenTheTemplateCannotBeBound()
    {
        var client = new ScriptedChatClient(
            "template: box-culvert\nparams: Width=2500",
            "template: box-culvert\nparams: AlsoWrong=1",
            "rect (0,0) (100,100)");

        DrawRequestResult result = await new Agent(client, Templates).DrawAsync("박스암거");

        Assert.True(result.Ok);
        Assert.Equal(DrawPath.Generated, result.Path);
        Assert.Equal(3, client.CallCount);
    }

    [Fact]
    public async Task UnknownTemplateIdFallsThroughToGeneration()
    {
        var client = new ScriptedChatClient("template: no-such-thing", "circle (0,0) 50");
        DrawRequestResult result = await new Agent(client, Templates).DrawAsync("무언가");

        Assert.True(result.Ok);
        Assert.Equal(DrawPath.Generated, result.Path);
    }

    // ── Path B: writing a script ────────────────────────────────────────────

    [Fact]
    public async Task GeneratesAScriptWhenNothingIsRegistered()
    {
        var client = new ScriptedChatClient("circle (0,0) 250");
        DrawRequestResult result = await new Agent(client, NoTemplates).DrawAsync("반지름 250 원");

        Assert.True(result.Ok);
        Assert.Equal(DrawPath.Generated, result.Path);
        Assert.Equal(1, client.CallCount);   // no catalog, so no routing call
        Assert.Equal(250d, Assert.IsType<CircleDef>(Assert.Single(result.Parsed!.Entities)).Radius, 10);
    }

    [Fact]
    public async Task StripsCodeFences()
    {
        var client = new ScriptedChatClient("```llmdwg\ncircle (0,0) 100\n```");
        DrawRequestResult result = await new Agent(client, NoTemplates).DrawAsync("원");

        Assert.True(result.Ok);
        Assert.Equal("circle (0,0) 100", result.Script);
    }

    /// <summary>
    /// The parser is the verifier: its per-line diagnostics go straight back to
    /// the model. This loop is what makes a small, cheap model usable.
    /// </summary>
    [Fact]
    public async Task FeedsParseErrorsBackAndRecovers()
    {
        var client = new ScriptedChatClient(
            "text (0,0) CM \"라벨\"",          // height missing — the classic mistake
            "text (0,0) CM 100 \"라벨\"");

        DrawRequestResult result = await new Agent(client, NoTemplates).DrawAsync("라벨 하나");

        Assert.True(result.Ok);
        Assert.Equal(2, client.CallCount);

        string repair = client.Requests[1].Last().Content;
        Assert.Contains("failed to parse", repair);
        Assert.Contains("text is missing its height", repair);
        Assert.Contains("line 1", repair);
    }

    [Fact]
    public async Task GivesUpAfterTheRepairBudget()
    {
        var client = new ScriptedChatClient("nonsense", "still nonsense", "nonsense again");
        DrawRequestResult result = await new Agent(client, NoTemplates).DrawAsync("무언가");

        Assert.False(result.Ok);
        Assert.Equal(Agent.MaxRepairs + 1, client.CallCount);

        // The last attempt is handed back so the user can fix it by hand rather
        // than losing the work.
        Assert.Equal("nonsense again", result.Script);
    }

    /// <summary>A script that parses but draws nothing is a failed generation.</summary>
    [Fact]
    public async Task EmptyGeometryCountsAsFailure()
    {
        var client = new ScriptedChatClient("H = 100", "H = 100", "H = 100");
        DrawRequestResult result = await new Agent(client, NoTemplates).DrawAsync("무언가");

        Assert.False(result.Ok);
        Assert.Contains("produced no geometry", client.Requests[1].Last().Content);
    }

    // ── Revision ────────────────────────────────────────────────────────────

    /// <summary>
    /// A follow-up edits what is on screen. Routing is skipped: the user is
    /// changing this drawing, not asking for a different object.
    /// </summary>
    [Fact]
    public async Task RevisionSkipsRoutingAndSendsTheCurrentScript()
    {
        var client = new ScriptedChatClient("circle (0,0) 100\ncircle (0,0) 200");

        DrawRequestResult result = await new Agent(client, Templates)
            .DrawAsync("원을 하나 더 넣어줘", currentScript: "circle (0,0) 100");

        Assert.True(result.Ok);
        Assert.Equal(1, client.CallCount);
        Assert.Equal(DrawPath.Generated, result.Path);
        Assert.Contains(client.Requests[0], m => m.Content.Contains("The current script is"));
    }

    // ── Reporting ───────────────────────────────────────────────────────────

    [Fact]
    public async Task ReportsProgressAndCounts()
    {
        var messages = new List<string>();
        var client = new ScriptedChatClient("template: box-culvert\nparams: B=2500");

        DrawRequestResult result = await new Agent(client, Templates)
            .DrawAsync("박스암거", onProgress: messages.Add);

        Assert.Equal(1, result.ModelCalls);
        Assert.NotEmpty(messages);
        Assert.Equal(messages, result.Log);
    }
}
