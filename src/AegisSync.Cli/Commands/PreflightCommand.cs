namespace AegisSync.Cli.Commands;

public static class PreflightCommand
{
    public static Command Build(IProfileRepository repo, PreflightService preflight, string jobRoot)
    {
        var profileOption = new Option<FileInfo>("--profile", [])
        {
            Description = "Profile JSON to preflight.",
            Required = true
        };

        var cmd = new Command("preflight",
            "Run preflight on a profile: structural validation + filesystem checks.");
        cmd.Add(profileOption);

        cmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
        {
            var path = pr.GetRequiredValue(profileOption);
            var profile = await repo.ReadAsync(path.FullName, ct);
            var results = preflight.Run(profile, jobRoot);
            return ProfileCommand.PrintAndReturnExit(results);
        });
        return cmd;
    }
}
