using System.Collections.Generic;

namespace TextToSpeech.Editor
{
    public enum DiagnosticLevel { Info, Warning, Error }

    public readonly struct VomlDiagnostic
    {
        public readonly DiagnosticLevel Level;
        public readonly string Message;
        public readonly int Line, Column;   // 0 when not tied to a position

        public VomlDiagnostic(DiagnosticLevel level, string message, int line = 0, int column = 0)
        {
            Level = level;
            Message = message;
            Line = line;
            Column = column;
        }

        public static VomlDiagnostic Info(string message) => new(DiagnosticLevel.Info, message);
        public static VomlDiagnostic Warning(string message) => new(DiagnosticLevel.Warning, message);
        public static VomlDiagnostic Error(string message, int line = 0, int column = 0) => new(DiagnosticLevel.Error, message, line, column);

        public override string ToString() =>
            Line > 0 ? $"{Level}: {Message} (line {Line}, column {Column})" : $"{Level}: {Message}";
    }

    public static class VomlDiagnosticExtensions
    {
        public static bool HasErrors(this IEnumerable<VomlDiagnostic> diagnostics)
        {
            foreach (var d in diagnostics)
                if (d.Level == DiagnosticLevel.Error) return true;
            return false;
        }
    }
}
