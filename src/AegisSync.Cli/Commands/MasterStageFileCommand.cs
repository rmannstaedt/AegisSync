namespace AegisSync.Cli.Commands;

public static class MasterStageFileCommand
{
    public static Command Build(
        Func<IReadyMarkerTrustService, MasterStagingService> stagingFactory,
        string roleLabel = "Master role")
    {
        var trustOptions = new ReadyMarkerTrustCommandOptions();
        var sourceOption = new Option<FileInfo>("--source", [])
        {
            Description = "Source file path.",
            Required = true
        };
        var destOption = new Option<string>("--dest", [])
        {
            Description = "Final destination path on the endpoint volume.",
            Required = true
        };
        var jobsOption = new Option<string>("--endpoint-jobs", [])
        {
            Description = "Path to the endpoint AegisSyncJobs folder.",
            Required = true
        };
        var sourceRootOption = new Option<string?>("--source-root", [])
        {
            Description = "Optional source-root path. When given, the marker's relativePath is " +
                          "derived as <source> relative to <source-root> (preserves subdirectory structure)."
        };
        var overwriteOption = new Option<bool>("--overwrite", [])
        {
            Description = "Allow finalization to overwrite an existing destination."
        };
        var runIdOption = new Option<string?>("--run-id", [])
        {
            Description = "Optional run id; defaults to a new GUID."
        };
        var actionIdOption = new Option<string?>("--action-id", [])
        {
            Description = "Optional action id; defaults to 'act-0001'."
        };

        var cmd = new Command("stage-file",
            $"{roleLabel}: stage a single source file and write its ready marker.");
        cmd.Add(sourceOption);
        cmd.Add(destOption);
        cmd.Add(jobsOption);
        cmd.Add(sourceRootOption);
        cmd.Add(overwriteOption);
        cmd.Add(runIdOption);
        cmd.Add(actionIdOption);
        trustOptions.AddTo(cmd);

        cmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
        {
            var source = pr.GetRequiredValue(sourceOption);
            var dest = pr.GetRequiredValue(destOption);
            var jobs = pr.GetRequiredValue(jobsOption);
            var sourceRoot = pr.GetValue(sourceRootOption);
            var overwrite = pr.GetValue(overwriteOption);
            var runId = pr.GetValue(runIdOption);
            var actionId = pr.GetValue(actionIdOption);

            if (!source.Exists)
            {
                Console.Error.WriteLine($"Source file not found: {source.FullName}");
                return 1;
            }

            try { jobs = DirectoryPathInput.Normalize(jobs); }
            catch (ArgumentException ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 1;
            }

            RelativeFilePath? relative = null;
            if (!string.IsNullOrWhiteSpace(sourceRoot))
            {
                try
                {
                    sourceRoot = DirectoryPathInput.Normalize(sourceRoot);
                    var rel = System.IO.Path.GetRelativePath(sourceRoot, source.FullName);
                    relative = RelativeFilePath.Parse(rel);
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"Cannot derive relative path from --source-root: {ex.Message}");
                    return 1;
                }
            }

            IReadyMarkerTrustService trust;
            try { trust = trustOptions.CreateRequired(pr); }
            catch (InvalidOperationException ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 1;
            }

            var staging = stagingFactory(trust);
            var outcome = await staging.StageFileAsync(
                source.FullName,
                dest,
                jobs,
                relativePath: relative,
                runId: runId,
                actionId: actionId,
                finalizationMode: overwrite ? FinalizationMode.Overwrite : FinalizationMode.CreateNew,
                cancellationToken: ct);

            Console.WriteLine($"Run id:      {outcome.Marker.RunId}");
            Console.WriteLine($"Action id:   {outcome.Marker.ActionId}");
            Console.WriteLine($"Relative:    {outcome.Marker.RelativePath.Value}");
            Console.WriteLine($"Staged at:   {outcome.StagedPayloadPath}");
            Console.WriteLine($"Marker:      {outcome.MarkerPath}");
            Console.WriteLine($"Bytes:       {outcome.Marker.ExpectedSizeBytes}");
            Console.WriteLine($"SHA-256:     {outcome.Marker.ExpectedChecksum}");
            return 0;
        });
        return cmd;
    }
}
