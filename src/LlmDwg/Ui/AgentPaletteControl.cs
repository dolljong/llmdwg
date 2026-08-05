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
    /// The palette: ask, review, draw, load, register.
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
        private readonly Button _load = new Button { Content = "라이브러리에서 불러오기" };
        private readonly Button _save = new Button { Content = "라이브러리에 저장" };
        private readonly CheckBox _pickPoint = new CheckBox();
        private readonly Button _keyButton = new Button();
        private readonly Button _helpButton = new Button();

        private CancellationTokenSource? _inFlight;

        public AgentPaletteControl()
        {
            Content = BuildLayout();

            _send.Click += async (_, __) => await GuardAsync(AskAsync).ConfigureAwait(true);
            _cancel.Click += (_, __) => _inFlight?.Cancel();
            _draw.Click += async (_, __) =>
                await GuardAsync(DrawCurrentScriptAsync).ConfigureAwait(true);
            _load.Click += (_, __) => Guard(LoadFromLibrary);
            _save.Click += async (_, __) =>
                await GuardAsync(SaveAsTemplateAsync).ConfigureAwait(true);

            _request.KeyDown += async (_, e) =>
            {
                // Enter sends; Shift+Enter is a newline, as in every chat box.
                if (e.Key == Key.Enter && Keyboard.Modifiers != ModifierKeys.Shift)
                {
                    e.Handled = true;
                    await GuardAsync(AskAsync).ConfigureAwait(true);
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

            // In the header beside [API 키], not in the button row: both are
            // things you do *about* the palette rather than to the drawing, and
            // the button row already wraps at the palette's minimum width.
            _helpButton.Content = "도움말";
            _helpButton.Padding = new Thickness(8, 1, 8, 1);
            _helpButton.Margin = new Thickness(6, 0, 0, 0);
            _helpButton.ToolTip = "쓰는 방법과 스크립트 명령 요약";
            _helpButton.Click += (_, __) => Guard(ShowHelp);
            DockPanel.SetDock(_helpButton, Dock.Right);
            header.Children.Add(_helpButton);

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

            // A WrapPanel, not a StackPanel: five buttons and a checkbox do not
            // fit the palette's 340px minimum width, and a docked palette is
            // routinely narrower than that. Wrapping is what keeps the last
            // button reachable instead of clipped.
            var buttons = new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 6, 0, 0),
            };

            foreach (Button button in new[] { _send, _cancel, _draw, _load, _save })
            {
                button.Padding = new Thickness(12, 4, 12, 4);
                button.Margin = new Thickness(0, 0, 6, 4);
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

        /// <remarks>
        /// <c>ShowModalWindow</c> rather than <c>ShowDialog</c>: the palette is a
        /// WPF island inside a native AutoCAD frame, so it has no WPF
        /// <see cref="Window"/> ancestor and <c>Window.GetWindow(this)</c> is
        /// always null. A dialog with no owner opens behind the AutoCAD frame and
        /// is missing from the taskbar, while still holding a modal loop — which
        /// looks exactly like AutoCAD having hung. AutoCAD's own call sets the
        /// owner to its main window and disables the frame.
        /// </remarks>
        private void PromptForKey()
        {
            var dialog = new ApiKeyPrompt();
            if (Application.ShowModalWindow(dialog) == true)
            {
                RefreshStatus();
                Say("API 키를 저장했습니다.");
            }
        }

        /// <summary>Show the usage notes.</summary>
        /// <remarks>
        /// Not disabled by <see cref="SetBusy"/>, unlike every other button: it
        /// reads nothing and changes nothing, and "what does this do?" is a
        /// question people have precisely while they are waiting for an answer.
        /// ShowModalWindow rather than ShowDialog — see <see cref="PromptForKey"/>.
        /// </remarks>
        private void ShowHelp() => Application.ShowModalWindow(new HelpWindow());

        /// <summary>Append a line to the log, from any thread.</summary>
        /// <remarks>
        /// The thread check is load-bearing. <see cref="Agent"/> awaits its HTTP
        /// calls with <c>ConfigureAwait(false)</c> — correct for a library with no
        /// UI — so every progress report after the first one arrives on a thread
        /// pool thread. Touching a WPF control from there throws, and the throw
        /// escapes an async void handler as a fatal AutoCAD error rather than a
        /// message in this box.
        /// </remarks>
        private void Say(string message)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.Invoke(() => Say(message));
                return;
            }

            _log.AppendText(message + Environment.NewLine);
            _log.ScrollToEnd();
        }

        /// <summary>
        /// Run a click handler so that nothing it throws can reach the CLR
        /// unhandled.
        /// </summary>
        /// <remarks>
        /// An exception out of an <c>async void</c> event handler has nothing
        /// above it to catch it: AutoCAD dies with "Unhandled e0434352h
        /// Exception" — the CLR's own exception code — and the user never learns
        /// what failed. Every button therefore comes through here.
        /// </remarks>
        private async Task GuardAsync(Func<Task> action)
        {
            try
            {
                await action().ConfigureAwait(true);
            }
            catch (System.Exception e)
            {
                Report(e);
            }
        }

        /// <summary>The synchronous form of <see cref="GuardAsync"/>.</summary>
        private void Guard(Action action)
        {
            try
            {
                action();
            }
            catch (System.Exception e)
            {
                Report(e);
            }
        }

        private void Report(System.Exception e) =>
            Say("예상하지 못한 오류: " + e.GetType().Name + ": " + e.Message);

        private void SetBusy(bool busy)
        {
            _send.IsEnabled = !busy;
            _draw.IsEnabled = !busy;
            _load.IsEnabled = !busy;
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

        /// <summary>Load a registered template into the editor.</summary>
        /// <remarks>
        /// <para>
        /// The <c>.dsl</c> source verbatim, not resolved geometry. That is what
        /// makes this the exact inverse of [라이브러리에 저장], and it keeps every
        /// downstream path working unchanged: the sizes are changed by editing the
        /// <c>#param</c> lines and pressing [작도], and a request typed afterwards
        /// is treated as a revision of what is on screen — so a registered
        /// template is also the starting point for a variant of it.
        /// </para>
        /// <para>
        /// The store is reloaded on every open rather than cached, so a template
        /// saved a moment ago is in the list, as is one dropped into
        /// <c>%APPDATA%\llmdwg\templates</c> by hand.
        /// </para>
        /// </remarks>
        private void LoadFromLibrary()
        {
            TemplateStore store = TemplateStore.Load(TemplatePaths.All);
            var picker = new TemplatePickerPrompt(store, _script.Text.Trim().Length > 0);

            // ShowModalWindow, not ShowDialog — see PromptForKey.
            if (Application.ShowModalWindow(picker) != true || picker.Selected == null)
            {
                return;
            }

            Template template = picker.Selected;
            _script.Text = template.Source;

            ScriptParseResult parsed = ScriptParser.Parse(template.Source);
            ShowErrors(parsed.Errors);

            Say("불러왔습니다: " + template.Id + " (" + template.DisplayName + ")");

            if (parsed.Header.Parameters.Count > 0)
            {
                Say("  제원: " + parsed.Header.ParameterNameList() +
                    " — #param 줄의 숫자를 고친 뒤 [작도] 하세요.");
            }

            if (parsed.Errors.Count > 0)
            {
                Say("  오류 " + parsed.Errors.Count + "개 — 고쳐야 작도할 수 있습니다.");
            }
            else
            {
                Say("  기본값으로 엔티티 " + parsed.Entities.Count + "개");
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

            // ShowModalWindow, not ShowDialog — see PromptForKey.
            var dialog = new TemplateIdPrompt(parsed.Header.Name);
            if (Application.ShowModalWindow(dialog) != true)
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
