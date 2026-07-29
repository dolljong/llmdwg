using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace LlmDwg.Core.Script
{
    /// <summary>One declared input of a template.</summary>
    public sealed class TemplateParameter
    {
        public TemplateParameter(string name, double defaultValue, string description, int line)
        {
            Name = name;
            DefaultValue = defaultValue;
            Description = description;
            Line = line;
        }

        public string Name { get; }

        public double DefaultValue { get; }

        /// <summary>Human wording shown in the UI and given to the model. May be empty.</summary>
        public string Description { get; }

        /// <summary>1-based line the declaration sits on.</summary>
        public int Line { get; }

        public override string ToString() =>
            Description.Length == 0
                ? Name + " = " + ScriptParser.FormatNumber(DefaultValue)
                : Name + " = " + ScriptParser.FormatNumber(DefaultValue) + " : " + Description;
    }

    /// <summary>
    /// The declaration block at the top of a template script.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is what makes "reuse a registered object, change only its
    /// dimensions" a safe operation. A template declares its inputs up front:
    /// </para>
    /// <code>
    /// #meta name: 박스암거 (헌치 포함)
    /// #meta tags: 암거, 박스암거, culvert
    /// #param B  = 2000 : 내폭
    /// #param Tw = 350  : 측벽 두께
    /// </code>
    /// <para>
    /// Applying a new size then means binding <c>B</c> to a different number —
    /// not editing the drawing commands. The body is never touched, so a
    /// registered template cannot be broken by getting its dimensions wrong;
    /// the worst case is a valid drawing at the wrong size.
    /// </para>
    /// <para>
    /// Every directive begins with <c>#</c>, which the body grammar already
    /// treats as a comment. A template is therefore still an ordinary script,
    /// and scripts written before this existed keep parsing unchanged.
    /// </para>
    /// <para>
    /// Defaults are plain numbers, deliberately. Allowing <c>#param R = B/2</c>
    /// would mean a default computed from a value the caller may be about to
    /// override — R would silently keep the size it had before B changed.
    /// Derived quantities belong in the body, where they are recomputed every
    /// time.
    /// </para>
    /// </remarks>
    public sealed class MetaHeader
    {
        private static readonly Regex MetaLine = new Regex(
            @"^#\s*meta\s+([A-Za-z_][A-Za-z0-9_]*)\s*:\s*(.*)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex ParamLine = new Regex(
            @"^#\s*param\s+([A-Za-z_][A-Za-z0-9_]*)\s*=\s*([^:]+?)\s*(?::\s*(.*))?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private MetaHeader(
            string name,
            string description,
            IReadOnlyList<string> tags,
            IReadOnlyList<TemplateParameter> parameters,
            IReadOnlyList<ScriptDiagnostic> errors)
        {
            Name = name;
            Description = description;
            Tags = tags;
            Parameters = parameters;
            Errors = errors;
        }

        /// <summary>Display name. Empty when the script declares none.</summary>
        public string Name { get; }

        public string Description { get; }

        /// <summary>Search terms, for matching a request to a registered template.</summary>
        public IReadOnlyList<string> Tags { get; }

        /// <summary>Declared inputs, in declaration order.</summary>
        public IReadOnlyList<TemplateParameter> Parameters { get; }

        public IReadOnlyList<ScriptDiagnostic> Errors { get; }

        /// <summary>True when the script declares anything at all — i.e. is a template.</summary>
        public bool IsTemplate => Name.Length > 0 || Parameters.Count > 0;

        public static MetaHeader Parse(string script)
        {
            string name = string.Empty;
            string description = string.Empty;
            var tags = new List<string>();
            var parameters = new List<TemplateParameter>();
            var errors = new List<ScriptDiagnostic>();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            string[] lines = (script ?? string.Empty).Replace("\r\n", "\n").Split('\n');

            for (int i = 0; i < lines.Length; i++)
            {
                int lineNo = i + 1;
                string line = lines[i].Trim();
                if (line.Length == 0 || line[0] != '#')
                {
                    continue;
                }

                Match meta = MetaLine.Match(line);
                if (meta.Success)
                {
                    string key = meta.Groups[1].Value.ToLowerInvariant();
                    string value = meta.Groups[2].Value.Trim();

                    switch (key)
                    {
                        case "name":
                            name = value;
                            break;
                        case "desc":
                        case "description":
                            description = value;
                            break;
                        case "tags":
                            foreach (string tag in value.Split(','))
                            {
                                string trimmed = tag.Trim();
                                if (trimmed.Length > 0)
                                {
                                    tags.Add(trimmed);
                                }
                            }

                            break;
                        default:
                            errors.Add(new ScriptDiagnostic(lineNo,
                                "unknown #meta key '" + meta.Groups[1].Value +
                                "'. known keys: name, desc, tags"));
                            break;
                    }

                    continue;
                }

                Match param = ParamLine.Match(line);
                if (param.Success)
                {
                    string paramName = param.Groups[1].Value;
                    string rawDefault = param.Groups[2].Value.Trim();
                    string paramDescription = param.Groups[3].Success
                        ? param.Groups[3].Value.Trim()
                        : string.Empty;

                    if (!seen.Add(paramName))
                    {
                        errors.Add(new ScriptDiagnostic(lineNo,
                            "duplicate #param '" + paramName + "'"));
                        continue;
                    }

                    if (!double.TryParse(rawDefault, NumberStyles.Float, CultureInfo.InvariantCulture,
                            out double value) || double.IsNaN(value) || double.IsInfinity(value))
                    {
                        errors.Add(new ScriptDiagnostic(lineNo,
                            "#param " + paramName + " default must be a plain number, got '" +
                            rawDefault + "'"));
                        continue;
                    }

                    parameters.Add(new TemplateParameter(paramName, value, paramDescription, lineNo));
                    continue;
                }

                // A line starting with #meta or #param that matched neither is a
                // typo in a directive, not an ordinary comment — say so rather
                // than silently ignoring a parameter the author thinks exists.
                if (line.StartsWith("#meta", StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add(new ScriptDiagnostic(lineNo, "#meta syntax: #meta <key>: <value>"));
                }
                else if (line.StartsWith("#param", StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add(new ScriptDiagnostic(lineNo,
                        "#param syntax: #param <NAME> = <number> : <description>"));
                }
            }

            return new MetaHeader(name, description, tags, parameters, errors);
        }

        /// <summary>Look up a declared parameter by name, or null.</summary>
        public TemplateParameter? Find(string parameterName)
        {
            foreach (TemplateParameter p in Parameters)
            {
                if (string.Equals(p.Name, parameterName, StringComparison.Ordinal))
                {
                    return p;
                }
            }

            return null;
        }

        /// <summary>Parameter names in declaration order, for diagnostics and prompts.</summary>
        public string ParameterNameList()
        {
            var names = new List<string>(Parameters.Count);
            foreach (TemplateParameter p in Parameters)
            {
                names.Add(p.Name);
            }

            return string.Join(", ", names);
        }
    }
}
