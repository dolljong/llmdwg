using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LlmDwg.Core.Script;
using LlmDwg.Core.Templates;

namespace LlmDwg.Core.Llm
{
    /// <summary>Which of the two paths a request took.</summary>
    public enum DrawPath
    {
        /// <summary>A registered template, resized through its declared parameters.</summary>
        Template,

        /// <summary>A script written from scratch for a shape nothing covers.</summary>
        Generated,
    }

    /// <summary>The model's answer to "is this already registered?".</summary>
    public sealed class RouteDecision
    {
        private RouteDecision(string templateId, IReadOnlyDictionary<string, double> parameters,
                              IReadOnlyList<string> problems)
        {
            TemplateId = templateId;
            Parameters = parameters;
            Problems = problems;
        }

        /// <summary>Empty when nothing registered fits.</summary>
        public string TemplateId { get; }

        public IReadOnlyDictionary<string, double> Parameters { get; }

        /// <summary>Values the reply contained but could not be read.</summary>
        public IReadOnlyList<string> Problems { get; }

        public bool Matched => TemplateId.Length > 0;

        public static RouteDecision None() =>
            new RouteDecision(string.Empty,
                new Dictionary<string, double>(StringComparer.Ordinal), Array.Empty<string>());

        /// <summary>
        /// Read the two-line routing reply.
        /// </summary>
        /// <remarks>
        /// Lenient on purpose. A small fast model will occasionally wrap the
        /// answer in a code fence, capitalise the key, or use `=` instead of
        /// `:` — none of which change what it decided, and none of which are
        /// worth a round trip to correct.
        /// </remarks>
        public static RouteDecision Parse(string reply)
        {
            string text = Agent.StripCodeFence(reply ?? string.Empty);
            string templateId = string.Empty;
            string rawParameters = string.Empty;

            foreach (string raw in text.Replace("\r\n", "\n").Split('\n'))
            {
                string line = raw.Trim().TrimStart('-', '*', ' ');
                int separator = line.IndexOfAny(new[] { ':', '=' });
                if (separator <= 0)
                {
                    continue;
                }

                string key = line.Substring(0, separator).Trim().ToLowerInvariant();
                string value = line.Substring(separator + 1).Trim();

                if (key == "template" && templateId.Length == 0)
                {
                    // Quotes and trailing punctuation are common; ids never contain them.
                    templateId = value.Trim('"', '\'', '`', '.', ',');
                }
                else if (key == "params" || key == "parameters")
                {
                    rawParameters = value;
                }
            }

            if (templateId.Length == 0 ||
                templateId.Equals("none", StringComparison.OrdinalIgnoreCase) ||
                templateId.Equals("null", StringComparison.OrdinalIgnoreCase) ||
                templateId == "없음")
            {
                return None();
            }

            IReadOnlyDictionary<string, double> values =
                ParameterValues.Parse(rawParameters, out IReadOnlyList<string> problems);

            return new RouteDecision(templateId, values, problems);
        }
    }

    /// <summary>What the agent produced for a request.</summary>
    public sealed class DrawRequestResult
    {
        public DrawRequestResult(bool ok, DrawPath path, string templateId, string script,
                                 ScriptParseResult? parsed, int modelCalls, IReadOnlyList<string> log)
        {
            Ok = ok;
            Path = path;
            TemplateId = templateId;
            Script = script;
            Parsed = parsed;
            ModelCalls = modelCalls;
            Log = log;
        }

        /// <summary>True when <see cref="Parsed"/> holds drawable geometry.</summary>
        public bool Ok { get; }

        public DrawPath Path { get; }

        /// <summary>Empty unless <see cref="Path"/> is <see cref="DrawPath.Template"/>.</summary>
        public string TemplateId { get; }

        /// <summary>The script that was run — a template's source, or what the model wrote.</summary>
        public string Script { get; }

        public ScriptParseResult? Parsed { get; }

        /// <summary>How many times the model was called, for cost accounting.</summary>
        public int ModelCalls { get; }

        /// <summary>Human-readable trace of what happened, for the command line and the palette.</summary>
        public IReadOnlyList<string> Log { get; }
    }

