using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using Autodesk.AutoCAD.ApplicationServices;
// Extents3d lives here, not in Autodesk.AutoCAD.Geometry as the name suggests.
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using LlmDwg.Cad;
using LlmDwg.Core.Script;
using LlmDwg.Core.Templates;
using LlmDwg.Ui;

[assembly: ExtensionApplication(typeof(LlmDwg.Extension))]
[assembly: CommandClass(typeof(LlmDwg.Commands))]

namespace LlmDwg
{
    /// <summary>Runs once when AutoCAD loads the assembly.</summary>
    public sealed class Extension : IExtensionApplication
    {
        public void Initialize()
        {
            Editor? ed = Commands.TryGetEditor();
            ed?.WriteMessage(
                "\nllmdwg {0} loaded. LLMDWG 로 명령 목록을 봅니다.\n",
                Commands.Version);
        }

        public void Terminate()
        {
        }
    }

    public sealed class Commands
    {
        internal static string Version =>
            Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";

        /// <summary>
        /// The active document's editor, or null when there is none. Initialize()
        /// can run before a document exists, so this must not assume one.
        /// </summary>
        internal static Editor? TryGetEditor() =>
            Application.DocumentManager.MdiActiveDocument?.Editor;

        /// <summary>
        /// Open the palette. The shortest command does the main thing.
        /// </summary>
        [CommandMethod("LLMDWG")]
        public void Palette()
        {
            PaletteHost.Show();

            Editor? ed = TryGetEditor();
            ed?.WriteMessage("\nllmdwg 팔레트를 열었습니다. 명령 목록은 LLMDWGINFO.\n");
        }

        [CommandMethod("LLMDWGCLOSE")]
        public void ClosePalette() => PaletteHost.Hide();

        [CommandMethod("LLMDWGINFO")]
        public void Info()
        {
            Editor? ed = TryGetEditor();
            if (ed == null)
            {
                return;
            }

            ed.WriteMessage("\nllmdwg {0}  (script engine {1})",
                Version, typeof(ScriptParser).Assembly.GetName().Version);
            ed.WriteMessage("\n  LLMDWG          : 팔레트 열기 (권장 — 대화·편집·작도·불러오기·등록)");
            ed.WriteMessage("\n  LLMDWGASK       : 명령행에서 말로 요청해서 작도");
            ed.WriteMessage("\n  LLMDWGREVISE    : 방금 만든 스크립트를 수정");
            ed.WriteMessage("\n  LLMDWGMODEL     : 사용할 모델 확인·변경");
            ed.WriteMessage("\n  LLMDWGTEMPLATES : 등록된 템플릿 목록");
            ed.WriteMessage("\n  LLMDWGDRAWT     : 템플릿을 제원만 바꿔 작도");
            ed.WriteMessage("\n  LLMDWGPARSE     : 스크립트를 파싱해 결과만 보고 (작도 안 함)");
            ed.WriteMessage("\n  LLMDWGDRAW      : 스크립트 파일을 작도\n");
        }

        /// <summary>Parse a script file and report the geometry it resolves to.</summary>
        [CommandMethod("LLMDWGPARSE")]
        public void ParseFile()
        {
            Editor? ed = TryGetEditor();
            if (ed == null || !TryReadScript(ed, out string path, out string script))
            {
                return;
            }

            ScriptParseResult result = ScriptParser.Parse(script);

            ed.WriteMessage("\n{0}", Path.GetFileName(path));
            ed.WriteMessage("\n  엔티티 {0}개, 오류 {1}개", result.Entities.Count, result.Errors.Count);
            ReportBreakdown(ed, result);
            ReportErrors(ed, result);
            ed.WriteMessage("\n");
        }

        /// <summary>Parse a script file and draw it into the current model space.</summary>
        /// <remarks>
        /// Refuses to draw anything at all when the script has a single parse
        /// error. A partly drawn script is the worst outcome available: the user
        /// cannot see which commands were skipped, and cleaning up means hunting
        /// for entities rather than pressing undo once.
        /// </remarks>
        [CommandMethod("LLMDWGDRAW")]
        public void DrawFile()
        {
            Document? doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
            {
                return;
            }

            Editor ed = doc.Editor;
            if (!TryReadScript(ed, out string path, out string script))
            {
                return;
            }

            ScriptParseResult result = ScriptParser.Parse(script);
            ed.WriteMessage("\n{0}", Path.GetFileName(path));
            DrawParsed(doc, ed, result);
        }

