using System.Text;

namespace AegisSync.Service.Logging;

// Records console diagnostics alongside the process's normal console output.
public static class ConsoleFileLogBridge
{
    private static int _installed;

    public static void Install(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (Interlocked.Exchange(ref _installed, 1) != 0)
            return;

        Console.SetOut(TextWriter.Synchronized(new TeeTextWriter(Console.Out, path, isError: false)));
        Console.SetError(TextWriter.Synchronized(new TeeTextWriter(Console.Error, path, isError: true)));
    }

    // Duplicates console messages into the process diagnostic log.
    private sealed class TeeTextWriter(TextWriter inner, string path, bool isError) : TextWriter
    {
        public override Encoding Encoding => inner.Encoding;

        public override void Write(string? value)
        {
            inner.Write(value);
            if (!string.IsNullOrEmpty(value))
                DiagnosticLogFile.Append(path, Format(value));
        }

        public override void WriteLine(string? value)
        {
            inner.WriteLine(value);
            DiagnosticLogFile.Append(path, Format((value ?? "") + Environment.NewLine));
        }

        public override void Write(char value)
        {
            inner.Write(value);
            if (value == '\n')
                DiagnosticLogFile.Append(path, Format(Environment.NewLine));
        }

        private string Format(string value) =>
            $"{DateTimeOffset.Now:O} [{(isError ? "stderr" : "stdout")}] {value}";
    }
}