    /// <summary>
    /// Turns a natural-language request into drawable geometry.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Two paths, and the split is the point of the whole design:
    /// </para>
    /// <list type="number">
    /// <item><b>Registered object.</b> The model picks an id and returns numbers.
    /// It never writes geometry, so the drawing is whatever the template always
    /// draws — the worst a wrong number can do is produce a valid shape at the
    /// wrong size. Cheap, fast, and reliable enough for a small model.</item>
    /// <item><b>New object.</b> The model writes a whole script, which the
    /// parser then verifies. Errors go straight back with their line numbers,
    /// up to <see cref="MaxRepairs"/> times.</item>
    /// </list>
    /// <para>
    /// The repair loop is ported from esc_dwg's <c>agent.js</c>. The parser is
    /// the verifier — it already returns structured per-line diagnostics, so a
    /// failed generation can be fed back verbatim. Free and cheap models vary a
    /// lot in quality, and this loop is what makes them usable.
    /// </para>
    /// </remarks>
    public sealed class Agent
    {
        /// <summary>Repair attempts after the first generation, matching esc_dwg.</summary>
        public const int MaxRepairs = 2;

        private readonly IChatClient _client;
        private readonly TemplateStore _templates;

        public Agent(IChatClient client, TemplateStore templates)
        {
            _client = client ?? throw new ArgumentNullException(nameof(client));
            _templates = templates ?? throw new ArgumentNullException(nameof(templates));
        }

        /// <summary>
        /// Resolve a request to geometry.
        /// </summary>
        /// <param name="request">What the user asked for, in their own words.</param>
        /// <param name="currentScript">
        /// The script already on screen, when the request is a revision of it.
        /// Skips routing — a follow-up edits what is there rather than starting over.
        /// </param>
        /// <param name="onProgress">Status callback, for a UI that wants to show one.</param>
        public async Task<DrawRequestResult> DrawAsync(
            string request,
            string? currentScript = null,
            Action<string>? onProgress = null,
            CancellationToken cancellationToken = default)
        {
            var log = new List<string>();
            int calls = 0;

            void Report(string message)
            {
                log.Add(message);
                onProgress?.Invoke(message);
            }

            bool isRevision = !string.IsNullOrWhiteSpace(currentScript);

            // ── Path A: a registered object ─────────────────────────────────
            if (!isRevision && _templates.Templates.Count > 0)
            {
                Report("등록된 템플릿 확인 중…");
                string routingReply = await _client.CompleteAsync(
                    new[]
                    {
                        ChatMessage.System(ScriptSpec.RoutingPrompt(_templates.BuildCatalog())),
                        ChatMessage.User(request),
                    },
                    cancellationToken).ConfigureAwait(false);
                calls++;

                RouteDecision decision = RouteDecision.Parse(routingReply);
                if (decision.Matched)
                {
                    Template? template = _templates.Find(decision.TemplateId);
                    if (template == null)
                    {
                        Report("'" + decision.TemplateId + "' 템플릿이 없어 새로 작성합니다.");
                    }
                    else
                    {
                        foreach (string problem in decision.Problems)
                        {
                            Report("제원을 읽지 못함: " + problem);
                        }

                        TemplateBinding binding = await TryBindTemplateAsync(
                            template, decision.Parameters, request, Report, cancellationToken)
                            .ConfigureAwait(false);

                        calls += binding.ExtraCalls;

                        if (binding.Parsed != null)
                        {
                            return new DrawRequestResult(
                                true, DrawPath.Template, template.Id, template.Source,
                                binding.Parsed, calls, log);
                        }

                        Report("템플릿 제원을 맞추지 못해 새로 작성합니다.");
                    }
                }
                else
                {
                    Report("해당하는 템플릿 없음 — 새로 작성합니다.");
                }
            }

            // ── Path B: write a script ──────────────────────────────────────
            var messages = new List<ChatMessage>
            {
                ChatMessage.System(ScriptSpec.GenerationPrompt(asTemplate: false)),
            };

            foreach (FewShotExample example in ScriptSpec.GenerationExamples)
            {
                messages.Add(ChatMessage.User(example.Request));
                messages.Add(ChatMessage.Assistant(example.Reply));
            }

            if (isRevision)
            {
                messages.Add(ChatMessage.User(
                    "The current script is:\n```\n" + currentScript!.Trim() + "\n```\n" +
                    "Apply the next request to it and reply with the complete updated script."));
            }

            messages.Add(ChatMessage.User(request));

            string script = string.Empty;
            ScriptParseResult? parsed = null;

            for (int attempt = 0; attempt <= MaxRepairs; attempt++)
            {
                Report(attempt == 0
                    ? "스크립트 작성 중…"
                    : "오류 수정 중… (" + attempt + "/" + MaxRepairs + ")");

                string reply = await _client.CompleteAsync(messages, cancellationToken)
                    .ConfigureAwait(false);
                calls++;

                script = StripCodeFence(reply);
                parsed = ScriptParser.Parse(script);

                if (parsed.Ok)
                {
                    Report("엔티티 " + parsed.Entities.Count + "개");
                    return new DrawRequestResult(
                        true, DrawPath.Generated, string.Empty, script, parsed, calls, log);
                }

                foreach (ScriptDiagnostic error in parsed.Errors)
                {
                    Report("! " + error);
                }

                messages.Add(ChatMessage.Assistant(reply));
                messages.Add(ChatMessage.User(RepairPrompt(parsed)));
            }

            Report("수정 시도를 모두 소진했습니다. 스크립트를 직접 고쳐 주세요.");
            return new DrawRequestResult(
                false, DrawPath.Generated, string.Empty, script, parsed, calls, log);
        }

