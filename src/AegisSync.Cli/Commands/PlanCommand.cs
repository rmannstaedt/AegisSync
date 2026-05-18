namespace AegisSync.Cli.Commands;

public static class PlanCommand
{
    public static Command Build(
        IManifestReader manifestReader,
        ISyncPlanWriter planWriter,
        IClock clock)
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
            Description = "Sync mode: oneway-lr | verify-only.",
            Required = true
        };
        var compareOption = new Option<string>("--compare", [])
        {
            Description = "Compare mode: fast (default) | checksum.",
            DefaultValueFactory = _ => "fast"
        };
        var outOption = new Option<FileInfo>("--out", [])
        {
            Description = "Output plan file (.json).",
            Required = true
        };

        var command = new Command("plan", "Generate a sync plan from two manifests.");
        command.Add(leftOption);
        command.Add(rightOption);
        command.Add(modeOption);
        command.Add(compareOption);
        command.Add(outOption);

        command.SetAction(async (ParseResult parseResult, CancellationToken ct) =>
        {
            var left = parseResult.GetRequiredValue(leftOption);
            var right = parseResult.GetRequiredValue(rightOption);
            var modeText = parseResult.GetRequiredValue(modeOption);
            var compareText = parseResult.GetRequiredValue(compareOption);
            var outFile = parseResult.GetRequiredValue(outOption);

            var syncMode = ParseSyncMode(modeText);
            if (syncMode is null)
            {
                Console.Error.WriteLine($"Unknown sync mode '{modeText}'. Use 'oneway-lr' or 'verify-only'.");
                return 1;
            }
            var compareMode = ParseCompareMode(compareText);
            if (compareMode is null)
            {
                Console.Error.WriteLine($"Unknown compare mode '{compareText}'. Use 'fast' or 'checksum'.");
                return 1;
            }

            var leftDoc = await manifestReader.ReadAsync(left.FullName, ct);
            var rightDoc = await manifestReader.ReadAsync(right.FullName, ct);

            DiffResult diff;
            try
            {
                diff = compareMode == CompareMode.Fast
                    ? new FastComparer().Compare(leftDoc.Entries, rightDoc.Entries)
                    : new ChecksumComparer().Compare(leftDoc.Entries, rightDoc.Entries);
            }
            catch (InvalidOperationException ex)
            {
                Console.Error.WriteLine($"Compare failed: {ex.Message}");
                return 2;
            }

            var plan = new OneWayLeftToRightPlanGenerator(clock).Generate(
                diff,
                syncMode.Value,
                leftRoot: leftDoc.Header.RootPath,
                rightRoot: rightDoc.Header.RootPath);

            await planWriter.WriteAsync(plan, outFile.FullName, ct);

            Console.WriteLine($"Sync mode:    {plan.SyncMode}");
            Console.WriteLine($"Compare mode: {plan.CompareMode}");
            Console.WriteLine($"Actions:      {plan.Actions.Count}");
            foreach (var grouping in plan.Actions.GroupBy(a => a.Type))
            {
                Console.WriteLine($"  {grouping.Key,-15} {grouping.Count()}");
            }
            Console.WriteLine($"Plan written: {outFile.FullName}");
            return 0;
        });

        return command;
    }

    private static SyncMode? ParseSyncMode(string text) => text.ToLowerInvariant() switch
    {
        "oneway-lr" => SyncMode.OneWayLeftToRight,
        "verify-only" => SyncMode.VerifyOnly,
        _ => null
    };

    private static CompareMode? ParseCompareMode(string text) => text.ToLowerInvariant() switch
    {
        "fast" => CompareMode.Fast,
        "checksum" => CompareMode.Checksum,
        _ => null
    };
}
