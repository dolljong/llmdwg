using System;
using Autodesk.AutoCAD.Windows;

namespace LlmDwg.Ui
{
    /// <summary>Owns the single palette instance.</summary>
    /// <remarks>
    /// The <see cref="PaletteSet"/> is created once and reused: AutoCAD stores
    /// its dock state, size and visibility against the GUID below, so making a
    /// new one each time would lose the user's layout on every toggle.
    /// </remarks>
    internal static class PaletteHost
    {
        // Fixed and arbitrary. Changing it makes AutoCAD forget where the user
        // docked the palette.
        private static readonly Guid PaletteId = new Guid("6f4d0d9a-9a3f-4f24-8f7b-0d2a1f7c5b31");

        private static PaletteSet? _paletteSet;

        /// <summary>Show the palette, creating it on first use.</summary>
        public static void Show()
        {
            if (_paletteSet == null)
            {
                _paletteSet = new PaletteSet("llmdwg", PaletteId)
                {
                    Style = PaletteSetStyles.ShowPropertiesMenu |
                            PaletteSetStyles.ShowAutoHideButton |
                            PaletteSetStyles.ShowCloseButton,
                    MinimumSize = new System.Drawing.Size(340, 480),
                    DockEnabled = DockSides.Left | DockSides.Right,
                };

                _paletteSet.AddVisual("llmdwg", new AgentPaletteControl());
            }

            _paletteSet.Visible = true;
        }

        /// <summary>Hide the palette if it is open.</summary>
        public static void Hide()
        {
            if (_paletteSet != null)
            {
                _paletteSet.Visible = false;
            }
        }

        public static bool IsVisible => _paletteSet?.Visible == true;
    }
}
