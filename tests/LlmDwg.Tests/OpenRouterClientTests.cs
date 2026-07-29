using System.Collections.Generic;
using LlmDwg.Core.Llm;
using LlmDwg.Llm;
using Newtonsoft.Json.Linq;
using Xunit;

namespace LlmDwg.Tests
{
    /// <summary>
    /// Reading OpenRouter's responses. The wording of each failure is decided in
    /// LlmDwg.Core and tested there; this covers getting the right facts out of
    /// the payload in the first place.
    /// </summary>
    public class OpenRouterClientTests
    {
        private static string Read(string body, int status = 200) =>
            OpenRouterClient.ReadReply(body, status);

        [Fact]
        public void ReadsTheAssistantText()
        {
            string body = @"{""choices"":[{""message"":{""content"":""circle (0,0) 100""},
                             ""finish_reason"":""stop""}]}";

            Assert.Equal("circle (0,0) 100", Read(body));
        }

        /// <summary>
        /// OpenRouter can report a provider failure inside an HTTP 200, so the
        /// error object has to be checked before the status code.
        /// </summary>
        [Fact]
        public void ErrorInsideA200IsStillAnError()
        {
            string body = @"{""error"":{""message"":""Provider returned error"",
                             ""metadata"":{""provider_name"":""DeepSeek""}}}";

            ChatException e = Assert.Throws<ChatException>(() => Read(body));
            Assert.Contains("Provider returned error", e.Message);
            Assert.Contains("provider: DeepSeek", e.Message);
        }

        /// <summary>
        /// The useful text is nested under <c>error.metadata.raw</c>, often as a
        /// JSON string — which is why the top-level message is the useless
        /// "Provider returned error".
        /// </summary>
        [Fact]
        public void UnwrapsTheProvidersOwnMessageFromANestedJsonString()
        {
            string body =
                @"{""error"":{""message"":""Provider returned error"",""metadata"":{""raw"":
                  ""{\""error\"":{\""message\"":\""context length exceeded\""}}""}}}";

            ChatException e = Assert.Throws<ChatException>(() => Read(body, 400));
            Assert.StartsWith("context length exceeded", e.Message);
        }

        [Fact]
        public void UnwrapsAPlainStringDetail()
        {
            Assert.Equal("upstream exploded", OpenRouterClient.UnwrapRaw(JToken.Parse(@"""upstream exploded""")));
            Assert.Null(OpenRouterClient.UnwrapRaw(null));
            Assert.Null(OpenRouterClient.UnwrapRaw(JValue.CreateNull()));
        }

        [Fact]
        public void LongDetailsAreTruncated()
        {
            string detail = OpenRouterClient.UnwrapRaw(JToken.Parse("\"" + new string('x', 900) + "\""))!;
            Assert.Equal(300, detail.Length);
        }

        [Theory]
        [InlineData(401, "API 키가 유효하지 않습니다")]
        [InlineData(402, "잔액이 부족합니다")]
        public void StatusOnlyFailuresStillExplainThemselves(int status, string expected)
        {
            ChatException e = Assert.Throws<ChatException>(() => Read(@"{}", status));
            Assert.Contains(expected, e.Message);
        }

        [Fact]
        public void RateLimitCarriesTheRetryDelay()
        {
            string body = @"{""error"":{""message"":""rate limited"",
                             ""metadata"":{""retry_after_seconds"":30}}}";

            Assert.Contains("30초", Assert.Throws<ChatException>(() => Read(body, 429)).Message);
        }

        [Fact]
        public void NonJsonResponseSaysSo()
        {
            ChatException e = Assert.Throws<ChatException>(() => Read("<html>502</html>", 502));
            Assert.Contains("JSON이 아닌 응답", e.Message);
            Assert.Contains("502", e.Message);
        }

        /// <summary>
        /// Reasoning eating the entire output budget looks like a hang, not an
        /// error — so it gets named.
        /// </summary>
        [Fact]
        public void EmptyContentWithLengthFinishIsDiagnosed()
        {
            string body = @"{""choices"":[{""message"":{""content"":""""},""finish_reason"":""length""}]}";
            Assert.Contains("토큰 한도", Assert.Throws<ChatException>(() => Read(body)).Message);
        }

        [Fact]
        public void ReasoningWithoutAnAnswerIsDiagnosed()
        {
            string body = @"{""choices"":[{""message"":{""content"":"""",""reasoning"":""hmm...""},
                             ""finish_reason"":""stop""}]}";

            Assert.Contains("추론만 반환", Assert.Throws<ChatException>(() => Read(body)).Message);
        }

        [Fact]
        public void FallsBackToNativeFinishReason()
        {
            string body = @"{""choices"":[{""message"":{""content"":""""},
                             ""native_finish_reason"":""content_filter""}]}";

            Assert.Contains("content_filter", Assert.Throws<ChatException>(() => Read(body)).Message);
        }

        // ── Request shape ───────────────────────────────────────────────────

        /// <summary>
        /// Reasoning is off deliberately. From esc_dwg: it burned 1,288 of 2,052
        /// output tokens and 35.7s on a request that took 7.9s without it, for
        /// the same drawing. Nothing in this DSL needs reasoning.
        /// </summary>
        [Fact]
        public void RequestPinsTheSettingsThatCostMoney()
        {
            using (var client = new OpenRouterClient("sk-test-key", "deepseek/deepseek-v4-flash"))
            {
                JObject body = JObject.Parse(client.BuildRequest(new[]
                {
                    ChatMessage.System("spec"),
                    ChatMessage.User("원 하나"),
                }));

                Assert.Equal("deepseek/deepseek-v4-flash", body["model"]!.Value<string>());
                Assert.Equal(16000, body["max_tokens"]!.Value<int>());
                Assert.False(body["stream"]!.Value<bool>());
                Assert.False(body["reasoning"]!["enabled"]!.Value<bool>());
                Assert.Equal(0.2, body["temperature"]!.Value<double>(), 10);

                var messages = (JArray)body["messages"]!;
                Assert.Equal(2, messages.Count);
                Assert.Equal("system", messages[0]["role"]!.Value<string>());
                Assert.Equal("원 하나", messages[1]["content"]!.Value<string>());
            }
        }

        [Fact]
        public void RefusesToBeBuiltWithoutAKey() =>
            Assert.Throws<System.ArgumentException>(
                () => new OpenRouterClient("  ", ModelCatalog.DefaultModelId));

        [Fact]
        public void DefaultModelIsTheCheapOne() =>
            Assert.Equal("deepseek/deepseek-v4-flash", ModelCatalog.DefaultModelId);
    }
}
