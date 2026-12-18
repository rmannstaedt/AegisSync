using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;
using static AegisSync.Architecture.LayerPolicy;

namespace AegisSync.Architecture.Tests;

// Compile small, valid counterexamples. A syntax error or a crashed analyzer must never count as a rejection.
public sealed class BoundaryTests
{
    private static readonly MetadataReference[] References =
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Where(path => Path.GetDirectoryName(path) == Path.GetDirectoryName(typeof(object).Assembly.Location))
            .Select(path => MetadataReference.CreateFromFile(path)).ToArray();

    [Theory]
    [InlineData(Domain, "using F = System.IO.File; class Profile { bool Has() => F.Exists(null); }")]
    [InlineData(Domain, "class Value { string Text() => System.Text.Json.JsonSerializer.Serialize(0); }")]
    [InlineData(Application, "using static System.IO.File; class Plan { void Start() => Delete(null); }")]
    [InlineData(Presentation, "class MyViewModel { object Load() => new System.Net.Http.HttpClient(); }")]
    [InlineData(Presentation, "class Editor { bool Open() => System.IO.Directory.Exists(null); }")]
    [InlineData(Presentation, "class Editor { System.IO.StreamReader Read() => new(\"path\"); }")]
    [InlineData(Application, "class Report { object Open() => new System.IO.StreamWriter(\"path\"); }")]
    [InlineData(Desktop, "class MainWindow { void Copy() => System.IO.File.Copy(null,null); }")]
    [InlineData(Desktop, "class Jobs { IStagedPlanExecutor x; } interface IStagedPlanExecutor {}")]
    [InlineData(Desktop, "class Jobs { IJobReader x; } interface IJobReader {}")]
    [InlineData(Presentation, "class Jobs { IJobRecoveryStore x; } interface IJobRecoveryStore {}")]
    [InlineData(Presentation, "class Jobs { IFinalizationIntentStore x; } interface IFinalizationIntentStore {}")]
    [InlineData(Presentation, "class Jobs { IEndpointItemEvidenceStore x; } interface IEndpointItemEvidenceStore {}")]
    [InlineData(Application, "class FastComparer(IHashCalculator h) {} interface IHashCalculator {}")]
    [InlineData(Application, "class FastComparer { string Read(Item a) => a.Checksum; } record Item(string Checksum);")]
    [InlineData(Application, "class FastComparer { bool Has(Item a) => a is { Checksum: not null }; } record Item(string Checksum);")]
    [InlineData(Application, "class TwoWayPlanner { object Compute() => System.Security.Cryptography.SHA256.Create(); }")]
    [InlineData(Application, "class EndpointWorkService { class Nested { TwoWayPlanner policy; } } class TwoWayPlanner {}")]
    [InlineData(Infrastructure, "class FileSubmitQueue { void Run() => PlanExecutionAdmission.Admit(); } static class PlanExecutionAdmission { public static void Admit() {} }")]
    [InlineData(Infrastructure, "namespace Other { class FileSubmitQueue { void Run() => AegisSync.Application.PlanExecutionAdmission.CheckRevision(); } } namespace AegisSync.Application { static class PlanExecutionAdmission { public static void CheckRevision() {} } }")]
    [InlineData(Infrastructure, "namespace AegisSync.Infrastructure; class FileSubmitQueue { void Run() => PlanExecutionAdmission.CheckRevision(); } static class PlanExecutionAdmission { public static void CheckRevision() {} }")]
    [InlineData(Presentation, "namespace Other; class RetainedRunObserver { System.Net.Http.HttpRequestException e; }")]
    [InlineData(Presentation, "namespace AegisSync.Presentation; class RetainedRunObserver<T> { System.Net.Http.HttpRequestException e; }")]
    [InlineData(Desktop, "namespace Other { class App { AegisSync.Infrastructure.Store store; } } namespace AegisSync.Infrastructure { class Store {} }")]
    [InlineData(Desktop, "namespace AegisSync.Presentation.Wpf.Services; class UiLayoutStore { class Other { bool Read() => System.IO.File.Exists(null); } }")]
    [InlineData(Desktop, "namespace AegisSync.Presentation.Wpf.Services; class UiRuntimeLog { bool Read() => System.IO.File.Exists(null); }")]
    [InlineData(Desktop, "namespace AegisSync.Presentation.Wpf.Services.UiRuntimeLog; class RuntimeLogFile { bool Read() => System.IO.File.Exists(null); }")]
    [InlineData(Application, "namespace AegisSync.Application; class EndpointCoordinatedStagedExecutorFake { TwoWayPlanner policy; } class TwoWayPlanner {}")]
    [InlineData(Application, "namespace Other; class EndpointCoordinatedStagedExecutor { TwoWayPlanner policy; } class TwoWayPlanner {}")]
    public async Task BlocksMisplacedResponsibilities(string project, string source)
    {
        var diagnostics = await Analyze(project, source);
        Assert.NotEmpty(diagnostics);
        Assert.All(diagnostics, d => Assert.Equal("AEGIS002", d.Id));
    }

