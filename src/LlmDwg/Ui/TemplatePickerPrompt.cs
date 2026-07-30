using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LlmDwg.Core.Script;
using LlmDwg.Core.Templates;

namespace LlmDwg.Ui
{
    /// <summary>Picks a registered template to load into the script editor.</summary>
    /// <remarks>
    /// <para>
    /// The inverse of <see cref="TemplateIdPrompt"/>: that one writes the editor's
    /// script into the library, this one reads it back out.
    /// </para>
    /// <para>
    /// The detail pane exists because an id alone is not enough to choose with. A
    /// library of a dozen box culverts differs by its declared parameters and by
    /// which directory it came from, and picking the wrong one is only obvious
    /// after it has been drawn.
    /// </para>
    /// </remarks>
    internal sealed class TemplatePickerPrompt : Window
    {
        private static readonly FontFamily Mono =
            new FontFamily("Consolas, D2Coding, Courier New");

        private readonly ListBox _list = new ListBox();
        private readonly TextBlock _detail = new TextBlock();
        private readonly TextBlock _detailErrors = new TextBlock();
        private readonly Button _ok;

        public TemplatePickerPrompt(TemplateStore store, bool willOverwrite)
        {
            Title = "라이브러리에서 불러오기";
            Width = 560;
            Height = 480;
            MinWidth = 380;
            MinHeight = 320;
            ResizeMode = ResizeMode.CanResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;

            _ok = new Button
            {
                Content = "불러오기",
                IsDefault = true,
                IsEnabled = false,
                Padding = new Thickness(16, 4, 16, 4),
                Margin = new Thickness(0, 0, 6, 0),
            };

            Content = BuildLayout(store, willOverwrite);

            _list.SelectionChanged += (_, __) => RefreshDetail();
            _list.MouseDoubleClick += (_, __) => Accept();
            _ok.Click += (_, __) => Accept();

            // Preselecting means Enter loads the first template, and the detail
            // pane is never blank on open.
            if (_list.Items.Count > 0)
            {
                _list.SelectedIndex = 0;
            }

            Loaded += (_, __) => _list.Focus();
        }

        /// <summary>The chosen template, or null when the dialog was cancelled.</summary>
        public Template? Selected { get; private set; }

        // ─── Layout ─────────────────────────────────────────────────────────

        private UIElement BuildLayout(TemplateStore store, bool willOverwrite)
        {
            var grid = new Grid { Margin = new Thickness(14) };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });  // warning
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });  // heading
            grid.RowDefinitions.Add(new RowDefinition
            {
                Height = new GridLength(1, GridUnitType.Star),
            });                                                                      // list
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });  // detail
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });  // buttons

            // Shown in the dialog rather than as a second confirmation box: the
            // user decides with the fact in front of them, and a load they meant
            // to make still costs one click.
            if (willOverwrite)
            {
                Add(grid, new TextBlock
                {
                    Text = "! 스크립트 칸에 있는 내용을 덮어씁니다.",
                    Foreground = Brushes.Firebrick,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 8),
                }, 0);
            }

            Add(grid, new TextBlock
            {
                Text = "등록된 템플릿 " + store.Templates.Count + "개",
                Foreground = Brushes.Gray,
                Margin = new Thickness(0, 0, 0, 4),
            }, 1);

            foreach (Template template in store.Templates)
            {
                _list.Items.Add(BuildRow(template));
            }

            if (store.Templates.Count == 0)
            {
                Add(grid, BuildEmptyNotice(store), 2);
            }
            else
            {
                Add(grid, _list, 2);
            }

            Add(grid, BuildDetailPane(store), 3);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 10, 0, 0),
            };

            buttons.Children.Add(_ok);
            buttons.Children.Add(new Button
            {
                Content = "취소",
                IsCancel = true,
                Padding = new Thickness(16, 4, 16, 4),
            });

            Add(grid, buttons, 4);

            return grid;
        }

        /// <summary>One row: id in a fixed monospaced column, display name beside it.</summary>
        private static ListBoxItem BuildRow(Template template)
        {
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(170),
            });
            row.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(1, GridUnitType.Star),
            });

            var id = new TextBlock
            {
                Text = template.Id,
                FontFamily = Mono,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };

            var name = new TextBlock
            {
                Text = template.DisplayName,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };

            Grid.SetColumn(name, 1);
            row.Children.Add(id);
            row.Children.Add(name);

            return new ListBoxItem
            {
                Content = row,
                Tag = template,
                Padding = new Thickness(4, 3, 4, 3),
            };
        }

        private UIElement BuildEmptyNotice(TemplateStore store)
        {
            var panel = new StackPanel();

            panel.Children.Add(new TextBlock
            {
                Text = "등록된 템플릿이 없습니다.\n" +
                       "스크립트를 만든 뒤 [라이브러리에 저장]을 누르면 여기에 나타납니다.",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8),
            });

            panel.Children.Add(new TextBlock
            {
                Text = "검색 경로:\n  " + string.Join("\n  ", store.Directories),
                TextWrapping = TextWrapping.Wrap,
                FontSize = 11,
                Foreground = Brushes.Gray,
            });

            return panel;
        }

        private UIElement BuildDetailPane(TemplateStore store)
        {
            var panel = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };

            _detail.TextWrapping = TextWrapping.Wrap;
            panel.Children.Add(_detail);

            _detailErrors.TextWrapping = TextWrapping.Wrap;
            _detailErrors.Foreground = Brushes.Firebrick;
            _detailErrors.Margin = new Thickness(0, 4, 0, 0);
            panel.Children.Add(_detailErrors);

            // A file that could not be read at all is not in the list, so this is
            // the only place it can be reported.
            if (store.LoadErrors.Count > 0)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = "읽지 못한 파일:\n  " + string.Join("\n  ", store.LoadErrors),
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = Brushes.Firebrick,
                    Margin = new Thickness(0, 4, 0, 0),
                });
            }

            return new ScrollViewer
            {
                Content = panel,
                MaxHeight = 150,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            };
        }

        private static void Add(Grid grid, UIElement element, int row)
        {
            Grid.SetRow(element, row);
            grid.Children.Add(element);
        }

        // ─── State ──────────────────────────────────────────────────────────

        private Template? Current =>
            (_list.SelectedItem as ListBoxItem)?.Tag as Template;

        private void RefreshDetail()
        {
            Template? template = Current;
            _ok.IsEnabled = template != null;

            if (template == null)
            {
                _detail.Text = string.Empty;
                _detailErrors.Text = string.Empty;
                return;
            }

            MetaHeader header = template.Header;
            var lines = new List<string> { template.DisplayName };

            if (header.Description.Length > 0)
            {
                lines.Add(header.Description);
            }

            if (header.Tags.Count > 0)
            {
                lines.Add("태그: " + string.Join(", ", header.Tags));
            }

            lines.Add(header.Parameters.Count == 0
                ? "제원: 없음 (크기를 바꿀 수 없는 스크립트입니다)"
                : "제원:");

            foreach (TemplateParameter p in header.Parameters)
            {
                lines.Add("    " + p);
            }

            lines.Add(string.Empty);
            lines.Add(template.Path);

            _detail.Text = string.Join("\n", lines);

            _detailErrors.Text = header.Errors.Count == 0
                ? string.Empty
                : "헤더 오류:\n" + string.Join("\n",
                    header.Errors.Select(e => "  ! line " + e.Line + ": " + e.Message));
        }

        private void Accept()
        {
            Template? template = Current;
            if (template == null)
            {
                return;
            }

            Selected = template;
            DialogResult = true;
        }
    }
}
