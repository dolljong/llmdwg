using System;

namespace LlmDwg.Core.Script
{
    /// <summary>
    /// A fault in a user- or model-authored script.
    /// </summary>
    /// <remarks>
    /// The message text matters more than it looks: <c>ScriptParser</c> collects
    /// these into <see cref="ScriptDiagnostic"/> entries, and the agent loop
    /// feeds them straight back to the language model as repair instructions.
    /// Wording that names the offending token and restates the correct syntax is
    /// what lets a small model fix its own output. Port of the plain
    /// <c>Error</c>s thrown by esc_dwg's expression.js / script-parser.js —
    /// keep the strings identical when porting.
    /// </remarks>
    public sealed class ScriptError : Exception
    {
        public ScriptError(string message) : base(message) { }
    }

    /// <summary>One parse failure, tied to the 1-based line it occurred on.</summary>
    public sealed class ScriptDiagnostic
    {
        public ScriptDiagnostic(int line, string message)
        {
            Line = line;
            Message = message;
        }

        /// <summary>
        /// 1-based line number within the script, or 0 when the fault belongs to
        /// no particular line — a supplied parameter that the template never
        /// declares, for instance.
        /// </summary>
        public int Line { get; }

        public string Message { get; }

        public override string ToString() =>
            Line > 0 ? $"line {Line}: {Message}" : Message;
    }
}