    [Theory]
    [InlineData(Domain, "class Record { string Label => \"System.IO.File\"; }")]
    [InlineData(Application, "class EndpointWorkService(IHashCalculator hash) {} interface IHashCalculator {}")]
    [InlineData(Application, "class ChecksumComparer { string Read(Item a) => a.Checksum; } record Item(string Checksum);")]
    [InlineData(Infrastructure, "namespace AegisSync.Infrastructure { class FileSubmitQueue { void Run() => AegisSync.Application.PlanExecutionAdmission.CheckRevision(); } } namespace AegisSync.Application { static class PlanExecutionAdmission { public static void CheckRevision() {} } }")]
    [InlineData(Application, "namespace AegisSync.Application; class EndpointCoordinatedStagedExecutor { TwoWayPlanner policy; } class TwoWayPlanner {}")]
    [InlineData(Desktop, "namespace AegisSync.Presentation.Wpf { class App { AegisSync.Infrastructure.Store store; } } namespace AegisSync.Infrastructure { class Store {} }")]
    [InlineData(Desktop, "namespace AegisSync.Presentation.Wpf.Services; class UiLayoutStore { bool Has() => System.IO.File.Exists(null); }")]
    [InlineData(Application, "class Report { object Use(System.IO.Stream output) => new System.IO.StreamWriter(output); }")]
    [InlineData(Presentation, "namespace AegisSync.Presentation; class RetainedRunObserver { System.Net.Http.HttpRequestException e; }")]
    public async Task PermitsExistingOwnership(string project, string source) =>
        Assert.Empty(await Analyze(project, source));

    [Theory]
    [InlineData("WpfFolderPicker", "Directory.Exists", "File.Delete")]
    [InlineData("WpfFileOpener", "Directory.CreateTempSubdirectory", "Directory.Delete")]
    [InlineData("UiLayoutStore", "File.ReadAllText", "File.Delete")]
    [InlineData("UiRuntimeLog", "Directory.EnumerateFiles", "Directory.Delete")]
    [InlineData("WpfCrashLog", "File.GetLastWriteTimeUtc", "File.ReadAllText")]
    public async Task DesktopStorageIsScopedToTheAdapterAndOperation(string owner, string allowed, string forbidden)
    {
        string Example(string ns, string operation)
        {
            string method = $"void Act() {{ {operation}(\"input\"); }}";
            string body = owner == "UiRuntimeLog" ? $"class RuntimeLogFile {{ {method} }}" : method;
            return $"using System.IO; namespace {ns}; class {owner} {{ {body} }}";
        }
        Assert.Empty(await Analyze(Desktop, Example(Desktop + ".Services", allowed)));
        Assert.Contains(await Analyze(Desktop, Example(Desktop + ".Services", forbidden)), d => d.Id == "AEGIS002");
        Assert.Contains(await Analyze(Desktop, Example(Desktop + ".Views", allowed)), d => d.Id == "AEGIS002");
    }

    [Fact]
    public async Task RejectsEvenAnUnusedOutwardAssemblyReference()
    {
        var adapter = CSharpCompilation.Create(Infrastructure, references: References,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var result = await Analyze(Application, "class Job {}", adapter.ToMetadataReference());
        Assert.Equal("AEGIS001", Assert.Single(result).Id);
    }

    private static async Task<ImmutableArray<Diagnostic>> Analyze(string project, string source,
        MetadataReference? extra = null)
    {
        var compilation = CSharpCompilation.Create(project, [CSharpSyntaxTree.ParseText(source)],
            extra is null ? References : References.Append(extra),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        return await compilation.WithAnalyzers([new BoundaryAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
    }
}
