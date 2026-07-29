using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using LlmDwg.Core.Llm;
using LlmDwg.Llm;
using Xunit;

namespace LlmDwg.Tests
{
    /// <summary>
    /// The encrypted key store. These touch the real %APPDATA% path, so each
    /// test restores whatever was there — a developer running the suite must not
    /// lose their own key.
    /// </summary>
    [Collection("ProtectedKeyStore")]
    public class ProtectedKeyStoreTests : IDisposable
    {
        // Deliberately short. A realistic-length tail matches the key pattern in
        // tools/hooks/pre-commit and would block anyone from committing this
        // file — which is exactly what the hook did the first time it was
        // written the obvious way.
        private const string Sample = "sk-or-v1-EXAMPLE";

        private readonly byte[]? _original;

        public ProtectedKeyStoreTests() =>
            _original = File.Exists(ProtectedKeyStore.FilePath)
                ? File.ReadAllBytes(ProtectedKeyStore.FilePath)
                : null;

        public void Dispose()
        {
            if (_original != null)
            {
                File.WriteAllBytes(ProtectedKeyStore.FilePath, _original);
            }
            else if (File.Exists(ProtectedKeyStore.FilePath))
            {
                File.Delete(ProtectedKeyStore.FilePath);
            }
        }

        [Fact]
        public void RoundTripsAKey()
        {
            ProtectedKeyStore.Save(Sample);

            Assert.True(ProtectedKeyStore.Exists);
            Assert.Equal(Sample, ProtectedKeyStore.TryLoad());
        }

        /// <summary>
        /// The whole point: what lands on disk must not be the key. A store that
        /// silently wrote plaintext would look identical from the outside.
        /// </summary>
        [Fact]
        public void WhatIsWrittenIsNotThePlaintext()
        {
            ProtectedKeyStore.Save(Sample);

            byte[] onDisk = File.ReadAllBytes(ProtectedKeyStore.FilePath);
            string asText = Encoding.UTF8.GetString(onDisk);

            Assert.DoesNotContain("sk-or-v1", asText);
            Assert.DoesNotContain(Sample, asText);
            Assert.True(onDisk.Length > Sample.Length, "suspiciously small for a DPAPI blob");
        }

        [Fact]
        public void SurroundingWhitespaceIsTrimmed()
        {
            ProtectedKeyStore.Save("   " + Sample + "  \r\n");
            Assert.Equal(Sample, ProtectedKeyStore.TryLoad());
        }

        [Fact]
        public void ClearRemovesIt()
        {
            ProtectedKeyStore.Save(Sample);
            ProtectedKeyStore.Clear();

            Assert.False(ProtectedKeyStore.Exists);
            Assert.Null(ProtectedKeyStore.TryLoad());
        }

        [Fact]
        public void MissingStoreReadsAsNull()
        {
            ProtectedKeyStore.Clear();
            Assert.Null(ProtectedKeyStore.TryLoad());
        }

        /// <summary>
        /// A blob written by another Windows account cannot be decrypted here.
        /// Unreadable is treated as absent, so the user is asked for the key
        /// again instead of seeing a cryptographic exception.
        /// </summary>
        [Fact]
        public void UnreadableStoreReadsAsNullRatherThanThrowing()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ProtectedKeyStore.FilePath)!);
            File.WriteAllBytes(ProtectedKeyStore.FilePath, new byte[] { 1, 2, 3, 4, 5 });

            Assert.Null(ProtectedKeyStore.TryLoad());
        }

        [Fact]
        public void RefusesAnEmptyKey() =>
            Assert.Throws<ArgumentException>(() => ProtectedKeyStore.Save("   "));

        /// <summary>
        /// The entropy is app-specific, so a blob protected without it — however
        /// it got there — is not silently accepted.
        /// </summary>
        [Fact]
        public void BlobProtectedWithoutTheAppEntropyIsRejected()
        {
            byte[] foreign = ProtectedData.Protect(
                Encoding.UTF8.GetBytes(Sample), null, DataProtectionScope.CurrentUser);

            Directory.CreateDirectory(Path.GetDirectoryName(ProtectedKeyStore.FilePath)!);
            File.WriteAllBytes(ProtectedKeyStore.FilePath, foreign);

            Assert.Null(ProtectedKeyStore.TryLoad());
        }
    }

    /// <summary>Resolution order across all three sources.</summary>
    public class ApiKeySourceOrderTests
    {
        private const string FromEnv = "sk-or-v1-ENV";
        private const string FromStore = "sk-or-v1-STORE";
        private const string FromFile = "sk-or-v1-FILE";

        [Fact]
        public void EnvironmentBeatsEverything()
        {
            Assert.Equal(FromEnv, ApiKey.Select(FromEnv, FromStore, FromFile, out ApiKeySource source));
            Assert.Equal(ApiKeySource.Environment, source);
        }

        /// <summary>
        /// The encrypted store outranks the plain file, so a user who moves up
        /// from secrets.txt starts using the protected copy without deleting
        /// anything.
        /// </summary>
        [Fact]
        public void ProtectedStoreBeatsThePlainFile()
        {
            Assert.Equal(FromStore, ApiKey.Select(null, FromStore, FromFile, out ApiKeySource source));
            Assert.Equal(ApiKeySource.ProtectedStore, source);
        }

        [Fact]
        public void PlainFileIsStillHonoured()
        {
            Assert.Equal(FromFile, ApiKey.Select(null, null, FromFile, out ApiKeySource source));
            Assert.Equal(ApiKeySource.SecretsFile, source);
        }

        [Fact]
        public void NothingConfiguredReportsNone()
        {
            Assert.Null(ApiKey.Select(null, null, null, out ApiKeySource source));
            Assert.Equal(ApiKeySource.None, source);
        }

        [Fact]
        public void APlaceholderInTheStoreDoesNotMaskTheFile()
        {
            Assert.Equal(FromFile,
                ApiKey.Select(null, "sk-or-v1-...", FromFile, out ApiKeySource source));
            Assert.Equal(ApiKeySource.SecretsFile, source);
        }
    }
}