        /// <summary>Outcome of binding routed parameters to a template.</summary>
        private sealed class TemplateBinding
        {
            public TemplateBinding(ScriptParseResult? parsed, int extraCalls)
            {
                Parsed = parsed;
                ExtraCalls = extraCalls;
            }

            /// <summary>Null when the template could not be made to work.</summary>
            public ScriptParseResult? Parsed { get; }

            /// <summary>Model calls this binding cost beyond the routing call.</summary>
            public int ExtraCalls { get; }
        }

        /// <summary>
        /// Bind the routed parameters, with one repair round trip if the model
        /// invented a name.
        /// </summary>
        private async Task<TemplateBinding> TryBindTemplateAsync(
            Template template,
            IReadOnlyDictionary<string, double> parameters,
            string request,
            Action<string> report,
            CancellationToken cancellationToken)
        {
            ScriptParseResult parsed = template.Parse(parameters);
            if (parsed.Ok)
            {
                report(template.DisplayName + " — " + Describe(parameters));
                return new TemplateBinding(parsed, 0);
            }

            // Almost always a parameter name the template never declared. One
            // round trip with the declared list fixes it; more than one is not
            // worth the latency when writing a script from scratch is the
            // fallback anyway.
            foreach (ScriptDiagnostic error in parsed.Errors)
            {
                report("! " + error);
            }

            string retry = await _client.CompleteAsync(
                new[]
                {
                    ChatMessage.System(ScriptSpec.RoutingPrompt(_templates.BuildCatalog())),
                    ChatMessage.User(request),
                    ChatMessage.Assistant("template: " + template.Id + "\nparams: " +
                                          Describe(parameters)),
                    ChatMessage.User(
                        "That was rejected:\n" +
                        string.Join("\n", parsed.Errors.Select(e => "  " + e)) +
                        "\n\nThe declared parameters of '" + template.Id + "' are: " +
                        template.Header.ParameterNameList() +
                        "\nReply again in the same format, using only those names."),
                },
                cancellationToken).ConfigureAwait(false);

            RouteDecision second = RouteDecision.Parse(retry);
            if (!second.Matched)
            {
                return new TemplateBinding(null, 1);
            }

            ScriptParseResult retried = template.Parse(second.Parameters);
            if (!retried.Ok)
            {
                foreach (ScriptDiagnostic error in retried.Errors)
                {
                    report("! " + error);
                }

                return new TemplateBinding(null, 1);
            }

            report(template.DisplayName + " — " + Describe(second.Parameters));
            return new TemplateBinding(retried, 1);
        }

