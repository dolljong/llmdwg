using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using LlmDwg.Core.Llm;

namespace LlmDwg.Llm
{
    /// <summary>
    /// The API key, encrypted so that only this Windows user can read it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// DPAPI with <see cref="DataProtectionScope.CurrentUser"/>: the key material
    /// is derived from the user's Windows credentials, so the file is useless if
    /// copied to another account or machine. That is the whole benefit — it is
    /// not protection against the user's own processes, and nothing here would
    /// stop malware already running as them.
    /// </para>
    /// <para>
    /// Lives in the add-in rather than <c>LlmDwg.Core</c> because
    /// <c>ProtectedData</c> needs a NuGet package on netstandard2.0, and Core's
    /// value is having no dependencies to drag into AutoCAD's AppDomain. On
    /// .NET Framework it is simply part of System.Security.
    /// </para>
    /// </remarks>
    public static class ProtectedKeyStore
    {
        /// <summary>Extra input to the derivation, so the blob is specific to this app.</summary>
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("llmdwg/openrouter/v1");

        public static string FilePath =>
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "llmdwg",
                "secrets.dat");

        public static bool Exists => File.Exists(FilePath);

        /// <summary>Encrypt and store a key, replacing any existing one.</summary>
        public static void Save(string apiKey)
        {
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                throw new ArgumentException("API key is required", nameof(apiKey));
            }

            byte[] plaintext = Encoding.UTF8.GetBytes(apiKey.Trim());
            byte[] encrypted = ProtectedData.Protect(
                plaintext, Entropy, DataProtectionScope.CurrentUser);

            Array.Clear(plaintext, 0, plaintext.Length);

            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllBytes(FilePath, encrypted);
        }

        /// <summary>Remove the stored key.</summary>
        public static void Clear()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    File.Delete(FilePath);
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // Nothing useful to do; the caller re-reads and sees it is still there.
            }
        }

        /// <summary>Decrypt the stored key, or null when there is none to read.</summary>
        public static string? TryLoad()
        {
            try
            {
                if (!File.Exists(FilePath))
                {
                    return null;
                }

                byte[] decrypted = ProtectedData.Unprotect(
                    File.ReadAllBytes(FilePath), Entropy, DataProtectionScope.CurrentUser);

                return Encoding.UTF8.GetString(decrypted);
            }
            catch (CryptographicException)
            {
                // Written by a different Windows user, or the profile was
                // rebuilt. Unreadable is the same as absent — the user is
                // prompted to enter the key again.
                return null;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>
        /// Resolve the key across every source the add-in supports.
        /// </summary>
        /// <remarks>
        /// Order: environment variable, then this encrypted store, then the plain
        /// text file. The plain file is kept because it is what
        /// <c>ApiKey.SetupInstructions</c> has always described and what a
        /// scripted setup would write — but the palette writes here instead.
        /// </remarks>
        public static string? Resolve(out ApiKeySource source) =>
            ApiKey.TryResolve(out source, TryLoad());
    }
}
