using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using LlmDwg.Core.Script;

namespace LlmDwg.Core.Templates
{
    /// <summary>A registered drawing object: its declaration block plus its source.</summary>
    public sealed class Template
    {
        public Template(string id, string path, string source, MetaHeader header)
        {
            Id = id;
            Path = path;
            Source = source;
            Header = header;
        }

        /// <summary>File name without extension — stable, ASCII, and what commands take.</summary>
        public string Id { get; }

        public string Path { get; }

        public string Source { get; }

        public MetaHeader Header { get; }

        /// <summary>Display name from <c>#meta name</c>, falling back to the id.</summary>
        public string DisplayName => Header.Name.Length > 0 ? Header.Name : Id;

        /// <summary>Draw this template at the supplied sizes.</summary>
        public ScriptParseResult Parse(IReadOnlyDictionary<string, double>? parameterOverrides) =>
            ScriptParser.Parse(Source, parameterOverrides);
    }

    /// <summary>
    /// The library of registered drawing objects, loaded from a directory of
    /// <c>.dsl</c> files.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Splitting "which objects do we know how to draw" from "how is each one
    /// drawn" is what lets the model do the cheap half of the job. For a
    /// registered object it never writes geometry: it picks an id from
    /// <see cref="BuildCatalog"/> and returns numbers for the declared
    /// parameters. Only an unfamiliar shape needs a script written from scratch.
    /// </para>
    /// <para>
    /// Templates that fail to load are kept with their errors rather than
    /// dropped, so a broken file shows up in the list instead of quietly
    /// disappearing from it.
    /// </para>
    /// </remarks>
    public sealed class TemplateStore
    {
        public const string Extension = ".dsl";

        private readonly Dictionary<string, Template> _byId;

        private TemplateStore(IReadOnlyList<string> directories, IReadOnlyList<Template> templates,
                              IReadOnlyList<string> loadErrors)
        {
            Directories = directories;
            Templates = templates;
            LoadErrors = loadErrors;
            _byId = templates.ToDictionary(t => t.Id, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>Directories searched, in order. Later ones win on an id clash.</summary>
        public IReadOnlyList<string> Directories { get; }

        /// <summary>Loaded templates, ordered by display name.</summary>
        public IReadOnlyList<Template> Templates { get; }

        /// <summary>Files that could not be read at all.</summary>
        public IReadOnlyList<string> LoadErrors { get; }

        public static TemplateStore Load(string directory) =>
            Load(new[] { directory });

        /// <summary>
        /// Load from several directories, later ones shadowing earlier ones by id.
        /// </summary>
        /// <remarks>
        /// The order is built-in first, user library second, so someone can
        /// adjust a shipped template for their own standards by dropping a file
        /// of the same name into their library — without editing anything an
        /// update would overwrite.
        /// </remarks>
        public static TemplateStore Load(IReadOnlyList<string> directories)
        {
            var byId = new Dictionary<string, Template>(StringComparer.OrdinalIgnoreCase);
            var loadErrors = new List<string>();

            foreach (string directory in directories)
            {
                if (!System.IO.Directory.Exists(directory))
                {
                    continue;
                }

                foreach (string path in System.IO.Directory
                             .GetFiles(directory, "*" + Extension)
                             .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                {
                    try
                    {
                        string source = File.ReadAllText(path);
                        string id = System.IO.Path.GetFileNameWithoutExtension(path);
                        byId[id] = new Template(id, path, source, MetaHeader.Parse(source));
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                    {
                        loadErrors.Add(System.IO.Path.GetFileName(path) + ": " + e.Message);
                    }
                }
            }

            return new TemplateStore(
                directories,
                byId.Values.OrderBy(t => t.DisplayName, StringComparer.CurrentCulture).ToList(),
                loadErrors);
        }

        /// <summary>
        /// Whether an id is usable. It becomes a file name and is typed at the
        /// AutoCAD command line, so it stays ASCII and free of path characters.
        /// </summary>
        public static bool IsValidId(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length > 64)
            {
                return false;
            }

            foreach (char c in id)
            {
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                          (c >= '0' && c <= '9') || c == '-' || c == '_';
                if (!ok)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>Register a template, creating the directory if needed.</summary>
        /// <returns>The path written.</returns>
        /// <exception cref="ArgumentException">The id is not usable as a file name.</exception>
        public static string Save(string directory, string id, string source)
        {
            if (!IsValidId(id))
            {
                throw new ArgumentException(
                    "id는 영문자·숫자·하이픈·밑줄만 쓸 수 있습니다: '" + id + "'", nameof(id));
            }

            System.IO.Directory.CreateDirectory(directory);
            string path = System.IO.Path.Combine(directory, id + Extension);
            File.WriteAllText(path, source, new UTF8Encoding(false));
            return path;
        }

        public Template? Find(string id) =>
            id != null && _byId.TryGetValue(id, out Template? template) ? template : null;

        /// <summary>
        /// A compact description of the whole library, for the model to choose
        /// from.
        /// </summary>
        /// <remarks>
        /// Deliberately excludes the drawing commands. The model only needs to
        /// know that an object exists and which numbers it takes — sending the
        /// bodies would cost tokens on every request and invite the model to
        /// edit geometry it has no reason to touch.
        /// </remarks>
        public string BuildCatalog()
        {
            if (Templates.Count == 0)
            {
                return "(등록된 템플릿 없음)";
            }

            var sb = new StringBuilder();
            foreach (Template template in Templates)
            {
                sb.Append("- id: ").AppendLine(template.Id);
                sb.Append("  name: ").AppendLine(template.DisplayName);

                if (template.Header.Description.Length > 0)
                {
                    sb.Append("  desc: ").AppendLine(template.Header.Description);
                }

                if (template.Header.Tags.Count > 0)
                {
                    sb.Append("  tags: ").AppendLine(string.Join(", ", template.Header.Tags));
                }

                foreach (TemplateParameter p in template.Header.Parameters)
                {
                    sb.Append("  param ").Append(p.Name)
                      .Append(" = ").Append(ScriptParser.FormatNumber(p.DefaultValue));

                    if (p.Description.Length > 0)
                    {
                        sb.Append("   # ").Append(p.Description);
                    }

                    sb.AppendLine();
                }
            }

            return sb.ToString().TrimEnd();
        }
    }
}
