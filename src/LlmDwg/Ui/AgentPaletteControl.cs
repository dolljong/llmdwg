using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using LlmDwg.Cad;
using LlmDwg.Core.Llm;
using LlmDwg.Core.Script;
using LlmDwg.Core.Templates;
using LlmDwg.Llm;
using Application = Autodesk.AutoCAD.ApplicationServices.Application;

namespace LlmDwg.Ui
{
    /// <summary>
    /// The palette: ask, review, draw, register.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Built in code rather than XAML — see the WPF references in the csproj for
    /// why. The layout is a single grid of five stacked regions: header, log,
    /// script editor, errors, input.
    /// </para>
    /// <para>
    /// The script editor is deliberately editable and deliberately central. The
    /// model gets things nearly right often enough that fixing one number by
    /// hand beats another round trip, and a user who can read the script can
    /// see exactly what is about to be drawn before committing to it.
    /// </para>
    /// </remarks>
    internal sealed class AgentPaletteControl : UserControl
    {
        private readonly TextBox _log = new TextBox();
        private readonly TextBox _script = new TextBox();
        private readonly TextBlock _errors = new TextBlock();
        private readonly TextBox _request = new TextBox();
        private readonly TextBlock _status = new TextBlock();

        private readonly Button _send = new Button { Content = "보내기" };
        private readonly Button _cancel = new Button { Content = "취소", IsEnabled = false };
        private readonly Button _draw = new Button { Content = "작도" };
        private readonly Button _save = new Button { Content = "라이브러리에 저장" };
        private readonly CheckBox _pickPoint = new CheckBox();
        private readonly Button _keyButton = new Button();

        private CancellationTokenSource? _inFlight;

        public AgentPaletteControl()
        {
            Content = BuildLayout();

            _send.Click += async (_, __) => await AskAsync().ConfigureAwait(true);
            _cancel.Click += (_, __) => _inFlight?.Cancel();
            _draw.Click += async (_, __) => await DrawCurrentScriptAsync().ConfigureAwait(true);
            _save.Click += async (_, __) => await SaveAsTemplateAsync().ConfigureAwait(true);

            _request.KeyDown += async (_, e) =>
            {
                // Enter sends; Shift+Enter is a newline, as in every chat box.
                if (e.Key == Key.Enter && Keyboard.Modifiers != ModifierKeys.Shift)
                {
                    e.Handled = true;
                    await AskAsync().ConfigureAwait(true);
                }
            };

            RefreshStatus();
        }

        // ─── Layout ─────────────────────────────────────────────────────────

