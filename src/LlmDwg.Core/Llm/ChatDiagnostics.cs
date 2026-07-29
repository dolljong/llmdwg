using System.Collections.Generic;
using System.Globalization;

namespace LlmDwg.Core.Llm
{
    /// <summary>An error payload from the provider, flattened.</summary>
    public sealed class ChatErrorInfo
    {
        public ChatErrorInfo(
            int status,
            string? message = null,
            string? rawDetail = null,
            string? providerName = null,
            IReadOnlyList<string>? reasons = null,
            string? code = null,
            int? retryAfterSeconds = null)
        {
            Status = status;
            Message = message ?? string.Empty;
            RawDetail = rawDetail ?? string.Empty;
            ProviderName = providerName ?? string.Empty;
            Reasons = reasons ?? new List<string>();
            Code = code ?? string.Empty;
            RetryAfterSeconds = retryAfterSeconds;
        }

        public int Status { get; }

        /// <summary>OpenRouter's own wrapper message, often just "Provider returned error".</summary>
        public string Message { get; }

        /// <summary>The upstream provider's wording, dug out of <c>error.metadata.raw</c>.</summary>
        public string RawDetail { get; }

        public string ProviderName { get; }

        public IReadOnlyList<string> Reasons { get; }

        public string Code { get; }

        public int? RetryAfterSeconds { get; }
    }

    /// <summary>
    /// Turns provider failures into messages that say what to do about them.
    /// </summary>
    /// <remarks>
    /// Ported from esc_dwg's <c>openrouter.js</c>, where the wording was worked
    /// out against real failures. Kept in Core, away from the HTTP call, so the
    /// rules are unit-testable — this is the code a user reads on a bad day, and
    /// "empty response" with no reason is the version that wastes an afternoon.
    /// </remarks>
    public static class ChatDiagnostics
    {
        /// <summary>Build the most specific message the payload allows.</summary>
        public static string Describe(ChatErrorInfo error)
        {
            var parts = new List<string>();

            // Prefer the provider's own wording over OpenRouter's generic wrapper:
            // "Provider returned error" tells nobody anything.
            string headline =
                error.RawDetail.Length > 0 ? error.RawDetail :
                error.Message.Length > 0 ? error.Message :
                "HTTP " + error.Status.ToString(CultureInfo.InvariantCulture);

            parts.Add(headline);

            if (error.RawDetail.Length > 0 && error.Message.Length > 0 &&
                !error.RawDetail.Contains(error.Message))
            {
                parts.Add("(" + error.Message + ")");
            }

            if (error.ProviderName.Length > 0)
            {
                parts.Add("provider: " + error.ProviderName);
            }

            if (error.Reasons.Count > 0)
            {
                parts.Add("reasons: " + string.Join(", ", error.Reasons));
            }

            if (error.Code.Length > 0 &&
                error.Code != error.Status.ToString(CultureInfo.InvariantCulture))
            {
                parts.Add("code: " + error.Code);
            }

            switch (error.Status)
            {
                case 401:
                    parts.Add("→ API 키가 유효하지 않습니다");
                    break;
                case 402:
                    parts.Add("→ OpenRouter 잔액이 부족합니다");
                    break;
                case 429:
                    parts.Add(error.RetryAfterSeconds.HasValue
                        ? "→ 요청 한도 초과, " +
                          error.RetryAfterSeconds.Value.ToString(CultureInfo.InvariantCulture) +
                          "초 후 재시도"
                        : "→ 요청 한도 초과, 잠시 후 재시도");
                    break;
            }

            return string.Join(" · ", parts);
        }

        /// <summary>
        /// Explain a 200 response that carried no usable text.
        /// </summary>
        /// <remarks>
        /// Empty content has several distinct causes and they call for different
        /// responses — retry, shorten the prompt, or change model. Saying which
        /// one it was is the difference between a fixable error and a shrug.
        /// </remarks>
        public static string DescribeEmptyReply(string? finishReason, bool hadReasoningText)
        {
            string reason = string.IsNullOrEmpty(finishReason) ? "unknown" : finishReason!;

            if (reason == "length")
            {
                return "모델이 답을 내기 전에 토큰 한도에 도달했습니다 — " +
                       "추론(reasoning)이 예산을 모두 소진했을 가능성이 큽니다.";
            }

            if (hadReasoningText)
            {
                return "모델이 추론만 반환하고 답을 내지 않았습니다 (finish_reason: " + reason + ").";
            }

            return "모델이 빈 응답을 반환했습니다 (finish_reason: " + reason + ").";
        }
    }
}
