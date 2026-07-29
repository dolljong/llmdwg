using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LlmDwg.Core.Templates;

namespace LlmDwg.Ui
{
    /// <summary>Asks for the id a template will be registered under.</summary>
    /// <remarks>
    /// A separate id from the display name because the id becomes a file name
    /// and is typed at the AutoCAD command line, so it has to be ASCII — while
    /// the name people read should be Korean.
    /// </remarks>
    internal sealed class TemplateIdPrompt : Window
    {
        private readonly TextBox _id = new TextBox();
        private readonly TextBlock _hint = new TextBlock { Foreground = Brushes.Gray };

        public TemplateIdPrompt(string displayName)
        {
            Title = "템플릿 등록";
            SizeToContent = SizeToContent.Height;
            Width = 380;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;

            var panel = new StackPanel { Margin = new Thickness(14) };

            panel.Children.Add(new TextBlock
            {
                Text = displayName.Length > 0 ? displayName : "(이름 없음)",
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 8),
            });

            panel.Children.Add(new TextBlock
            {
                Text = "id (파일 이름이 됩니다 — 영문자·숫자·하이픈·밑줄)",
                Margin = new Thickness(0, 0, 0, 4),
            });

            _id.Margin = new Thickness(0, 0, 0, 4);
            _id.TextChanged += (_, __) => Validate();
            panel.Children.Add(_id);

            _hint.Margin = new Thickness(0, 0, 0, 10);
            panel.Children.Add(_hint);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
            };

            var ok = new Button
            {
                Content = "등록",
                IsDefault = true,
                IsEnabled = false,
                Padding = new Thickness(16, 4, 16, 4),
                Margin = new Thickness(0, 0, 6, 0),
            };

            var cancel = new Button
            {
                Content = "취소",
                IsCancel = true,
                Padding = new Thickness(16, 4, 16, 4),
            };

            ok.Click += (_, __) =>
            {
                TemplateId = _id.Text.Trim();
                DialogResult = true;
            };

            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            panel.Children.Add(buttons);

            Content = panel;
            Loaded += (_, __) => _id.Focus();

            OkButton = ok;
            Validate();
        }

        private Button OkButton { get; }

        public string TemplateId { get; private set; } = string.Empty;

        private void Validate()
        {
            string candidate = _id.Text.Trim();
            bool valid = TemplateStore.IsValidId(candidate);

            OkButton.IsEnabled = valid;
            _hint.Text = candidate.Length == 0
                ? "예: box-culvert, plate-with-hole"
                : valid
                    ? candidate + TemplateStore.Extension + " 로 저장됩니다"
                    : "영문자·숫자·하이픈·밑줄만 쓸 수 있습니다";
        }
    }
}