        private UIElement BuildLayout()
        {
            var grid = new Grid { Margin = new Thickness(8) };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // status
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star) });  // log
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // label
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star) });  // script
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // errors
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // input
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // buttons

            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };

            _keyButton.Content = "API 키";
            _keyButton.Padding = new Thickness(8, 1, 8, 1);
            _keyButton.Margin = new Thickness(6, 0, 0, 0);
            _keyButton.Click += (_, __) => PromptForKey();
            DockPanel.SetDock(_keyButton, Dock.Right);
            header.Children.Add(_keyButton);

            _status.TextWrapping = TextWrapping.Wrap;
            _status.Foreground = Brushes.Gray;
            _status.VerticalAlignment = VerticalAlignment.Center;
            header.Children.Add(_status);

            Add(grid, header, 0);

            _log.IsReadOnly = true;
            _log.TextWrapping = TextWrapping.Wrap;
            _log.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _log.Background = Brushes.Transparent;
            _log.BorderThickness = new Thickness(0);
            _log.Margin = new Thickness(0, 0, 0, 6);
            Add(grid, _log, 1);

            Add(grid, new TextBlock
            {
                Text = "스크립트 (직접 고친 뒤 작도할 수 있습니다)",
                Margin = new Thickness(0, 0, 0, 2),
                Foreground = Brushes.Gray,
            }, 2);

            _script.AcceptsReturn = true;
            _script.AcceptsTab = false;
            _script.FontFamily = new FontFamily("Consolas, D2Coding, Courier New");
            _script.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _script.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            _script.TextWrapping = TextWrapping.NoWrap;
            _script.MinHeight = 120;
            _script.TextChanged += (_, __) => _errors.Text = string.Empty;
            Add(grid, _script, 3);

            _errors.TextWrapping = TextWrapping.Wrap;
            _errors.Foreground = Brushes.Firebrick;
            _errors.Margin = new Thickness(0, 4, 0, 4);
            Add(grid, _errors, 4);

            _request.AcceptsReturn = true;
            _request.TextWrapping = TextWrapping.Wrap;
            _request.MinHeight = 46;
            _request.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            Add(grid, _request, 5);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 6, 0, 0),
            };

            foreach (Button button in new[] { _send, _cancel, _draw, _save })
            {
                button.Padding = new Thickness(12, 4, 12, 4);
                button.Margin = new Thickness(0, 0, 6, 0);
                buttons.Children.Add(button);
            }

            _pickPoint.Content = "삽입점 지정";
            _pickPoint.ToolTip = "끄면 스크립트가 그린 자리(원점)에 그대로 작도합니다";
            _pickPoint.VerticalAlignment = VerticalAlignment.Center;
            _pickPoint.IsChecked = DrawSettings.PickInsertionPoint;
            _pickPoint.Checked += (_, __) => DrawSettings.PickInsertionPoint = true;
            _pickPoint.Unchecked += (_, __) => DrawSettings.PickInsertionPoint = false;
            buttons.Children.Add(_pickPoint);

            _send.IsDefault = true;
            Add(grid, buttons, 6);

            return grid;
        }

        private static void Add(Grid grid, UIElement element, int row)
        {
            Grid.SetRow(element, row);
            grid.Children.Add(element);
        }

        // ─── State ──────────────────────────────────────────────────────────

        private void RefreshStatus()
        {
            string? key = ProtectedKeyStore.Resolve(out ApiKeySource source);
            _status.Text = key == null
                ? "API 키가 없습니다 — [API 키] 를 누르세요"
                : "모델 " + ModelCatalog.SelectedModelId() + "  ·  키: " + Describe(source);
        }

        private static string Describe(ApiKeySource source)
        {
            switch (source)
            {
                case ApiKeySource.Environment: return "환경변수";
                case ApiKeySource.ProtectedStore: return "암호화 저장";
                case ApiKeySource.SecretsFile: return "평문 파일";
                default: return "없음";
            }
        }

        private void PromptForKey()
        {
            var dialog = new ApiKeyPrompt { Owner = Window.GetWindow(this) };
            if (dialog.ShowDialog() == true)
            {
                RefreshStatus();
                Say("API 키를 저장했습니다.");
            }
        }

        private void Say(string message)
        {
            _log.AppendText(message + Environment.NewLine);
            _log.ScrollToEnd();
        }

        private void SetBusy(bool busy)
        {
            _send.IsEnabled = !busy;
            _draw.IsEnabled = !busy;
            _save.IsEnabled = !busy;
            _cancel.IsEnabled = busy;
            Mouse.OverrideCursor = busy ? Cursors.Wait : null;
        }

        private void ShowErrors(IReadOnlyList<ScriptDiagnostic> errors) =>
            _errors.Text = errors.Count == 0
                ? string.Empty
                : string.Join(Environment.NewLine, errors.Select(e => "! " + e));

        /// <summary>
        /// Run a model call with the busy state and cancellation wired up.
        /// </summary>
        /// <remarks>
        /// This is what Phase 4's command could not do. There, the call was
        /// awaited synchronously on AutoCAD's UI thread, so the whole
        /// application froze for the duration and there was no way to cancel.
        /// A palette is modeless, so the await simply returns to the message
        /// loop and AutoCAD stays usable.
        /// </remarks>
        private async Task WithClientAsync(Func<Agent, CancellationToken, Task> work)
        {
            string? apiKey = ProtectedKeyStore.Resolve(out _);
            if (apiKey == null)
            {
                Say("API 키가 없습니다. [API 키] 를 눌러 설정하세요.");
                return;
            }

            _inFlight = new CancellationTokenSource();
            SetBusy(true);
            try
            {
                using (var client = new OpenRouterClient(apiKey, ModelCatalog.SelectedModelId()))
                {
                    var agent = new Agent(client, TemplateStore.Load(TemplatePaths.All));
                    await work(agent, _inFlight.Token).ConfigureAwait(true);
                }
            }
            catch (OperationCanceledException)
            {
                Say("취소했습니다.");
            }
            catch (ChatException e)
            {
                Say("요청 실패: " + e.Message);
            }
            finally
            {
                SetBusy(false);
                _inFlight.Dispose();
                _inFlight = null;
                RefreshStatus();
            }
        }

        // ─── Actions ────────────────────────────────────────────────────────

        private async Task AskAsync()
        {
            string request = _request.Text.Trim();
            if (request.Length == 0)
            {
                return;
            }

            _request.Clear();
            Say("> " + request);

            await WithClientAsync(async (agent, token) =>
            {
                // A request typed while a script is on screen is a revision of
                // that script, not a fresh drawing — which is also what stops
                // the router from being consulted for a follow-up.
                string? current = _script.Text.Trim().Length > 0 ? _script.Text : null;

                DrawRequestResult result = await agent
                    .DrawAsync(request, current, Say, token)
                    .ConfigureAwait(true);

                if (result.Script.Length > 0)
                {
                    _script.Text = result.Script;
                }

                if (!result.Ok || result.Parsed == null)
                {
                    ShowErrors(result.Parsed?.Errors ?? Array.Empty<ScriptDiagnostic>());
                    Say("작도할 수 있는 스크립트를 얻지 못했습니다. 직접 고친 뒤 [작도] 하세요.");
                    return;
                }

                ShowErrors(Array.Empty<ScriptDiagnostic>());
                await DrawAsync(result.Parsed).ConfigureAwait(true);
            }).ConfigureAwait(true);
        }

        /// <summary>Draw whatever is in the editor, including hand edits.</summary>
        private async Task DrawCurrentScriptAsync()
        {
            string source = _script.Text;
            if (source.Trim().Length == 0)
            {
                return;
            }

            ScriptParseResult parsed = ScriptParser.Parse(source);
            ShowErrors(parsed.Errors);

            if (parsed.Errors.Count > 0)
            {
                Say("오류 " + parsed.Errors.Count + "개 — 작도하지 않았습니다.");
                return;
            }

            if (parsed.Entities.Count == 0)
            {
                Say("그릴 것이 없습니다.");
                return;
            }

            await DrawAsync(parsed).ConfigureAwait(true);
        }

        /// <summary>
        /// Commit geometry to the drawing.
        /// </summary>
        /// <remarks>
        /// A palette runs outside any command, so it may not touch the database
        /// directly. ExecuteInCommandContextAsync hands the work to AutoCAD to
        /// run as though it were a command — which is also what makes the result
        /// a single undo step.
        /// </remarks>
        private async Task DrawAsync(ScriptParseResult parsed)
        {
            try
            {
                await Application.DocumentManager.ExecuteInCommandContextAsync(
                    _ =>
                    {
                        Document? doc = Application.DocumentManager.MdiActiveDocument;
                        if (doc == null)
                        {
                            return Task.CompletedTask;
                        }

                        using (doc.LockDocument())
                        {
                            DrawResult? drawn = Commands.PlaceAndCommit(
                                doc, doc.Editor, parsed.Entities);

                            if (drawn == null)
                            {
                                Say("배치를 취소했습니다.");
                                return Task.CompletedTask;
                            }

                            Say("작도 완료: " + drawn.EntityCount + "개");

                            foreach (string warning in drawn.Warnings)
                            {
                                Say("! " + warning);
                            }
                        }

                        return Task.CompletedTask;
                    },
                    null);
                // No ConfigureAwait here: this returns AutoCAD's own
                // ExecutionResult awaitable, not a Task, and it resumes on the
                // UI thread — which is what the Say() calls above need anyway.
            }
            catch (Autodesk.AutoCAD.Runtime.Exception e)
            {
                // Draw() builds every entity before opening its transaction, so
                // the drawing is untouched.
                Say("작도 실패 (변경 없음): " + e.Message);
            }
        }

        private async Task SaveAsTemplateAsync()
        {
            string source = _script.Text;
            if (source.Trim().Length == 0)
            {
                return;
            }

            ScriptParseResult parsed = ScriptParser.Parse(source);
            ShowErrors(parsed.Errors);
            if (parsed.Errors.Count > 0)
            {
                Say("오류가 있는 스크립트는 등록할 수 없습니다.");
                return;
            }

            // Without a header there is nothing to resize, so the script is
            // parameterised first and shown for review — a template with the
            // wrong things parameterised is worse than none, because it gets
            // reused.
            if (parsed.Header.Parameters.Count == 0)
            {
                await WithClientAsync(async (agent, token) =>
                {
                    string? authored = await agent
                        .AuthorTemplateAsync(source, Say, token)
                        .ConfigureAwait(true);

                    if (authored == null)
                    {
                        Say("제원을 뽑아내지 못했습니다. #param 헤더를 직접 쓴 뒤 다시 저장하세요.");
                        return;
                    }

                    _script.Text = authored;
                    Say("제원을 확인하고 다시 [라이브러리에 저장]을 누르세요.");
                }).ConfigureAwait(true);

                return;
            }

            var dialog = new TemplateIdPrompt(parsed.Header.Name)
            {
                Owner = Window.GetWindow(this),
            };

            if (dialog.ShowDialog() != true)
            {
                return;
            }

            try
            {
                string path = TemplateStore.Save(TemplatePaths.User, dialog.TemplateId, source);
                Say("등록했습니다: " + path);
                Say("이제 '" + parsed.Header.Name + "' 을(를) 말로 요청하면 제원만 바꿔 그립니다.");
            }
            catch (ArgumentException e)
            {
                Say(e.Message);
            }
            catch (System.Exception e) when (e is System.IO.IOException ||
                                             e is UnauthorizedAccessException)
            {
                Say("저장하지 못했습니다: " + e.Message);
            }
        }
    }
}
