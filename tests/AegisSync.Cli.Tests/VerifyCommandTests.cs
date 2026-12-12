using AegisSync.Infrastructure;

namespace AegisSync.Cli.Tests;

// Checks deep verification command arguments, output and outcome.
public sealed class VerifyCommandTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task Verify_DeepAll_WritesReportsAndReturnsTwoWhenProblemsExist()
    {
        var left = _dir.CreateDirectory("left");
        var right = _dir.CreateDirectory("right");
        File.WriteAllText(Path.Combine(left, "same.txt"), "same");
        File.WriteAllText(Path.Combine(right, "same.txt"), "same");
        File.WriteAllText(Path.Combine(left, "different.txt"), "left");
        File.WriteAllText(Path.Combine(right, "different.txt"), "right");

        var profilePath = Path.Combine(_dir.Root, "profile.json");
        await new JsonProfileRepository().WriteAsync(Profile(left, right), profilePath);

        var outDir = Path.Combine(_dir.Root, "verify-out");
        var command = VerifyCommand.Build(
            new JsonProfileRepository(),
            new DeepVerificationService(new FileSystemReader(), new StreamingSha256HashCalculator(), new FixedClock()),
            new MarkdownReportWriter(),
            new JsonReportWriter());

        var originalOut = Console.Out;
        using var output = new StringWriter();
        try
        {
            Console.SetOut(output);

            var exitCode = await command
                .Parse($"--profile \"{profilePath}\" --mode deep-all --out \"{outDir}\"")
                .InvokeAsync();

            Assert.Equal(2, exitCode);
            Assert.True(File.Exists(Path.Combine(outDir, "deep-verification.md")));
            var jsonPath = Path.Combine(outDir, "deep-verification.json");
            Assert.True(File.Exists(jsonPath));
            var json = await File.ReadAllTextAsync(jsonPath);
            Assert.Contains("\"mismatched\": 1", json);
        }
        finally
        {
            Console.SetOut(originalOut);
        }
    }

    [Fact]
    public async Task Verify_UnknownMode_ReturnsOne()
    {
        var left = _dir.CreateDirectory("mode-left");
        var right = _dir.CreateDirectory("mode-right");
        var profilePath = Path.Combine(_dir.Root, "mode-profile.json");
        await new JsonProfileRepository().WriteAsync(Profile(left, right), profilePath);

        var command = VerifyCommand.Build(
            new JsonProfileRepository(),
            new DeepVerificationService(new FileSystemReader(), new StreamingSha256HashCalculator(), new FixedClock()),
            new MarkdownReportWriter(),
            new JsonReportWriter());

        var originalError = Console.Error;
        using var error = new StringWriter();
        try
        {
            Console.SetError(error);

            var exitCode = await command.Parse($"--profile \"{profilePath}\" --mode quick").InvokeAsync();

            Assert.Equal(1, exitCode);
        }
        finally
        {
            Console.SetError(originalError);
        }
    }

    private static SyncProfile Profile(string left, string right) => new()
    {
        Id = "profile-1",
        Name = "Profile 1",
        FolderPairs =
        [
            new FolderPair
            {
                Id = "pair-1",
                DisplayName = "Pair 1",
                LeftPath = left,
                RightPath = right,
                IsEnabled = true
            }
        ]
    };

    // Provides predictable clock values so assertions can depend on stable evidence.
    private sealed class FixedClock : IClock
    {
        public DateTimeOffset UtcNow => new(2026, 5, 26, 12, 0, 0, TimeSpan.Zero);
    }

    // Allocates an isolated filesystem root and disposes the fixture after the test.
    private sealed class TempDirectory : IDisposable
    {
        public string Root { get; } = Path.Combine(
            Path.GetTempPath(),
            "AegisSyncCliTests",
            Path.GetRandomFileName());

        public TempDirectory() => Directory.CreateDirectory(Root);

        public string CreateDirectory(string relativePath)
        {
            var path = Path.Combine(Root, relativePath);
            Directory.CreateDirectory(path);
            return path;
        }

        public void Dispose()
        {
            if (Directory.Exists(Root))
                Directory.Delete(Root, recursive: true);
        }
    }
}
