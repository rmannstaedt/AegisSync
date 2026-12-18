using System.Runtime.CompilerServices;
using AegisSync.Infrastructure;

namespace AegisSync.Cli.Tests;

// Exercise real CLI parsing and JSONL output without depending on machine-specific ACLs.
public sealed class ScanCommandTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("AegisScan-");
    public void Dispose() => _root.Delete(recursive: true);

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    public async Task ScanReportsExactlyWhatItWrote(int files, bool denied)
    {
        var path = Path.Combine(_root.FullName, "inventory.jsonl");
        var command = Build(new Inventory(files, denied));
        var previousOut = Console.Out;
        var previousError = Console.Error;
        using var output = new StringWriter();
        using var errors = new StringWriter();
        try
        {
            Console.SetOut(output);
            Console.SetError(errors);
            var result = await command.Parse([_root.FullName, "--out", path]).InvokeAsync();
            Assert.Equal(denied ? 2 : 0, result);
        }
        finally
        {
            Console.SetOut(previousOut);
            Console.SetError(previousError);
        }

        var reader = new JsonlManifestReader();
        var document = await reader.ReadAsync(path);
        Assert.Equal(files, document.Footer.TotalFiles);
        Assert.Equal(denied ? 1 : 0, document.Footer.TotalErrors);
        var summary = denied ? errors.ToString() : output.ToString();
        Assert.Contains($"{files} files", summary);
        Assert.Contains($"{files * 9} bytes", summary);
        Assert.Contains($"{document.Footer.TotalErrors} errors", summary);
        Assert.Contains(path, summary);
        if (!denied)
        {
            Assert.Empty(errors.ToString());
            Assert.Contains("Done", summary);
            return;
        }

        Assert.DoesNotContain("Done", output.ToString());
        Assert.Contains("incomplete", summary, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("private", Assert.Single(document.Errors).RelativePath.Value);
        var diff = Path.Combine(_root.FullName, "diff.json");
        var plan = Path.Combine(_root.FullName, "plan.json");
        var other = Path.Combine(_root.FullName, "empty.jsonl");
        Assert.Equal(0, await Build(new Inventory(0, false)).Parse([_root.FullName, "--out", other]).InvokeAsync());
        Assert.Equal(2, await CompareCommand.Build(reader).Parse(["--left", path, "--right", other,
            "--mode", "fast", "--out", diff]).InvokeAsync());
        Assert.Equal(2, await PlanCommand.Build(reader, new JsonSyncPlanWriter(), new SystemClock())
            .Parse(["--left", other, "--right", path, "--mode", "oneway-lr", "--out", plan]).InvokeAsync());
        Assert.False(File.Exists(diff));
        Assert.False(File.Exists(plan));
    }

    [Fact]
    public async Task CancellationEscapesWithoutAPartialResultCode()
    {
        using var stop = new CancellationTokenSource();
        var path = Path.Combine(_root.FullName, "cancel.jsonl");
        var scan = Build(new Inventory(1, false, stop)).Parse([_root.FullName, "--out", path]);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            scan.InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false }, stop.Token));
    }

    private static Command Build(IFileSystemReader inventory) => ScanCommand.Build(new ScanService(
        inventory, new StreamingSha256HashCalculator(), new JsonlManifestWriter(), new SystemClock()));

    // Emit ordinary entries, then either surface a path error or let the caller interrupt the scan.
    private sealed class Inventory(int files, bool denied, CancellationTokenSource? stop = null) : IFileSystemReader
    {
        public async IAsyncEnumerable<FileSystemEntry> EnumerateAsync(string rootPath,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            for (var index = 0; index < files; index++)
                yield return new(RelativeFilePath.Parse("readable"), Path.Combine(rootPath, "readable"), 9, DateTimeOffset.UtcNow);
            if (stop is not null) await stop.CancelAsync();
            cancellationToken.ThrowIfCancellationRequested();
            if (denied)
                yield return new(RelativeFilePath.Parse("private"), Path.Combine(rootPath, "private"), 0, default, "Access denied");
        }
    }
}
