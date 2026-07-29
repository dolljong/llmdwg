using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LlmDwg.Core.Llm;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LlmDwg.Llm
{
    /// <summary>
    /// Chat completions via OpenRouter's OpenAI-compatible endpoint.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Configuration mirrors esc_dwg's PHP proxy
    /// (<c>deploy/php/api/llm/chat.php</c>) and browser client
    /// (<c>web/src/llm/openrouter.js</c>). The proxy existed because a browser
    /// cannot hold the site owner's key; a desktop add-in uses the user's own
    /// key and talks to OpenRouter directly, so that hop is gone.
    /// </para>
    /// <para>
    /// Reasoning is switched off. From esc_dwg, measured on a detailed H-beam
    /// request: reasoning burned 1,288 of 2,052 output tokens and 35.7s, while
    /// turning it off gave the same drawing in 7.9s for 40% of the cost.
    /// Reasoning effort 'low' did not help — only disabling did. This DSL is
    /// small and fully specified, so there is nothing to reason about. Revisit
    /// if generations start failing the parser more often.
    /// </para>
    /// </remarks>
    public sealed class OpenRouterClient : IChatClient, IDisposable
    {
        public const string Endpoint = "https://openrouter.ai/api/v1/chat/completions";

        /// <summary>Matches chat.php, which pinned this server-side.</summary>
        public const int MaxTokens = 16000;

        public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(120);

        private readonly HttpClient _http;
        private readonly string _apiKey;

        public OpenRouterClient(string apiKey, string modelId)
        {
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                throw new ArgumentException("API key is required", nameof(apiKey));
            }

            _apiKey = apiKey;
            ModelId = modelId;
            _http = new HttpClient { Timeout = Timeout };
        }

        public string ModelId { get; }

        public async Task<string> CompleteAsync(
            IReadOnlyList<ChatMessage> messages, CancellationToken cancellationToken)
        {
            string payload = BuildRequest(messages);

            using (var request = new HttpRequestMessage(HttpMethod.Post, Endpoint))
            {
                request.Content = new StringContent(payload, Encoding.UTF8, "application/json");
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);

                // OpenRouter attributes usage to these; chat.php sent the same pair.
                request.Headers.TryAddWithoutValidation("HTTP-Referer", "https://github.com/llmdwg");
                request.Headers.TryAddWithoutValidation("X-Title", "llmdwg");

                HttpResponseMessage response;
                try
                {
                    response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
                }
                catch (TaskCanceledException e) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new ChatException(
                        "요청이 " + Timeout.TotalSeconds.ToString(CultureInfo.InvariantCulture) +
                        "초 안에 완료되지 않았습니다.", e);
                }
                catch (HttpRequestException e)
                {
                    throw new ChatException("OpenRouter에 연결하지 못했습니다: " + e.Message, e);
                }

                using (response)
                {
                    string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    return ReadReply(body, (int)response.StatusCode);
                }
            }
        }

        internal string BuildRequest(IReadOnlyList<ChatMessage> messages)
        {
            var root = new JObject
            {
                ["model"] = ModelId,
                ["messages"] = new JArray(messages.Select(m => new JObject
                {
                    ["role"] = m.Role,
                    ["content"] = m.Content,
                })),
                // Low but not zero: the grammar is fully specified, so there is
                // nothing to gain from sampling variety here.
                ["temperature"] = 0.2,
                ["max_tokens"] = MaxTokens,
                ["stream"] = false,
                ["reasoning"] = new JObject { ["enabled"] = false },
            };

            return root.ToString(Formatting.None);
        }

        /// <summary>
        /// Pull the assistant text out of a response, or throw something the user
        /// can act on.
        /// </summary>
        internal static string ReadReply(string body, int status)
        {
            JObject root;
            try
            {
                root = JObject.Parse(body);
            }
            catch (JsonException)
            {
                throw new ChatException(
                    "JSON이 아닌 응답을 받았습니다 (HTTP " +
                    status.ToString(CultureInfo.InvariantCulture) + ").");
            }

            // OpenRouter can report a provider failure inside a 200 response, so
            // the error object is checked before the status code.
            JToken? error = root["error"];
            if (error != null && error.Type != JTokenType.Null)
            {
                throw new ChatException(ChatDiagnostics.Describe(ReadError(error, status)));
            }

            if (status < 200 || status >= 300)
            {
                throw new ChatException(ChatDiagnostics.Describe(new ChatErrorInfo(status)));
            }

            JToken? choice = root["choices"]?.FirstOrDefault();
            string? text = choice?["message"]?["content"]?.Value<string>();
            if (!string.IsNullOrWhiteSpace(text))
            {
                return text!;
            }

            string? finishReason =
                choice?["finish_reason"]?.Value<string>() ??
                choice?["native_finish_reason"]?.Value<string>();

            bool hadReasoning =
                choice?["message"]?["reasoning"] != null ||
                choice?["message"]?["reasoning_content"] != null;

            throw new ChatException(ChatDiagnostics.DescribeEmptyReply(finishReason, hadReasoning));
        }

        private static ChatErrorInfo ReadError(JToken error, int status)
        {
            if (error.Type == JTokenType.String)
            {
                return new ChatErrorInfo(status, error.Value<string>());
            }

            JToken? metadata = error["metadata"];
            int? retryAfter = metadata?["retry_after_seconds"]?.Value<int?>();

            var reasons = new List<string>();
            JToken? rawReasons = metadata?["reasons"];
            if (rawReasons is JArray reasonArray)
            {
                reasons.AddRange(reasonArray.Select(r => r.ToString()));
            }
            else if (rawReasons != null && rawReasons.Type != JTokenType.Null)
            {
                reasons.Add(rawReasons.ToString());
            }

            return new ChatErrorInfo(
                status,
                error["message"]?.Value<string>(),
                UnwrapRaw(metadata?["raw"]),
                metadata?["provider_name"]?.Value<string>(),
                reasons,
                error["code"]?.ToString(),
                retryAfter);
        }

        /// <summary>
        /// Dig the useful text out of an upstream provider's error payload.
        /// </summary>
        /// <remarks>
        /// OpenRouter nests it under <c>error.metadata.raw</c>, often as a JSON
        /// string — which is why the top-level message is the useless "Provider
        /// returned error".
        /// </remarks>
        internal static string? UnwrapRaw(JToken? raw)
        {
            if (raw == null || raw.Type == JTokenType.Null)
            {
                return null;
            }

            JToken value = raw;
            if (raw.Type == JTokenType.String)
            {
                string text = raw.Value<string>() ?? string.Empty;
                try
                {
                    value = JToken.Parse(text);
                }
                catch (JsonException)
                {
                    return Truncate(text);
                }
            }

            return Truncate(
                value["error"]?["message"]?.Value<string>() ??
                value["message"]?.Value<string>() ??
                value.ToString(Formatting.None));
        }

        private static string Truncate(string text) =>
            text.Length <= 300 ? text : text.Substring(0, 300);

        public void Dispose() => _http.Dispose();
    }
}
