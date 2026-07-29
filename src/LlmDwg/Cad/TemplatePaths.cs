using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace LlmDwg.Cad
{
    /// <summary>Where the add-in looks for registered templates.</summary>
    public static class TemplatePaths
    {
        /// <summary>Templates shipped with the add-in, copied beside the assembly at build time.</summary>
        public static string BuiltIn =>
            Path.Combine(
                Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? ".",
                "templates");

        /// <summary>
        /// The user's own library, <c>%APPDATA%\llmdwg\templates</c>.
        /// </summary>
        /// <remarks>
        /// Outside the install directory so it survives an update, and outside
        /// any repository so saving a template can never stage a file.
        /// </remarks>
        public static string User =>
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "llmdwg",
                "templates");

        /// <summary>Search order: built-in first, user library second (user wins).</summary>
        public static IReadOnlyList<string> All => new[] { BuiltIn, User };
    }
}