        /// <summary>
        /// Rewrite a working script as a reusable template with a declared header.
        /// </summary>
        /// <remarks>
        /// Verified the same way generation is: the result has to parse, declare
        /// at least one parameter, and — the part that matters — draw the same
        /// number of entities as the script it came from. A template that quietly
        /// dropped a command would be registered and reused for months.
        /// </remarks>
        /// <returns>The template source, or null if it could not be made to work.</returns>
        public async Task<string?> AuthorTemplateAsync(
            string script,
            Action<string>? onProgress = null,
            CancellationToken cancellationToken = default)
        {
            int originalEntityCount = ScriptParser.Parse(script).Entities.Count;

            var messages = new List<ChatMessage>
            {
                ChatMessage.System(ScriptSpec.TemplateAuthoringPrompt),
                ChatMessage.User(script),
            };

            for (int attempt = 0; attempt <= MaxRepairs; attempt++)
            {
                onProgress?.Invoke(attempt == 0
                    ? "제원을 뽑아 템플릿으로 정리하는 중…"
                    : "템플릿 수정 중… (" + attempt + "/" + MaxRepairs + ")");

                string reply = await _client.CompleteAsync(messages, cancellationToken)
                    .ConfigureAwait(false);

                string candidate = StripCodeFence(reply);
                ScriptParseResult parsed = ScriptParser.Parse(candidate);

                string? complaint = Critique(parsed, originalEntityCount);
                if (complaint == null)
                {
                    onProgress?.Invoke("제원 " + parsed.Header.ParameterNameList());
                    return candidate;
                }

                onProgress?.Invoke("! " + complaint);
                messages.Add(ChatMessage.Assistant(reply));
                messages.Add(ChatMessage.User(complaint + "\nReply with the complete corrected template only."));
            }

            return null;
        }

        /// <summary>What is wrong with an authored template, or null if nothing is.</summary>
        private static string? Critique(ScriptParseResult parsed, int originalEntityCount)
        {
            if (parsed.Errors.Count > 0)
            {
                return "That template failed to parse:\n\n" +
                       string.Join("\n", parsed.Errors.Select(e => "  " + e));
            }

            if (parsed.Header.Parameters.Count == 0)
            {
                return "That template declares no #param, so nothing about it can be resized.";
            }

            if (parsed.Header.Name.Length == 0)
            {
                return "That template has no `#meta name:` line.";
            }

            if (parsed.Entities.Count != originalEntityCount)
            {
                return "At its default values the template draws " + parsed.Entities.Count +
                       " entities, but the original script drew " + originalEntityCount +
                       ". The defaults must reproduce the original drawing exactly.";
            }

            return null;
        }

        internal static string Describe(IReadOnlyDictionary<string, double> parameters) =>
            parameters.Count == 0
                ? "기본값"
                : string.Join(" ", parameters.Select(
                    p => p.Key + "=" + ScriptParser.FormatNumber(p.Value)));

        internal static string RepairPrompt(ScriptParseResult parsed)
        {
            if (parsed.Errors.Count == 0 && parsed.Entities.Count == 0)
            {
                return "That script parsed but produced no geometry. Emit a corrected script " +
                       "that actually draws something. Reply with the script only.";
            }

            string list = string.Join("\n", parsed.Errors.Select(e =>
                e.Line > 0
                    ? "  line " + e.Line.ToString(CultureInfo.InvariantCulture) + ": " + e.Message
                    : "  " + e.Message));

            return "That script failed to parse:\n\n" + list +
                   "\n\nFix these errors and reply with the complete corrected script only.";
        }

        /// <summary>
        /// Strip a ``` fence if the model wrapped its answer in one.
        /// </summary>
        /// <remarks>
        /// The opening line is matched loosely: models emit a bare fence, a
        /// language tag, and — observed in esc_dwg from cohere/north-mini-code —
        /// a fence with a trailing space, which a stricter pattern misses and
        /// leaves as a syntax error on line 1. The closing fence is optional so
        /// a truncated reply still yields its body.
        /// </remarks>
        internal static string StripCodeFence(string reply)
        {
            string text = (reply ?? string.Empty).Trim();
            Match fenced = Regex.Match(text, @"```[^\n]*\r?\n([\s\S]*?)(?:```|$)");
            return (fenced.Success ? fenced.Groups[1].Value : text).Trim();
        }
    }
}
