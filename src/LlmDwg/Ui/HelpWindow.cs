using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace LlmDwg.Ui
{
    /// <summary>The palette's usage notes.</summary>
    /// <remarks>
    /// <para>
    /// The Korean counterpart to <see cref="LlmDwg.Core.Llm.ScriptSpec"/>, which
    /// says the same things in English for the model and notes that the in-app
    /// help is a separate document. They are separate because they answer
    /// different questions: the spec is an exhaustive grammar the model must not
    /// deviate from, this is what a person needs to press the first button.
    /// </para>
    /// <para>
    /// A window rather than a few lines in the log: the log is the shortest
    /// region of the palette and scrolls to its end, so help printed there would
    /// arrive already scrolled past its own first line.
    /// </para>
    /// </remarks>
    internal sealed class HelpWindow : Window
    {
        /// <summary>
        /// The worked example shown under "스크립트".
        /// </summary>
        /// <remarks>
        /// Held as a constant so the test suite can parse it. Help that shows a
        /// script the parser rejects is worse than no help, and this is exactly
        /// the drift ScriptSpec warns about — the grammar changes, and every
        /// copy of it outside the parser goes quietly stale.
        /// </remarks>
        internal const string ExampleScript = @"B = 2000
H = 1000
p1 = 0, 0
p2 = B, H

rect p1 p2
circle (B/2, H/2) H/4
text (B/2, H/2) CM 80 ""중앙""
hdim p1 (B, 0) -200";

        public HelpWindow()
        {
            Title = "llmdwg 사용법";
            Width = 580;
            MinWidth = 420;
            SizeToContent = SizeToContent.Height;
            // Tall enough to need scrolling on a short screen, so the window is
            // bounded and the body scrolls rather than running off the desktop.
            MaxHeight = SystemParameters.WorkArea.Height * 0.9;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;

            var body = new StackPanel { Margin = new Thickness(16, 14, 16, 14) };

            body.Children.Add(Lead(
                "말로 요청하면 스크립트를 만들어 도면에 그립니다. " +
                "스크립트는 가운데 편집기에서 직접 고칠 수 있습니다."));

            body.Children.Add(Heading("기본 흐름"));
            body.Children.Add(Steps(
                "맨 아래 칸에 원하는 것을 우리말로 적고 [보내기]",
                "편집기에 스크립트가 나타나고, 이어서 도면에 그려집니다",
                "숫자를 고치고 싶으면 편집기에서 고친 뒤 [작도]"));

            body.Children.Add(Heading("버튼"));
            body.Children.Add(Definitions(
                ("보내기", "요청을 모델에 보냅니다. Enter 로도 됩니다 (Shift+Enter 는 줄바꿈)."),
                ("취소", "진행 중인 요청을 멈춥니다. 요청 중에도 AutoCAD는 그대로 쓸 수 있습니다."),
                ("작도", "편집기에 있는 스크립트를 그립니다. 손으로 고친 내용도 그대로 그려집니다."),
                ("라이브러리에서\n불러오기", "등록된 템플릿의 원문을 편집기로 가져옵니다. 제원은 #param 줄의 숫자를 고쳐 바꿉니다."),
                ("라이브러리에\n저장", "지금 스크립트를 템플릿으로 등록합니다. #param 헤더가 없으면 모델이 제원을 뽑아 편집기에 띄우니, 확인한 뒤 한 번 더 누르세요."),
                ("삽입점 지정", "켜면 커서로 위치를 잡습니다 (엔터를 치면 원점)."),
                ("API 키", "OpenRouter 키를 Windows 사용자 계정으로 암호화해 저장합니다.")));

            body.Children.Add(Heading("알아두면 좋은 것"));
            body.Children.Add(Bullets(
                "이어서 하는 요청은 화면에 있는 스크립트를 고치는 것으로 해석됩니다. " +
                "다른 것을 새로 그리려면 편집기를 비우고 보내세요.",
                "등록된 템플릿에 해당하는 요청이면 모델은 제원만 뽑고 형상은 템플릿이 그립니다. " +
                "그래서 같은 물건은 언제나 같은 모양으로 나옵니다.",
                "작도는 전부 아니면 전무입니다. 오류가 하나라도 있으면 아무것도 그리지 않고 오류만 알려줍니다.",
                "한 번에 그린 것은 Ctrl+Z 한 번으로 전부 되돌아갑니다."));

            body.Children.Add(Heading("스크립트"));
            body.Children.Add(Body(
                "한 줄에 명령 하나. 좌표는 단위 없는 숫자이고 보통 mm로 씁니다. " +
                "쓸 수 있는 명령은 이것뿐입니다:"));
            body.Children.Add(Code(
                "line  circle  arc  rect  polyline  polygon\n" +
                "donut  solid  text  hdim  ldim  adim"));
            body.Children.Add(Code(ExampleScript));
            body.Children.Add(Note(
                "치수(hdim·ldim·adim)의 문자 높이·화살표·소수 자릿수는 도면에 설정된 " +
                "치수 스타일을 그대로 따릅니다. 치수가 너무 작거나 크게 나오면 " +
                "스크립트가 아니라 DIMSTYLE 에서 고치세요. " +
                "레이어·색상·선종류는 아직 없습니다."));

            body.Children.Add(Heading("명령행에서"));
            body.Children.Add(Body(
                "팔레트를 열고 닫는 명령은 LLMDWG 와 LLMDWGCLOSE 입니다. " +
                "나머지 명령 목록은 LLMDWGINFO 로 볼 수 있습니다."));

            var close = new Button
            {
                Content = "닫기",
                IsDefault = true,
                IsCancel = true,
                Padding = new Thickness(20, 4, 20, 4),
                Margin = new Thickness(16, 0, 16, 12),
                HorizontalAlignment = HorizontalAlignment.Right,
            };

            // Docked outside the scroll viewer so it stays reachable when the
            // body is taller than the screen.
            var root = new DockPanel();
            DockPanel.SetDock(close, Dock.Bottom);
            root.Children.Add(close);
            root.Children.Add(new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = body,
            });

            Content = root;
        }

        // ─── Building blocks ────────────────────────────────────────────────

        private static TextBlock Lead(string text) => new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
        };

        private static TextBlock Heading(string text) => new TextBlock
        {
            Text = text,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 16, 0, 5),
        };

        private static TextBlock Body(string text) => new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
        };

        private static TextBlock Note(string text) => new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brushes.Gray,
            Margin = new Thickness(0, 6, 0, 0),
        };

        private static Border Code(string text) => new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0xF4, 0xF4, 0xF4)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xDD, 0xDD, 0xDD)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 6, 0, 0),
            Child = new TextBlock
            {
                Text = text,
                FontFamily = new FontFamily("Consolas, D2Coding, Courier New"),
                // Not wrapped: a wrapped script line reads as two commands.
                TextWrapping = TextWrapping.NoWrap,
                Foreground = new SolidColorBrush(Color.FromRgb(0x22, 0x22, 0x22)),
            },
        };

        /// <summary>A numbered list, for things done in order.</summary>
        private static UIElement Steps(params string[] steps)
        {
            var rows = new (string, string)[steps.Length];
            for (int i = 0; i < steps.Length; i++)
            {
                rows[i] = ((i + 1) + ".", steps[i]);
            }

            return TwoColumns(rows, FontWeights.Normal);
        }

        /// <summary>A bulleted list, for things true independently of each other.</summary>
        private static UIElement Bullets(params string[] items)
        {
            var rows = new (string, string)[items.Length];
            for (int i = 0; i < items.Length; i++)
            {
                rows[i] = ("·", items[i]);
            }

            return TwoColumns(rows, FontWeights.Normal);
        }

        /// <summary>A term/description list, for the buttons.</summary>
        private static UIElement Definitions(params (string Term, string Description)[] rows) =>
            TwoColumns(rows, FontWeights.SemiBold);

        /// <summary>
        /// The shape every list here has: a narrow marker column and a wrapping
        /// description beside it.
        /// </summary>
        /// <remarks>
        /// A grid rather than one bullet per <c>TextBlock</c>, so that a
        /// description wrapping to a second line stays indented under the first
        /// instead of sliding back under its own marker.
        /// </remarks>
        private static Grid TwoColumns(
            (string Term, string Description)[] rows, FontWeight termWeight)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(1, GridUnitType.Star),
            });

            for (int i = 0; i < rows.Length; i++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                var term = new TextBlock
                {
                    Text = rows[i].Term,
                    FontWeight = termWeight,
                    Margin = new Thickness(0, 0, 10, 5),
                };

                Grid.SetRow(term, i);
                Grid.SetColumn(term, 0);
                grid.Children.Add(term);

                var description = new TextBlock
                {
                    Text = rows[i].Description,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 5),
                };

                Grid.SetRow(description, i);
                Grid.SetColumn(description, 1);
                grid.Children.Add(description);
            }

            return grid;
        }
    }
}
