namespace AegisSync.Cli.Commands;

// Binds CLI arguments for profile and translates the result to console output and an exit code.
public static class ProfileCommand
{
    public static Command Build(IProfileRepository repo)
    {
        var command = new Command("profile", "Profile create/show/validate.");
        command.Add(BuildNew(repo));
        command.Add(BuildShow(repo));
        command.Add(BuildValidate(repo));
        return command;
    }

    private static Command BuildNew(IProfileRepository repo)
    {
        var outOption = new Option<FileInfo>("--out", [])
        {
            Description = "Output profile JSON path.",
            Required = true
        };
        var idOption = new Option<string>("--id", [])
        {
            Description = "Profile id.",
            DefaultValueFactory = _ => "default"
        };
        var nameOption = new Option<string>("--name", [])
        {
            Description = "Profile display name.",
            DefaultValueFactory = _ => "Default profile"
        };
        var leftOption = new Option<string>("--left", [])
        {
            Description = "Left root path for an initial folder pair."
        };
        var rightOption = new Option<string>("--right", [])
        {
            Description = "Right root path for an initial folder pair."
        };

        var cmd = new Command("new", "Create a new profile JSON file.");
        cmd.Add(outOption);
        cmd.Add(idOption);
        cmd.Add(nameOption);
        cmd.Add(leftOption);
        cmd.Add(rightOption);

        cmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
        {
            var outFile = pr.GetRequiredValue(outOption);
            var id = pr.GetRequiredValue(idOption);
            var name = pr.GetRequiredValue(nameOption);
            var left = pr.GetValue(leftOption);
            var right = pr.GetValue(rightOption);

            var pairs = new List<FolderPair>();
            if (!string.IsNullOrWhiteSpace(left) && !string.IsNullOrWhiteSpace(right))
            {
                string leftPath, rightPath;
                try
                {
                    leftPath = DirectoryPathInput.Normalize(left!);
                    rightPath = DirectoryPathInput.Normalize(right!);
                }
                catch (ArgumentException ex)
                {
                    Console.Error.WriteLine(ex.Message);
                    return 1;
                }
                pairs.Add(new FolderPair
                {
                    Id = "pair-1",
                    DisplayName = "Pair 1",
                    LeftPath = leftPath,
                    RightPath = rightPath,
                    SyncMode = SyncMode.OneWayLeftToRight,
                    CompareMode = CompareMode.Checksum,
                    VerificationMode = VerificationMode.ModifiedAndNewFilesOnly
                });
            }

            var profile = new SyncProfile { Id = id, Name = name, FolderPairs = pairs };
            await repo.WriteAsync(profile, outFile.FullName, ct);
            Console.WriteLine($"Profile written: {outFile.FullName}");
            return 0;
        });
        return cmd;
    }

    private static Command BuildShow(IProfileRepository repo)
    {
        var profileOption = new Option<FileInfo>("--profile", [])
        {
            Description = "Profile JSON to show.",
            Required = true
        };

        var cmd = new Command("show", "Print a profile to the console.");
        cmd.Add(profileOption);

        cmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
        {
            var path = pr.GetRequiredValue(profileOption);
            var profile = await repo.ReadAsync(path.FullName, ct);
            Console.WriteLine($"Id:   {profile.Id}");
            Console.WriteLine($"Name: {profile.Name}");
            Console.WriteLine($"FolderPairs ({profile.FolderPairs.Count}):");
            foreach (var p in profile.FolderPairs)
            {
                Console.WriteLine($"  - {p.Id} ({(p.IsEnabled ? "enabled" : "disabled")})");
                Console.WriteLine($"      Left:  {p.LeftPath}");
                Console.WriteLine($"      Right: {p.RightPath}");
                Console.WriteLine($"      Mode:  {p.SyncMode} | Compare={p.CompareMode}");
            }
            return 0;
        });
        return cmd;
    }

    private static Command BuildValidate(IProfileRepository repo)
    {
        var profileOption = new Option<FileInfo>("--profile", [])
        {
            Description = "Profile JSON to validate.",
            Required = true
        };

        var cmd = new Command("validate", "Validate a profile (structural checks; no filesystem I/O).");
        cmd.Add(profileOption);

        cmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
        {
            var path = pr.GetRequiredValue(profileOption);
            var profile = await repo.ReadAsync(path.FullName, ct);
            var results = ProfileValidator.Validate(profile);
            return PrintAndReturnExit(results);
        });
        return cmd;
    }

    internal static int PrintAndReturnExit(IReadOnlyList<PreflightCheckResult> results)
    {
        var hasErrors = results.Any(r => r.Severity == PreflightSeverity.Error);
        if (results.Count == 0)
        {
            Console.WriteLine("(no issues)");
            return 0;
        }
        foreach (var r in results.OrderByDescending(x => x.Severity))
        {
            var subj = r.Subject is null ? "" : $" [{r.Subject}]";
            Console.WriteLine($"{r.Severity,-7} {r.Code}{subj}: {r.Message}");
        }
        return hasErrors ? 1 : 0;
    }
}
