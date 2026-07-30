using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using LlmDwg.Cad;
using LlmDwg.Core.Llm;
using LlmDwg.Core.Templates;
using LlmDwg.Llm;

[assembly: CommandClass(typeof(LlmDwg.AskCommands))]

namespace LlmDwg
{
    /// <summary>The natural-language entry point.</summary>
    public sealed class AskCommands
    {
        /// <summary>
        /// The most recent generated script, so a follow-up can revise it.
        /// </summary>
        /// <remarks>
        /// Static because there is nowhere better yet. Phase 5's palette owns
        /// the conversation and the script being edited; this is the smallest
        /// thing that makes LLMDWGREVISE work today.
        /// </remarks>
        private static string _lastScript = string.Empty;

        [CommandMethod("LLMDWGASK")]
        public void Ask() => Run(revise: false);

        /// <summary>Apply a follow-up request to the script LLMDWGASK last produced.</summary>
        [CommandMethod("LLMDWGREVISE")]
        public void Revise() => Run(revise: true);

        /// <summary>Show which model is in use and offer the alternatives.</summary>
        [CommandMethod("LLMDWGMODEL")]
        public void Model()
        {
            Editor? ed = Commands.TryGetEditor();
            if (ed == null)
            {
                return;
            }

            string current = ModelCatalog.SelectedModelId();
            ed.WriteMessage("\n현재 모델: {0}", current);
            ed.WriteMessage("\n선택 가능:");
            foreach (ModelChoice choice in ModelCatalog.Available())
            {
                ed.WriteMessage("\n  {0}{1,-32} {2}",
                    choice.Id == current ? "* " : "  ", choice.Id, choice.Label);
            }

            ed.WriteMessage("\n  목록 편집: {0}", ModelCatalog.OverrideFilePath);

            var opts = new PromptStringOptions("\n바꿀 모델 id (엔터로 유지)")
            {
                AllowSpaces = false,
            };

            PromptResult picked = ed.GetString(opts);
            string chosen = picked.Status == PromptStatus.OK ? picked.StringResult.Trim() : string.Empty;
            if (chosen.Length == 0)
            {
                ed.WriteMessage("\n");
                return;
            }

            if (!ModelCatalog.Available().Any(m =>
                    string.Equals(m.Id, chosen, StringComparison.OrdinalIgnoreCase)))
            {
                ed.WriteMessage("\n'{0}' 은(는) 목록에 없습니다. {1} 에 추가한 뒤 다시 시도하세요.\n",
                    chosen, ModelCatalog.OverrideFilePath);
                return;
            }

            try
            {
                ModelCatalog.Select(chosen);
                ed.WriteMessage("\n모델을 {0} 로 바꿨습니다.\n", chosen);
            }
            catch (System.Exception e) when (e is System.IO.IOException ||
                                             e is UnauthorizedAccessException)
            {
                ed.WriteMessage("\n모델 설정을 저장하지 못했습니다: {0}\n", e.Message);
            }
        }

        private static void Run(bool revise)
        {
            Document? doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
            {
                return;
            }

            Editor ed = doc.Editor;

            if (revise && _lastScript.Length == 0)
            {
                ed.WriteMessage("\n수정할 스크립트가 없습니다. 먼저 LLMDWGASK 로 만드세요.\n");
                return;
            }

            string? apiKey = ProtectedKeyStore.Resolve(out ApiKeySource source);
            if (apiKey == null)
            {
                ed.WriteMessage("\n{0}\n", ApiKey.SetupInstructions);
                ed.WriteMessage("팔레트(LLMDWG)의 [API 키] 버튼을 쓰면 암호화해 저장합니다.\n");
                return;
            }

            var promptOpts = new PromptStringOptions(
                revise ? "\n무엇을 바꿀까요" : "\n무엇을 그릴까요")
            {
                AllowSpaces = true,
            };

            PromptResult typed = ed.GetString(promptOpts);
            if (typed.Status != PromptStatus.OK || typed.StringResult.Trim().Length == 0)
            {
                return;
            }

            string request = typed.StringResult.Trim();
            string modelId = ModelCatalog.SelectedModelId();

            ed.WriteMessage("\n모델 {0} (키: {1})", modelId, source);

            // The UI thread blocks until the model answers. A request takes
            // seconds, occasionally tens of seconds, and AutoCAD will look
            // frozen for that long — the palette in Phase 5 is what fixes this,
            // not a background thread here, because applying the result has to
            // come back to this thread anyway.
            ed.WriteMessage("\n요청 중… (응답까지 AutoCAD가 멈춘 것처럼 보일 수 있습니다)\n");

            // Progress is buffered rather than written as it arrives. The same
            // ConfigureAwait(false) that keeps GetResult() from deadlocking also
            // means every report after the first one runs on a thread pool
            // thread, and the AutoCAD API may only be called from the thread
            // that owns the document. Nothing is lost by waiting: this thread is
            // blocked for the duration, so the messages could never have
            // appeared live anyway.
            var progress = new List<string>();

            DrawRequestResult result;
            try
            {
                using (var client = new OpenRouterClient(apiKey, modelId))
                {
                    var agent = new Agent(client, TemplateStore.Load(TemplatePaths.All));

                    result = agent
                        .DrawAsync(
                            request,
                            revise ? _lastScript : null,
                            m => { lock (progress) { progress.Add(m); } })
                        .GetAwaiter()
                        .GetResult();
                }
            }
            catch (ChatException e)
            {
                Flush(ed, progress);
                ed.WriteMessage("\n요청 실패: {0}\n", e.Message);
                return;
            }

            Flush(ed, progress);

            if (!result.Ok || result.Parsed == null)
            {
                ed.WriteMessage("\n작도할 수 있는 스크립트를 얻지 못했습니다 (모델 호출 {0}회).",
                    result.ModelCalls);

                if (result.Script.Length > 0)
                {
                    // Hand back the last attempt rather than losing the work —
                    // it is usually a line or two away from correct.
                    _lastScript = result.Script;
                    ed.WriteMessage("\n마지막 시도를 LLMDWGREVISE 로 이어서 고칠 수 있습니다.");
                }

                ed.WriteMessage("\n");
                return;
            }

            _lastScript = result.Script;

            ed.WriteMessage("\n{0} (모델 호출 {1}회)",
                result.Path == DrawPath.Template
                    ? "템플릿: " + result.TemplateId
                    : "새 스크립트",
                result.ModelCalls);

            Commands.DrawParsed(doc, ed, result.Parsed);
        }

        /// <summary>Write the buffered progress trace, now on the document's thread.</summary>
        private static void Flush(Editor ed, List<string> messages)
        {
            lock (messages)
            {
                foreach (string message in messages)
                {
                    ed.WriteMessage("  {0}\n", message);
                }

                messages.Clear();
            }
        }
    }
}
