using System;
using System.IO;

namespace LlmDwg.Core.Llm
{
    /// <summary>Where a resolved key came from.</summary>
    public enum ApiKeySource
    {
        None,
        Environment,

        /// <summary>DPAPI-encrypted store, readable only by this Windows user.</summary>
        ProtectedStore,

        /// <summary>Plain text file — supported, but the encrypted store is preferred.</summary>
        SecretsFile,
    }

    /// <summary>
    /// Locates the OpenRouter API key. Never from the repository.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Both sources sit outside the working tree, which is the point: a key that
    /// is never written into the repository cannot be committed, pushed, or
    /// recovered from history by someone who clones it later. .gitignore rules
    /// and the pre-commit hook in <c>tools/hooks</c> exist to catch a key pasted
    /// in by mistake — they are not the mechanism that keeps it out.
    /// </para>
    /// <para>
    /// Resolution order mirrors esc_dwg's PHP proxy
    /// (<c>deploy/php/api/llm/chat.php</c>): environment variable first, then a
    /// file. The difference is where the file lives — esc_dwg kept
    /// <c>secrets.php</c> beside the deployed script and relied on .gitignore
    /// plus an .htaccess deny rule; here it is under %APPDATA%, out of reach of
    /// both git and any web server.
    /// </para>
    /// </remarks>
    public static class ApiKey
    {
        public const string EnvironmentVariable = "OPENROUTER_API_KEY";

        /// <summary>
        /// <c>%APPDATA%\llmdwg\secrets.txt</c>. Blank lines and <c>#</c> comment
        /// lines are ignored; the first remaining line is the key.
        /// </summary>
        public static string SecretsFilePath =>
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "llmdwg",
                "secrets.txt");

        /// <summary>
        /// Resolve the key, or null when no source supplies a usable one.
        /// </summary>
        /// <param name="protectedValue">
        /// Decrypted contents of the platform-protected store, if the caller has
        /// one. The add-in passes its DPAPI store here; callers without one pass
        /// null and get the environment-then-file behaviour.
        /// </param>
        public static string? TryResolve(out ApiKeySource source, string? protectedValue = null) =>
            Select(
                Environment.GetEnvironmentVariable(EnvironmentVariable),
                protectedValue,
                ReadSecretsFile(),
                out source);

        /// <summary>Resolve the key or explain, in the exception, how to supply one.</summary>
        /// <exception cref="InvalidOperationException">No key is configured.</exception>
        public static string Resolve()
        {
            string? key = TryResolve(out _);
            if (key == null)
            {
                throw new InvalidOperationException(SetupInstructions);
            }

            return key;
        }

        /// <summary>User-facing text for the "no key configured" case.</summary>
        public static string SetupInstructions =>
            "OpenRouter API 키가 설정되지 않았습니다. 다음 중 하나를 사용하세요:\n" +
            "  1) 환경변수 " + EnvironmentVariable + "\n" +
            "  2) 파일 " + SecretsFilePath + " (첫 줄에 키 한 줄)\n" +
            "저장소 안에는 키를 두지 마세요.";

        /// <summary>
        /// Pick between the sources. Split out from the lookups themselves so
        /// the precedence and validation rules are unit-testable.
        /// </summary>
        /// <param name="envValue">Raw <c>OPENROUTER_API_KEY</c>, or null.</param>
        /// <param name="protectedValue">
        /// Already-decrypted value from the platform-protected store, or null.
        /// Decryption is DPAPI, which needs a package on netstandard2.0 — so the
        /// add-in supplies the plaintext here and this project keeps its zero
        /// dependencies.
        /// </param>
        /// <param name="fileContents">Contents of the plain-text secrets file, or null.</param>
        internal static string? Select(
            string? envValue, string? protectedValue, string? fileContents, out ApiKeySource source)
        {
            string? fromEnv = Sanitize(envValue);
            if (fromEnv != null)
            {
                source = ApiKeySource.Environment;
                return fromEnv;
            }

            string? fromStore = Sanitize(protectedValue);
            if (fromStore != null)
            {
                source = ApiKeySource.ProtectedStore;
                return fromStore;
            }

            string? fromFile = Sanitize(FirstMeaningfulLine(fileContents));
            if (fromFile != null)
            {
                source = ApiKeySource.SecretsFile;
                return fromFile;
            }

            source = ApiKeySource.None;
            return null;
        }

        internal static string? Select(string? envValue, string? fileContents, out ApiKeySource source) =>
            Select(envValue, null, fileContents, out source);

        /// <summary>First line that is neither blank nor a <c>#</c> comment.</summary>
        internal static string? FirstMeaningfulLine(string? contents)
        {
            if (string.IsNullOrEmpty(contents))
            {
                return null;
            }

            foreach (string raw in contents!.Replace("\r\n", "\n").Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#')
                {
                    continue;
                }

                return line;
            }

            return null;
        }

        /// <summary>
        /// Trim, then reject anything that is not actually a key — including the
        /// <c>sk-or-v1-...</c> placeholder carried over from esc_dwg's
        /// <c>secrets.example.php</c>, which would otherwise be sent upstream and
        /// come back as a confusing 401.
        /// </summary>
        internal static string? Sanitize(string? value)
        {
            if (value == null)
            {
                return null;
            }

            // A quoted value is a common paste artefact from a shell or a JSON blob.
            string key = value.Trim().Trim('"', '\'');

            if (key.Length == 0 || key.Contains("...") || key.Contains("<") ||
                key.Equals("your-api-key", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return key;
        }

        private static string? ReadSecretsFile()
        {
            try
            {
                string path = SecretsFilePath;
                return File.Exists(path) ? File.ReadAllText(path) : null;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // An unreadable secrets file is the same situation as an absent
                // one: fall through and report "no key configured".
                return null;
            }
        }
    }
}
