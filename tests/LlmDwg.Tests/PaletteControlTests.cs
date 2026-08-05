using System;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using LlmDwg.Core.Script;
using LlmDwg.Ui;
using Xunit;

namespace LlmDwg.Tests
{
    /// <summary>
    /// Builds the palette's WPF tree.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A UI assembled in code fails at construction — a bad grid row index, a
    /// control added twice, a null in the layout path. Those are exactly the
    /// mistakes that would otherwise surface as a palette that refuses to open
    /// inside AutoCAD, minutes into a manual test, with a dialog that names no
    /// line number.
    /// </para>
    /// <para>
    /// What this cannot cover is the palette actually docking and running in
    /// AutoCAD: that needs AutoCAD's own process and a human. The construction
    /// path is the part with the logic in it.
    /// </para>
    /// </remarks>
    public class PaletteControlTests
    {
        /// <summary>
        /// Run on a dedicated STA thread. WPF objects require it, and xunit's
        /// threads are MTA.
        /// </summary>
        private static T OnStaThread<T>(Func<T> work)
        {
            T result = default!;
            Exception? failure = null;

            var thread = new Thread(() =>
            {
                try
                {
                    result = work();
                }
                catch (Exception e)
                {
                    failure = e;
                }
            });

            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join(TimeSpan.FromSeconds(30));

            if (failure != null)
            {
                throw new Xunit.Sdk.XunitException(
                    "STA thread threw: " + failure);
            }

            return result;
        }

        [Fact]
        public void PaletteBuildsItsLayout()
        {
            int rows = OnStaThread(() =>
            {
                var control = new AgentPaletteControl();
                var grid = Assert.IsType<Grid>(control.Content);

                // Header, log, label, script, errors, input, buttons.
                Assert.Equal(7, grid.RowDefinitions.Count);
                Assert.Equal(grid.RowDefinitions.Count, grid.Children.Count);
                return grid.RowDefinitions.Count;
            });

            Assert.Equal(7, rows);
        }

        /// <summary>
        /// The status line is the first thing a user reads, and with no key
        /// configured it has to say how to set one up rather than sitting blank.
        /// </summary>
        [Fact]
        public void StatusLineIsPopulatedOnConstruction()
        {
            string status = OnStaThread(() =>
            {
                var control = new AgentPaletteControl();
                var grid = (Grid)control.Content;

                // Row 0 is the header: the status text plus the [API 키] button.
                var header = (DockPanel)grid.Children[0];
                return header.Children.OfType<TextBlock>().Single().Text;
            });

            Assert.False(string.IsNullOrWhiteSpace(status));
            // Either a model is named, or the missing key is pointed at.
            Assert.True(
                status.Contains("모델") || status.Contains("API 키"),
                "status said: " + status);
        }

        /// <summary>
        /// The header carries the two buttons that are about the palette rather
        /// than about the drawing.
        /// </summary>
        [Fact]
        public void HeaderCarriesHelpAndKeyButtons()
        {
            string[] labels = OnStaThread(() =>
            {
                var control = new AgentPaletteControl();
                var grid = (Grid)control.Content;
                var header = (DockPanel)grid.Children[0];

                return header.Children.OfType<Button>()
                    .Select(b => (string)b.Content)
                    .ToArray();
            });

            Assert.Contains("도움말", labels);
            Assert.Contains("API 키", labels);
        }

        [Fact]
        public void HelpWindowBuildsItsLayout()
        {
            bool built = OnStaThread(() =>
            {
                var help = new HelpWindow();
                var root = Assert.IsType<DockPanel>(help.Content);

                // A scrolling body plus a close button that stays outside it.
                Assert.Equal(2, root.Children.Count);
                Assert.Contains(root.Children.OfType<Button>(),
                    b => (string)b.Content == "닫기");
                Assert.Single(root.Children.OfType<ScrollViewer>());
                return true;
            });

            Assert.True(built);
        }

        /// <summary>
        /// The example script in the help has to be a script the parser accepts.
        /// </summary>
        /// <remarks>
        /// It is a copy of the grammar living outside the parser, which is the
        /// exact thing ScriptSpec warns goes stale. Showing a beginner an example
        /// that fails the moment they press [작도] is worse than showing none.
        /// </remarks>
        [Fact]
        public void HelpExampleScriptParsesAndDraws()
        {
            ScriptParseResult parsed = ScriptParser.Parse(HelpWindow.ExampleScript);

            Assert.Empty(parsed.Errors);
            // rect, circle, text, hdim.
            Assert.Equal(4, parsed.Entities.Count);
            Assert.True(parsed.Ok);
        }

        [Fact]
        public void TemplateIdPromptValidatesAsYouType()
        {
            (bool empty, bool korean, bool valid) = OnStaThread(() =>
            {
                var dialog = new TemplateIdPrompt("박스암거");
                var panel = (StackPanel)dialog.Content;
                var box = (TextBox)panel.Children[2];
                var buttons = (StackPanel)panel.Children[4];
                var ok = (Button)buttons.Children[0];

                bool whenEmpty = ok.IsEnabled;

                box.Text = "박스암거";
                bool whenKorean = ok.IsEnabled;

                box.Text = "box-culvert";
                bool whenValid = ok.IsEnabled;

                return (whenEmpty, whenKorean, whenValid);
            });

            Assert.False(empty);
            // The id becomes a file name and is typed at the command line.
            Assert.False(korean);
            Assert.True(valid);
        }
    }
}
