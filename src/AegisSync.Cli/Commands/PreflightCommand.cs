namespace AegisSync.Cli.Commands;

// Binds CLI arguments for preflight and translates the result to console output and an exit code.
public static class PreflightCommand
{
    public static Command Build(
        IProfileRepository repo,
        ISyncPlanReader planReader,
        PreflightService preflight,
        string jobRoot)
    {
        var profileOption = new Option<FileInfo>("--profile", [])
        {
            Description = "Profile JSON to preflight.",
            Required = true
        };
        var planOption = new Option<FileInfo?>("--plan", [])
        {
            Description = "Optional plan JSON; when provided, free-space checks use the plan's expected payload."
        };

        var cmd = new Command("preflight",
            "Run preflight on a profile: structural validation + filesystem checks.");
        cmd.Add(profileOption);
        cmd.Add(planOption);

        cmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
        {
            var profilePath = pr.GetRequiredValue(profileOption);
            var planFile = pr.GetValue(planOption);

            var profile = await repo.ReadAsync(profilePath.FullName, ct);
            SyncPlan? plan = null;
            if (planFile is not null)
                plan = await planReader.ReadAsync(planFile.FullName, ct);

            var results = preflight.Run(profile, jobRoot, plan);
            return ProfileCommand.PrintAndReturnExit(results);
        });
        return cmd;
    }
}
