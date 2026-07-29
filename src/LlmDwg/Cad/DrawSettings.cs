using System;
using System.Globalization;
using System.IO;

namespace LlmDwg.Cad
{
    /// <summary>Preferences that outlive an AutoCAD session.</summary>
    /// <remarks>
    /// A file rather than a static field: a setting that resets on every launch
    /// is one the user has to keep re-applying, which is worse than not offering
    /// it. Lives beside the key and the template library under %APPDATA%.
    /// </remarks>
    public static class DrawSettings
    {
        private const string PickKey = "pick_insertion_point";

        private static bool? _pickInsertionPoint;

        public static string FilePath =>
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "llmdwg",
                "settings.txt");

        /// <summary>
        /// Ask where to place geometry instead of drawing it at the origin.
        /// </summary>
        /// <remarks>
        /// On by default: scripts draw around their own origin, which is right
        /// for a reusable template and wrong for someone with a drawing already
        /// open. Turned off for the headless checks in tools/, which have no
        /// cursor to pick with.
        /// </remarks>
        public static bool PickInsertionPoint
        {
            get => _pickInsertionPoint ??= Read(PickKey, defaultValue: true);
            set
            {
                _pickInsertionPoint = value;
                Write(PickKey, value);
            }
        }

        private static bool Read(string key, bool defaultValue)
        {
            try
            {
                if (!File.Exists(FilePath))
                {
                    return defaultValue;
                }

                foreach (string raw in File.ReadAllLines(FilePath))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line[0] == '#')
                    {
                        continue;
                    }

                    string[] parts = line.Split(new[] { '=' }, 2);
                    if (parts.Length == 2 &&
                        string.Equals(parts[0].Trim(), key, StringComparison.OrdinalIgnoreCase) &&
                        bool.TryParse(parts[1].Trim(), out bool parsed))
                    {
                        return parsed;
                    }
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // An unreadable settings file is the same as none.
            }

            return defaultValue;
        }

        private static void Write(string key, bool value)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.WriteAllText(FilePath,
                    key + "=" + value.ToString(CultureInfo.InvariantCulture).ToLowerInvariant() +
                    Environment.NewLine);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // Not being able to remember the setting is not worth failing a
                // drawing over; it simply reverts next session.
            }
        }
    }
}
