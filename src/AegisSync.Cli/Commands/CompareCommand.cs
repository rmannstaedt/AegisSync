using System.Text.Json;

namespace AegisSync.Cli.Commands;

// Binds CLI arguments for compare and translates the result to console output and an exit code.
public static class CompareCommand
{
    public static Command Build(IManifestReader manifestReader)
    {
        var leftOption = new Option<FileInfo>("--left", [])
        {
            Description = "Left manifest file (.jsonl).",
            Required = true
        };
        var rightOption = new Option<FileInfo>("--right", [])
        {
            Description = "Right manifest file (.jsonl).",
            Required = true
        };
        var modeOption = new Option<string>("--mode", [])
        {
            Description = "Compare mode: fast | checksum.",
            Required = true
        };
        var outOption = new Option<FileInfo?>("--out", [])
        {
            Description = "Optional path to write the diff as JSON."
        };

        var command = new Command("compare", "Compare two manifests and print a structured diff.");
        command.Add(leftOption);
        command.Add(rightOption);
        command.Add(modeOption);
        command.Add(outOption);

        command.SetAction(async (ParseResult parseResult, CancellationToken ct) =>
        {
            var left = parseResult.GetRequiredValue(leftOption);
            var right = parseResult.GetRequiredValue(rightOption);
            var modeText = parseResult.GetRequiredValue(modeOption);
            var outFile = parseResult.GetValue(outOption);

            var compareMode = ParseCompareMode(modeText);
            if (compareMode is null)
            {
                Console.Error.WriteLine($"Unknown compare mode '{modeText}'. Use 'fast' or 'checksum'.");
                return 1;
            }

            DiffResult diff;
            try
            {
                var leftDoc = await manifestReader.ReadAsync(left.FullName, ct);
                var rightDoc = await manifestReader.ReadAsync(right.FullName, ct);
                diff = ManifestComparison.Compare(leftDoc, rightDoc, compareMode.Value);
            }
            catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or IOException
                or UnauthorizedAccessException or NotSupportedException)
            {
                Console.Error.WriteLine($"Compare failed: {ex.Message}");
                return 2;
            }

            Console.WriteLine($"Compare mode:   {diff.CompareMode}");
            Console.WriteLine($"Same:           {diff.CountBy(DiffKind.Same)}");
            Console.WriteLine($"OnlyInLeft:     {diff.CountBy(DiffKind.OnlyInLeft)}");
            Console.WriteLine($"OnlyInRight:    {diff.CountBy(DiffKind.OnlyInRight)}");
            Console.WriteLine($"Different:      {diff.CountBy(DiffKind.Different)}");
            Console.WriteLine($"Unstable:       {diff.CountBy(DiffKind.Unstable)}");
            Console.WriteLine($"NameConflict:   {diff.CountBy(DiffKind.NameConflict)}");

            foreach (var entry in diff.Entries.Where(e => e.Kind != DiffKind.Same))
            {
                Console.WriteLine($"  {entry.Kind,-12} {entry.RelativePath.Value}");
            }

            if (outFile is not null)
            {
                await WriteDiffJsonAsync(diff, outFile.FullName, ct);
                Console.WriteLine($"Diff written to: {outFile.FullName}");
            }

            return 0;
        });

        return command;
    }

    private static CompareMode? ParseCompareMode(string text) => text.ToLowerInvariant() switch
    {
        "fast" => CompareMode.Fast,
        "checksum" => CompareMode.Checksum,
        _ => null
    };

    private static async Task WriteDiffJsonAsync(DiffResult diff, string outputPath, CancellationToken ct)
    {
        var dto = new
        {
            schemaVersion = "1",
            compareMode = diff.CompareMode.ToString(),
            entries = diff.Entries.Select(e => new
            {
                relativePath = e.RelativePath.Value,
                kind = e.Kind.ToString(),
                left = e.Left is null ? null : new
                {
                    sizeBytes = e.Left.SizeBytes,
                    lastModifiedUtc = e.Left.LastModifiedUtc,
                    checksum = e.Left.Checksum,
                    checksumAlgorithm = e.Left.ChecksumAlgorithm,
                    status = e.Left.Status.ToString()
                },
                right = e.Right is null ? null : new
                {
                    sizeBytes = e.Right.SizeBytes,
                    lastModifiedUtc = e.Right.LastModifiedUtc,
                    checksum = e.Right.Checksum,
                    checksumAlgorithm = e.Right.ChecksumAlgorithm,
                    status = e.Right.Status.ToString()
                }
            }).ToArray()
        };

        await using var stream = new FileStream(
            outputPath, FileMode.Create, FileAccess.Write, FileShare.None,
            bufferSize: 4096, useAsync: true);
        await JsonSerializer.SerializeAsync(stream, dto, new JsonSerializerOptions { WriteIndented = true }, ct);
    }
}
