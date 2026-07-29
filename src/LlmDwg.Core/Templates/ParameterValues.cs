using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace LlmDwg.Core.Templates
{
    /// <summary>Reads a <c>NAME=VALUE</c> list of template parameter values.</summary>
    /// <remarks>
    /// The wire format between "what the user or model asked for" and
    /// <see cref="Script.ScriptParser.Parse(string, IReadOnlyDictionary{string, double})"/>.
    /// Kept here rather than in the command layer so the AutoCAD prompt, the
    /// palette and the model path all read values the same way — and so the
    /// rules are testable without AutoCAD.
    /// </remarks>
    public static class ParameterValues
    {
        private static readonly Regex Assignment = new Regex(
            @"^([A-Za-z_][A-Za-z0-9_]*)\s*=\s*(.+)$", RegexOptions.CultureInvariant);

        private static readonly char[] Separators = { ' ', '\t', ',', ';' };

        /// <summary>
        /// Parse <c>"B=2500 H=2200"</c>. Commas, semicolons and whitespace all
        /// separate; an empty string yields no values and no errors.
        /// </summary>
        public static IReadOnlyDictionary<string, double> Parse(string text, out IReadOnlyList<string> errors)
        {
            var values = new Dictionary<string, double>(StringComparer.Ordinal);
            var problems = new List<string>();

            foreach (string token in (text ?? string.Empty)
                         .Split(Separators, StringSplitOptions.RemoveEmptyEntries))
            {
                Match m = Assignment.Match(token);
                if (!m.Success)
                {
                    problems.Add("'" + token + "' 은(는) 이름=값 형식이 아닙니다");
                    continue;
                }

                string name = m.Groups[1].Value;
                string raw = m.Groups[2].Value.Trim();

                if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture,
                        out double value) || double.IsNaN(value) || double.IsInfinity(value))
                {
                    problems.Add("'" + name + "' 의 값 '" + raw + "' 을(를) 숫자로 읽을 수 없습니다");
                    continue;
                }

                if (values.ContainsKey(name))
                {
                    problems.Add("'" + name + "' 이(가) 중복 지정되었습니다");
                    continue;
                }

                values[name] = value;
            }

            errors = problems;
            return values;
        }
    }
}
