namespace AegisSync.Cli.Commands;

// Binds CLI arguments for verify and translates the result to console output and an exit code.
public static class VerifyCommand
{
    public static Command Build(
        IProfileRepository profileRepository,
        DeepVerificationService verificationService,
        IDeepVerificationMarkdownReportWriter markdownWriter,
        IDeepVerificationJsonReportWriter jsonWriter)
    {
        var profileOption = new Option<FileInfo>("--profile", [])
        {
            Description = "Profile JSON to verify.",
            Required = true
        };
        var modeOption = new Option<string>("--mode", [])
        {
            Description = "Verification mode: deep-all.",
            Required = true
        };
        var outOption = new Option<DirectoryInfo?>("--out", [])
        {
            Description = "Output folder for deep-verification.md and deep-verification.json. Defaults to %ProgramData%\\AegisSync\\DeepVerification\\<runId>."
        };

        var cmd = new Command("verify", "Run an explicit verification audit without modifying either side.");
        cmd.Add(profileOption);
        cmd.Add(modeOption);
        cmd.Add(outOption);

        cmd.SetAction(async (ParseResult pr, CancellationToken ct) =>
        {
            var profileFile = pr.GetRequiredValue(profileOption);
            var mode = pr.GetRequiredValue(modeOption);
            var outDir = pr.GetValue(outOption);

            if (!string.Equals(mode, "deep-all", StringComparison.OrdinalIgnoreCase))
            {
                Console.Error.WriteLine($"Unknown verification mode '{mode}'. Use 'deep-all'.");
                return 1;
            }

            var profile = await profileRepository.ReadAsync(profileFile.FullName, ct);
            var validation = ProfileValidator.Validate(profile);
            foreach (var item in validation)
            {
                var subject = item.Subject is null ? "" : $" [{item.Subject}]";
                Console.WriteLine($"{item.Severity,-7} {item.Code}{subject}: {item.Message}");
            }
            if (validation.Any(v => v.Severity == PreflightSeverity.Error))
                return 1;

            var runId = Guid.NewGuid().ToString("N");
            var outputRoot = outDir?.FullName ?? Path.Combine(DefaultRoot, runId);

            Console.WriteLine("Deep verification is explicit and may be slow: hashing equal-size counterpart files in enabled folder pairs.");
            var report = await verificationService.VerifyAsync(profile, runId, ct);

            Directory.CreateDirectory(outputRoot);
            var markdownPath = Path.Combine(outputRoot, "deep-verification.md");
            var jsonPath = Path.Combine(outputRoot, "deep-verification.json");

            await File.WriteAllTextAsync(markdownPath, markdownWriter.Render(report), ct);
            await File.WriteAllTextAsync(jsonPath, jsonWriter.Render(report), ct);

            Console.WriteLine($"Run id:     {report.RunId}");
            Console.WriteLine($"Pairs:      {report.Summary.PairCount}");
            Console.WriteLine($"Matched:    {report.Summary.Matched}");
            Console.WriteLine($"Problems:   {report.Summary.Problems}");
            Console.WriteLine($"Report MD:  {markdownPath}");
            Console.WriteLine($"Report JSON: {jsonPath}");

            return report.Summary.Problems == 0 ? 0 : 2;
        });

        return cmd;
    }

    private static string DefaultRoot =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "AegisSync",
            "DeepVerification");
}