        /// <summary>
        /// Draw an already-parsed script, or explain why nothing was drawn.
        /// Shared by the file, template and natural-language commands.
        /// </summary>
        internal static void DrawParsed(Document doc, Editor ed, ScriptParseResult result)
        {
            if (result.Errors.Count > 0)
            {
                ed.WriteMessage("\n  오류 {0}개 — 작도하지 않았습니다.", result.Errors.Count);
                ReportErrors(ed, result);
                ed.WriteMessage("\n");
                return;
            }

            if (result.Entities.Count == 0)
            {
                ed.WriteMessage("\n  그릴 것이 없습니다.\n");
                return;
            }

            try
            {
                using (doc.LockDocument())
                {
                    int before = CadGenerator.CountModelSpaceEntities(doc.Database);

                    DrawResult? drawnOrNull = PlaceAndCommit(doc, ed, result.Entities);
                    if (drawnOrNull == null)
                    {
                        ed.WriteMessage("\n  취소했습니다.\n");
                        return;
                    }

                    DrawResult drawn = drawnOrNull;
                    int after = CadGenerator.CountModelSpaceEntities(doc.Database);

                    ed.WriteMessage("\n  작도 완료: {0}개 (모델공간 {1} -> {2})",
                        drawn.EntityCount, before, after);
                    ReportBreakdown(ed, result);

                    if (drawn.Extents.HasValue)
                    {
                        Extents3d e = drawn.Extents.Value;
                        ed.WriteMessage("\n    범위 ({0}, {1}) - ({2}, {3})",
                            Round(e.MinPoint.X), Round(e.MinPoint.Y),
                            Round(e.MaxPoint.X), Round(e.MaxPoint.Y));
                    }

                    foreach (string warning in drawn.Warnings)
                    {
                        ed.WriteMessage("\n  ! {0}", warning);
                    }
                }
            }
            catch (Autodesk.AutoCAD.Runtime.Exception e)
            {
                // Draw() builds every entity before opening its transaction, so
                // reaching here means nothing was written to the database.
                ed.WriteMessage("\n  작도 실패 (변경 없음): {0}", e.Message);
            }
            catch (InvalidOperationException e)
            {
                ed.WriteMessage("\n  작도 실패 (변경 없음): {0}", e.Message);
            }

            ed.WriteMessage("\n");
        }

        /// <summary>List the registered templates and the sizes each one takes.</summary>
        [CommandMethod("LLMDWGTEMPLATES")]
        public void ListTemplates()
        {
            Editor? ed = TryGetEditor();
            if (ed == null)
            {
                return;
            }

            TemplateStore store = TemplateStore.Load(TemplatePaths.All);

            ed.WriteMessage("\n등록된 템플릿 {0}개", store.Templates.Count);
            foreach (Template template in store.Templates)
            {
                ed.WriteMessage("\n  {0}  ({1})", template.Id, template.DisplayName);
                foreach (TemplateParameter p in template.Header.Parameters)
                {
                    ed.WriteMessage("\n      {0,-4} = {1,-8} {2}",
                        p.Name, ScriptParser.FormatNumber(p.DefaultValue), p.Description);
                }

                foreach (ScriptDiagnostic error in template.Header.Errors)
                {
                    ed.WriteMessage("\n      ! line {0}: {1}", error.Line, error.Message);
                }
            }

            foreach (string error in store.LoadErrors)
            {
                ed.WriteMessage("\n  ! {0}", error);
            }

            ed.WriteMessage("\n  검색 경로:");
            foreach (string directory in store.Directories)
            {
                ed.WriteMessage("\n    {0}", directory);
            }

            ed.WriteMessage("\n");
        }

        /// <summary>Draw a registered template at the supplied sizes.</summary>
        /// <remarks>
        /// The registered-object path in miniature: pick an id, supply numbers,
        /// and the drawing commands run untouched. Nothing here can edit
        /// geometry — the worst a wrong number produces is a valid drawing at
        /// the wrong size, and a name that the template never declared is
        /// refused outright.
        /// </remarks>
        [CommandMethod("LLMDWGDRAWT")]
        public void DrawTemplate()
        {
            Document? doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
            {
                return;
            }

            Editor ed = doc.Editor;
            TemplateStore store = TemplateStore.Load(TemplatePaths.All);

            if (store.Templates.Count == 0)
            {
                ed.WriteMessage("\n등록된 템플릿이 없습니다. LLMDWGTEMPLATES 로 검색 경로를 확인하세요.\n");
                return;
            }

            var idOpts = new PromptStringOptions("\n템플릿 id") { AllowSpaces = false };
            PromptResult idResult = ed.GetString(idOpts);
            if (idResult.Status != PromptStatus.OK)
            {
                return;
            }

            Template? template = store.Find(idResult.StringResult.Trim());
            if (template == null)
            {
                ed.WriteMessage("\n'{0}' 템플릿이 없습니다. 사용 가능: {1}\n",
                    idResult.StringResult.Trim(),
                    string.Join(", ", store.Templates.Select(t => t.Id)));
                return;
            }

            var valueOpts = new PromptStringOptions(
                "\n제원 (예: B=2500 H=2200, 비우면 기본값)")
            {
                AllowSpaces = true,
            };

            PromptResult valueResult = ed.GetString(valueOpts);
            if (valueResult.Status != PromptStatus.OK)
            {
                return;
            }

            IReadOnlyDictionary<string, double> overrides =
                ParameterValues.Parse(valueResult.StringResult, out IReadOnlyList<string> valueErrors);

            ed.WriteMessage("\n{0} ({1})", template.Id, template.DisplayName);

            if (valueErrors.Count > 0)
            {
                foreach (string error in valueErrors)
                {
                    ed.WriteMessage("\n  ! {0}", error);
                }

                ed.WriteMessage("\n  작도하지 않았습니다.\n");
                return;
            }

            ScriptParseResult result = template.Parse(overrides);
            DrawParsed(doc, ed, result);
        }

