using System.Diagnostics;

namespace AegisSync.Cli.Commands;

public static class ScanCommand
{
    public static Command Build(ScanService scanService)
    {
        var folderArg = new Argument<DirectoryInfo>("folder")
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
            var folder = parseResult.GetValue(folderArg)!;
            var outFile = parseResult.GetRequiredValue(outOption);
            var computeHash = parseResult.GetValue(hashOption);

            Console.WriteLine(computeHash
                ? $"Scanning {folder.FullName} (with SHA-256) ..."
                : $"Scanning {folder.FullName} ...");
            var sw = Stopwatch.StartNew();

            await scanService.ScanAsync(
                new ScanRequest(
                    RootPath: folder.FullName,
                    OutputPath: outFile.FullName,
                    ComputeHash: computeHash),
                ct);

            sw.Stop();
            Console.WriteLine($"Done. Manifest written to: {outFile.FullName} ({sw.ElapsedMilliseconds} ms)");
        });

        return command;
    }
}
