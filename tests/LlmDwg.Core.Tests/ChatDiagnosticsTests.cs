using LlmDwg.Core.Llm;

namespace LlmDwg.Core.Tests;

/// <summary>
/// The text a user reads when a request fails. "Empty response" with no reason
/// is the version that wastes an afternoon, so the wording is pinned here.
/// </summary>
public class ChatDiagnosticsTests
{
    [Fact]
    public void PrefersTheProvidersOwnWordingOverTheWrapper()
    {
        string text = ChatDiagnostics.Describe(new ChatErrorInfo(
            502,
            message: "Provider returned error",
            rawDetail: "model is overloaded"));

        Assert.StartsWith("model is overloaded", text);
        // The generic wrapper is kept, but demoted to a parenthetical.
        Assert.Contains("(Provider returned error)", text);
    }

    [Fact]
    public void DoesNotRepeatTheWrapperWhenTheDetailAlreadyContainsIt()
    {
        string text = ChatDiagnostics.Describe(new ChatErrorInfo(
            502, message: "overloaded", rawDetail: "the model is overloaded right now"));

        Assert.DoesNotContain("(overloaded)", text);
    }

    [Fact]
    public void FallsBackToTheStatusWhenNothingElseIsGiven() =>
        Assert.Equal("HTTP 500", ChatDiagnostics.Describe(new ChatErrorInfo(500)));

    [Fact]
    public void IncludesProviderReasonsAndCode()
    {
        string text = ChatDiagnostics.Describe(new ChatErrorInfo(
            400,
            message: "bad request",
            providerName: "DeepSeek",
            reasons: new[] { "context_length", "policy" },
            code: "invalid_prompt"));

        Assert.Contains("provider: DeepSeek", text);
        Assert.Contains("reasons: context_length, policy", text);
        Assert.Contains("code: invalid_prompt", text);
    }

    /// <summary>A code that merely repeats the status adds nothing.</summary>
    [Fact]
    public void OmitsACodeThatDuplicatesTheStatus() =>
        Assert.DoesNotContain("code:",
            ChatDiagnostics.Describe(new ChatErrorInfo(429, message: "slow down", code: "429")));

    /// <summary>
    /// These three are the failures a user can actually do something about, so
    /// each one says what.
    /// </summary>
    [Theory]
    [InlineData(401, "API 키가 유효하지 않습니다")]
    [InlineData(402, "잔액이 부족합니다")]
    [InlineData(429, "요청 한도 초과")]
    public void AddsAnActionableHintForTheCommonFailures(int status, string expected) =>
        Assert.Contains(expected, ChatDiagnostics.Describe(new ChatErrorInfo(status)));

    [Fact]
    public void RateLimitIncludesTheRetryDelayWhenGiven() =>
        Assert.Contains("30초 후 재시도",
            ChatDiagnostics.Describe(new ChatErrorInfo(429, retryAfterSeconds: 30)));

    // ── Empty replies ───────────────────────────────────────────────────────

    /// <summary>
    /// esc_dwg hit this repeatedly: reasoning consumes the entire output budget
    /// and the answer never starts. It reads as a hang, not an error.
    /// </summary>
    [Fact]
    public void TokenLimitBeforeAnyOutputIsNamedAsSuch() =>
        Assert.Contains("토큰 한도", ChatDiagnostics.DescribeEmptyReply("length", false));

    [Fact]
    public void ReasoningWithoutAnAnswerIsNamedAsSuch()
    {
        string text = ChatDiagnostics.DescribeEmptyReply("stop", hadReasoningText: true);
        Assert.Contains("추론만 반환", text);
        Assert.Contains("stop", text);
    }

    [Fact]
    public void OtherwiseReportsTheFinishReason() =>
        Assert.Contains("content_filter", ChatDiagnostics.DescribeEmptyReply("content_filter", false));

    [Fact]
    public void MissingFinishReasonBecomesUnknown() =>
        Assert.Contains("unknown", ChatDiagnostics.DescribeEmptyReply(null, false));
}
