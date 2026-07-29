using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace LlmDwg.Llm
{
    /// <summary>A model the user can pick.</summary>
    public sealed class ModelChoice
    {
        public ModelChoice(string id, string label)
        {
            Id = id;
            Label = label;
        }

        /// <summary>OpenRouter model id, e.g. <c>deepseek/deepseek-v4-flash</c>.</summary>
        public string Id { get; }

        public string Label { get; }
    }

    /// <summary>
    /// Which models the add-in offers, and which one it uses.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The default is carried over from esc_dwg, chosen on cost: $0.14/M in and
    /// $0.28/M out on OpenRouter — the same base rate DeepSeek charges directly.
    /// For requests the size this app makes (~1,200 prompt + ~350 output tokens)
    /// that is roughly $0.27 per 1,000 requests. Routing to a registered
    /// template is cheaper still, being one short reply instead of a script.
    /// </para>
    /// <para>
    /// The list is overridable from <c>%APPDATA%\llmdwg\models.txt</c>, one
    /// <c>id | label</c> per line, so trying a different model does not need a
    /// rebuild. The selected model is a plain setting rather than a rebuild for
    /// the same reason.
    /// </para>
    /// </remarks>
    public static class ModelCatalog
    {
        public const string DefaultModelId = "deepseek/deepseek-v4-flash";

        private static readonly ModelChoice[] BuiltIn =
        {
            new ModelChoice(DefaultModelId, "DeepSeek V4 Flash (기본)"),
            new ModelChoice("deepseek/deepseek-v4", "DeepSeek V4"),
            new ModelChoice("anthropic/claude-sonnet-5", "Claude Sonnet 5"),
            new ModelChoice("openai/gpt-5-mini", "GPT-5 mini"),
        };

        /// <summary><c>%APPDATA%\llmdwg\models.txt</c>.</summary>
        public static string OverrideFilePath =>
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "llmdwg",
                "models.txt");

        /// <summary><c>%APPDATA%\llmdwg\model.txt</c> — the currently selected id.</summary>
        public static string SelectedFilePath =>
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "llmdwg",
                "model.txt");

        public static IReadOnlyList<ModelChoice> Available()
        {
            IReadOnlyList<ModelChoice> fromFile = ReadOverrides();
            return fromFile.Count > 0 ? fromFile : BuiltIn;
        }

        /// <summary>The model to use: the saved selection if it is still offered, else the default.</summary>
        public static string SelectedModelId()
        {
            string? saved = ReadLine(SelectedFilePath);
            if (saved != null && Available().Any(m =>
                    string.Equals(m.Id, saved, StringComparison.OrdinalIgnoreCase)))
            {
                return saved;
            }

            return Available().FirstOrDefault()?.Id ?? DefaultModelId;
        }

        public static void Select(string modelId)
        {
            string path = SelectedFilePath;
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, modelId);
        }

        private static IReadOnlyList<ModelChoice> ReadOverrides()
        {
            var choices = new List<ModelChoice>();
            try
            {
                if (!File.Exists(OverrideFilePath))
                {
                    return choices;
                }

                foreach (string raw in File.ReadAllLines(OverrideFilePath))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line[0] == '#')
                    {
                        continue;
                    }

                    string[] parts = line.Split(new[] { '|' }, 2);
                    string id = parts[0].Trim();
                    if (id.Length == 0)
                    {
                        continue;
                    }

                    choices.Add(new ModelChoice(id, parts.Length > 1 ? parts[1].Trim() : id));
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // An unreadable override file is the same as none.
                return new List<ModelChoice>();
            }

            return choices;
        }

        private static string? ReadLine(string path)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return null;
                }

                foreach (string raw in File.ReadAllLines(path))
                {
                    string line = raw.Trim();
                    if (line.Length > 0 && line[0] != '#')
                    {
                        return line;
                    }
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return null;
            }

            return null;
        }
    }
}
