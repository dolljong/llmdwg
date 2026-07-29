using LlmDwg.Core.Llm;

namespace LlmDwg.Core.Tests;

/// <summary>
/// The resolver is what actually keeps the key out of the repository, so its
/// precedence and rejection rules are pinned here.
/// </summary>
public class ApiKeyTests
{
    // Deliberately short. A realistic-length tail would match the key pattern in
    // tools/hooks/pre-commit and block anyone from committing this very file —
    // security-scanning code and its tests always contain key-shaped strings.
    // Sanitize() does not inspect length, so the shorter value tests the same code.
    private const string RealisticKey = "sk-or-v1-EXAMPLE";

    [Fact]
    public void EnvironmentWins()
    {
        string? key = ApiKey.Select(RealisticKey, "sk-or-v1-fromfile", out ApiKeySource source);
        Assert.Equal(RealisticKey, key);
        Assert.Equal(ApiKeySource.Environment, source);
    }

    [Fact]
    public void FallsBackToSecretsFile()
    {
        string? key = ApiKey.Select(null, RealisticKey + "\n", out ApiKeySource source);
        Assert.Equal(RealisticKey, key);
        Assert.Equal(ApiKeySource.SecretsFile, source);
    }

    [Fact]
    public void ReportsNoneWhenNeitherSourceHasAKey()
    {
        Assert.Null(ApiKey.Select(null, null, out ApiKeySource source));
        Assert.Equal(ApiKeySource.None, source);
    }

    /// <summary>An empty env var must not mask a perfectly good secrets file.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void BlankEnvironmentValueDefersToTheFile(string envValue)
    {
        string? key = ApiKey.Select(envValue, RealisticKey, out ApiKeySource source);
        Assert.Equal(RealisticKey, key);
        Assert.Equal(ApiKeySource.SecretsFile, source);
    }

    /// <summary>
    /// The placeholder from esc_dwg's secrets.example.php. Accepting it would
    /// send a nonsense key upstream and surface as an unexplained 401.
    /// </summary>
    [Theory]
    [InlineData("sk-or-v1-...")]
    [InlineData("<your key here>")]
    [InlineData("your-api-key")]
    [InlineData("")]
    [InlineData("   ")]
    public void RejectsPlaceholders(string value) => Assert.Null(ApiKey.Sanitize(value));

    [Theory]
    [InlineData("\"" + RealisticKey + "\"")]
    [InlineData("'" + RealisticKey + "'")]
    [InlineData("  " + RealisticKey + "  \n")]
    public void StripsPasteArtefacts(string value) =>
        Assert.Equal(RealisticKey, ApiKey.Sanitize(value));

    [Fact]
    public void SecretsFileSkipsCommentsAndBlankLines()
    {
        string contents = "# OpenRouter key — 이 파일은 저장소 밖에 있습니다\n\n" + RealisticKey + "\n";
        Assert.Equal(RealisticKey, ApiKey.FirstMeaningfulLine(contents));
    }

    [Fact]
    public void SecretsFileWithOnlyCommentsYieldsNothing() =>
        Assert.Null(ApiKey.FirstMeaningfulLine("# nothing here\n\n#   \n"));

    /// <summary>The key path must be outside the repository, or none of this holds.</summary>
    [Fact]
    public void SecretsFileLivesUnderAppData()
    {
        string path = ApiKey.SecretsFilePath;
        Assert.Contains("llmdwg", path);
        Assert.EndsWith("secrets.txt", path);
        Assert.DoesNotContain(AppContext.BaseDirectory, path);
    }

    [Fact]
    public void SetupInstructionsNameBothSources()
    {
        string text = ApiKey.SetupInstructions;
        Assert.Contains(ApiKey.EnvironmentVariable, text);
        Assert.Contains("secrets.txt", text);
    }
}
