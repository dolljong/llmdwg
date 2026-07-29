using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LlmDwg.Llm;

namespace LlmDwg.Ui
{
    /// <summary>Collects an OpenRouter key and stores it encrypted.</summary>
    internal sealed class ApiKeyPrompt : Window
    {
        private readonly PasswordBox _key = new PasswordBox();

        public ApiKeyPrompt()
        {
            Title = "OpenRouter API 키";
            SizeToContent = SizeToContent.Height;
            Width = 460;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;

            var panel = new StackPanel { Margin = new Thickness(14) };

            panel.Children.Add(new TextBlock
            {
                Text = "키는 Windows 사용자 계정으로 암호화해 저장합니다.\n" +
                       "다른 계정이나 다른 PC로 파일을 옮겨도 읽을 수 없습니다.",
                TextWrapping = TextWrapping.Wrap,
                Foreground = Brushes.Gray,
                Margin = new Thickness(0, 0, 0, 10),
            });

            panel.Children.Add(new TextBlock
            {
                Text = ProtectedKeyStore.FilePath,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 11,
                Foreground = Brushes.Gray,
                Margin = new Thickness(0, 0, 0, 10),
            });

            // Created before the handler that captures it, so the field is
            // definitely assigned by the time the lambda can run.
            var ok = new Button
            {
                Content = "저장",
                IsDefault = true,
                IsEnabled = false,
                Padding = new Thickness(16, 4, 16, 4),
                Margin = new Thickness(0, 0, 6, 0),
            };

            _key.Margin = new Thickness(0, 0, 0, 12);
            _key.PasswordChanged += (_, __) => ok.IsEnabled = _key.Password.Trim().Length > 0;
            panel.Children.Add(_key);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
            };

            var clear = new Button
            {
                Content = "삭제",
                IsEnabled = ProtectedKeyStore.Exists,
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
                ProtectedKeyStore.Save(_key.Password);
                DialogResult = true;
            };

            clear.Click += (_, __) =>
            {
                ProtectedKeyStore.Clear();
                DialogResult = true;
            };

            buttons.Children.Add(ok);
            buttons.Children.Add(clear);
            buttons.Children.Add(cancel);
            panel.Children.Add(buttons);

            Content = panel;
            Loaded += (_, __) => _key.Focus();
        }
    }
}