        /// <summary>
        /// Build, let the user place, then commit — or nothing at all if they
        /// cancel.
        /// </summary>
        /// <returns>Null when the placement was cancelled.</returns>
        internal static DrawResult? PlaceAndCommit(
            Document doc, Editor ed, IReadOnlyList<EntityDef> entities)
        {
            IReadOnlyList<Entity> built = CadGenerator.BuildAll(
                doc.Database, entities, out IReadOnlyList<string> warnings);

            if (!PlacementJig.Place(ed, built))
            {
                // Nothing has entered the database yet, so cancelling really does
                // leave the drawing untouched — but the entities are ours to free.
                foreach (Entity entity in built)
                {
                    entity.Dispose();
                }

                return null;
            }

            return CadGenerator.Commit(doc.Database, built, warnings);
        }

        /// <summary>Whether drawing asks for an insertion point.</summary>
        /// <remarks>
        /// A keyword rather than a blind toggle: the setting persists across
        /// sessions, so "flip whatever it is now" would be unpredictable both
        /// for a user and for a script.
        /// </remarks>
        [CommandMethod("LLMDWGPLACE")]
        public void SetPlacement()
        {
            Editor? ed = TryGetEditor();
            if (ed == null)
            {
                return;
            }

            var options = new PromptKeywordOptions("\n삽입점 지정")
            {
                AllowNone = true,
            };

            options.Keywords.Add("On");
            options.Keywords.Add("Off");
            options.Keywords.Default = DrawSettings.PickInsertionPoint ? "On" : "Off";

            PromptResult result = ed.GetKeywords(options);
            if (result.Status != PromptStatus.OK && result.Status != PromptStatus.None)
            {
                return;
            }

            if (result.Status == PromptStatus.OK)
            {
                DrawSettings.PickInsertionPoint =
                    string.Equals(result.StringResult, "On", StringComparison.OrdinalIgnoreCase);
            }

            ed.WriteMessage("\n삽입점 지정: {0}\n",
                DrawSettings.PickInsertionPoint ? "On (엔터를 누르면 원점)" : "Off (항상 원점)");
        }

        // ─── Shared helpers ─────────────────────────────────────────────────

        /// <summary>
        /// Ask for a script path and read it.
        /// </summary>
        /// <remarks>
        /// A typed path rather than a file dialog, so these commands also run
        /// under accoreconsole from a .scr — that is what makes the headless
        /// checks in tools/ possible. `~` opens the browse dialog, which is the
        /// AutoCAD convention at a file prompt.
        /// </remarks>
        private static bool TryReadScript(Editor ed, out string path, out string script)
        {
            path = string.Empty;
            script = string.Empty;

            var pathOpts = new PromptStringOptions("\n스크립트 파일 경로 ( ~ = 찾아보기 )")
            {
                AllowSpaces = true,
            };

            PromptResult typed = ed.GetString(pathOpts);
            if (typed.Status != PromptStatus.OK)
            {
                return false;
            }

            path = typed.StringResult.Trim().Trim('"');
            if (path == "~")
            {
                var browse = new PromptOpenFileOptions("\n스크립트 파일 선택")
                {
                    Filter = "llmdwg script (*.txt;*.dsl)|*.txt;*.dsl|All files (*.*)|*.*",
                };

                PromptFileNameResult picked = ed.GetFileNameForOpen(browse);
                if (picked.Status != PromptStatus.OK)
                {
                    return false;
                }

                path = picked.StringResult;
            }

            try
            {
                script = File.ReadAllText(path);
                return true;
            }
            // Fully qualified: Autodesk.AutoCAD.Runtime also defines `Exception`,
            // so a bare `catch (Exception)` is CS0104 in any file that imports
            // the AutoCAD namespaces.
            catch (System.Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                ed.WriteMessage("\n파일을 읽을 수 없습니다: {0}\n", e.Message);
                return false;
            }
        }

        private static void ReportBreakdown(Editor ed, ScriptParseResult result)
        {
            foreach (var group in result.Entities
                         .GroupBy(e => e.Kind)
                         .OrderBy(g => g.Key.ToString(), StringComparer.Ordinal))
            {
                ed.WriteMessage("\n    {0,-10} {1}", group.Key, group.Count());
            }
        }

        private static void ReportErrors(Editor ed, ScriptParseResult result)
        {
            foreach (ScriptDiagnostic error in result.Errors)
            {
                ed.WriteMessage("\n  ! line {0}: {1}", error.Line, error.Message);
            }
        }

        private static string Round(double value) =>
            Math.Round(value, 2).ToString("0.##", CultureInfo.InvariantCulture);
    }
}
