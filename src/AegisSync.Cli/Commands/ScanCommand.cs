using System.Diagnostics;

namespace AegisSync.Cli.Commands;

// Binds CLI arguments for scan and translates the result to console output and an exit code.
public static class ScanCommand
{
    public static Command Build(ScanService scanService)
    {
        // Folder is taken as a string (not DirectoryInfo) so we can normalise drive-letter
        // inputs BEFORE DirectoryInfo resolves them against the per-drive current directory.
        var folderArg = new Argument<string>("folder")
        {
            Description = "Directory to scan."
        };

        var outOption = new Option<FileInfo>("--out", [])
        {
            Description = "Output manifest file path (.jsonl).",
            Required = true
        };

        var hashOption = new Option<bool>("--hash", [])
        {
            Description = "Compute SHA-256 for each file."
        };

        var command = new Command("scan", "Scan a folder and write a metadata manifest.");
        command.Add(folderArg);
        command.Add(outOption);
        command.Add(hashOption);

        command.SetAction(async (ParseResult parseResult, CancellationToken ct) =>
        {
            var folderInput = parseResult.GetRequiredValue(folderArg);
            string folderPath;
            try
            {
                folderPath = DirectoryPathInput.Normalize(folderInput);
            }
            catch (ArgumentException ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 1;
            }

            var outFile = parseResult.GetRequiredValue(outOption);
            var computeHash = parseResult.GetValue(hashOption);

            var folder = new DirectoryInfo(folderPath);
            Console.WriteLine(computeHash
                ? $"Scanning {folder.FullName} (with SHA-256) ..."
                : $"Scanning {folder.FullName} ...");
            var sw = Stopwatch.StartNew();

            var summary = await scanService.ScanAsync(
                new ScanRequest(
                    RootPath: folder.FullName,
                    OutputPath: outFile.FullName,
                    ComputeHash: computeHash),
                ct);

            sw.Stop();
            ct.ThrowIfCancellationRequested();
            var counts = $"{summary.FileCount} files, {summary.TotalBytes} bytes, {summary.ErrorCount} errors";
            if (summary.ErrorCount != 0)
            {
                Console.Error.WriteLine($"Scan incomplete. {counts}. Diagnostic manifest written to {outFile.FullName}.");
                return 2;
            }
            Console.WriteLine($"Done. {counts}. Manifest written to {outFile.FullName} ({sw.ElapsedMilliseconds} ms).");
            return 0;
        });

        return command;
    }
}
