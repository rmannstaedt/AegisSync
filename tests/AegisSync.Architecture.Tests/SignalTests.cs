using System.Text.Json;
using Xunit;

namespace AegisSync.Architecture.Tests;

// Keep the starting measurements immutable during normal verification. Always publish current evidence separately.
public sealed class SignalTests
{
    [Fact]
    public void CompareCurrentProductionSourcesWithRecordedBaseline()
    {
        var root = RepositoryTests.Root;
        var signals = new DesignSignals();
        var paths = Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar)
                .Any(part => part.Equals("obj", StringComparison.OrdinalIgnoreCase) ||
                    part.Equals("bin", StringComparison.OrdinalIgnoreCase))).ToArray();
        Assert.NotEmpty(paths);
        foreach (var path in paths)
            signals.Add(File.ReadAllText(path));

        var baseline = JsonSerializer.Deserialize<Dictionary<string, int>>(
            File.ReadAllText(Path.Combine(root, "tests", "AegisSync.Architecture.Tests", "baseline.json")))!;
        var current = signals.Report();
        var increases = current.Where(p => p.Value > baseline.GetValueOrDefault(p.Key))
            .Select(p => new { Metric = p.Key, Before = baseline.GetValueOrDefault(p.Key), Current = p.Value }).ToArray();
        var directory = Directory.CreateDirectory(Path.Combine(root, "artifacts", "architecture"));
        File.WriteAllText(Path.Combine(directory.FullName, "signals.json"), JsonSerializer.Serialize(
            new { Files = paths.Length, Current = current, Increases = increases }, new JsonSerializerOptions { WriteIndented = true }));
        Assert.NotEmpty(baseline);
        Assert.All(baseline, item => Assert.True(item.Value > 0));
    }

    [Fact]
    public void AggregatesPartialTypesAndIgnoresSmallMethods()
    {
        var signals = new DesignSignals();
        string members = string.Join(" ", Enumerable.Range(1, 7).Select(i => $"void M{i}();"));
        signals.Add($"partial interface Port {{ {members} }}");
        signals.Add($"partial interface Port {{ {members.Replace("M", "N")} }}");
        signals.Add("class A(int a,int b,int c,int d,int e,int f,int g,int h,int i) { void F() {} }");
        signals.Add("class B { void F() {} }");
        var report = signals.Report();
        Assert.Equal(14, report["Interface members | Port"]);
        Assert.Equal(9, report["Constructor parameters | A"]);
        Assert.Equal(2, report.Count);
    }

    [Fact]
    public void DetectsIdenticalLargeBodiesAndBranchGrowth()
    {
        var signals = new DesignSignals();
        string body = string.Concat(Enumerable.Repeat("if (true) return;", 21));
        foreach (string owner in new[] { "A", "B" })
            signals.Add($"class {owner} {{ void Check() {{ {body} }} }}");
        var report = signals.Report();
        Assert.Equal(21, report["Method branches | A.Check"]);
        Assert.Contains(report.Keys, k => k.StartsWith("Identical body", StringComparison.Ordinal));
    }
}
