namespace AegisSync.Cli.Commands;

// Binds CLI arguments for inspect file and translates the result to console output and an exit code.
public static class InspectFileCommand
{
    public static Command Build(IHashCalculator hashCalculator)
    {
        var pathArg = new Argument<FileInfo>("path")
        {
            Description = "File to inspect."
        };

        var command = new Command("inspect-file",
            "Inspect a single file: absolute path, size, modified UTC, SHA-256.");
        command.Add(pathArg);

        command.SetAction(async (ParseResult parseResult, CancellationToken ct) =>
        {
            var file = parseResult.GetValue(pathArg)!;

            if (!file.Exists)
            {
                Console.Error.WriteLine($"File not found: {file.FullName}");
                return 1;
            }

            file.Refresh();
            var outcome = await hashCalculator.ComputeAsync(file.FullName, ct);

            Console.WriteLine($"Path:        {file.FullName}");
            Console.WriteLine($"Size:        {file.Length} bytes");
            Console.WriteLine($"ModifiedUtc: {file.LastWriteTimeUtc:O}");
            Console.WriteLine($"Algorithm:   {outcome.AlgorithmName}");
            Console.WriteLine($"Status:      {outcome.Status}");
            Console.WriteLine($"SHA-256:     {outcome.Hash ?? "(unstable — file changed during read)"}");
            return 0;
        });

        return command;
    }
}
