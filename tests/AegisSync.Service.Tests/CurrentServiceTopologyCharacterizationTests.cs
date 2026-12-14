namespace AegisSync.Service.Tests;

// Verifies current service topology characterization behavior against its callers' expectations.
public sealed class CurrentServiceTopologyCharacterizationTests
{
    [Fact]
    public void ServiceProgramParsesOnlyOrchestratorAndEndpointRoles()
    {
        var program = ReadRepoFile("src/AegisSync.Service/Program.cs");
        var legacyRole = "mas" + "ter";

        Assert.Contains("Service role: 'orchestrator' or 'endpoint'.", program);
        Assert.Contains("var roleValue = installedMode ? config?.Role : pr.GetValue(roleOption) ?? config?.Role;", program);
        Assert.Contains("\"orchestrator\" => await RunOrchestratorAsync(", program);
        Assert.Contains("\"endpoint\" => await RunEndpointAsync(", program);
        Assert.Contains("Supported roles: orchestrator, endpoint.", program);
        Assert.DoesNotContain($"\"{legacyRole}\" =>", program);
        Assert.DoesNotContain($"or \"{legacyRole}\"", program);
    }

    [Fact]
    public void ServiceHostConfigReadsOrchestratorRoleFromJson()
    {
        var path = Path.Combine(Path.GetTempPath(), $"aegissync-service-config-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, """
            {
              "role": "orchestrator",
              "endpointJobRoots": {
                "firebird": "C:\\Tmp\\AegisSync\\FirebirdEndpointJobs",
                "aegis": "C:\\Tmp\\AegisSync\\AegisEndpointJobs"
              }
            }
            """);

            var config = global::ServiceHostConfig.LoadIfExists(path);

            Assert.NotNull(config);
            Assert.Equal("orchestrator", config.Role);
            Assert.Equal(
                @"C:\Tmp\AegisSync\FirebirdEndpointJobs",
                config.EndpointJobRoots?["firebird"]);
            Assert.Equal(
                @"C:\Tmp\AegisSync\AegisEndpointJobs",
                config.EndpointJobRoots?["aegis"]);
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    [Fact]
    public void LaunchProfilesUseOnlyOrchestratorAndEndpointRootMap()
    {
        var serviceLaunch = ReadRepoFile("src/AegisSync.Service/Properties/launchSettings.json");
        var endpointLaunch = ReadRepoFile("src/AegisSync.Service.Endpoint/Properties/launchSettings.json");
        var aegisEndpointLaunch = ReadRepoFile("src/AegisSync.Service.Endpoint.Aegis/Properties/launchSettings.json");
        var solutionLaunch = ReadRepoFile("AegisSync.slnLaunch");
        var program = ReadRepoFile("src/AegisSync.Service/Program.cs");
        var legacyRole = "mas" + "ter";
        var legacyIdOption = "--" + legacyRole + "-id";

        Assert.Contains("--endpoint-job-root", program);
        Assert.DoesNotContain("--endpoint-" + "jobs", program);
        Assert.Contains("\"AegisSync.Orchestrator\"", serviceLaunch);
        Assert.Contains("--role orchestrator", serviceLaunch);
        Assert.Contains(@"--endpoint-job-root firebird=C:\\Tmp\\AegisSync\\FirebirdEndpointJobs", serviceLaunch);
        Assert.Contains(@"--endpoint-job-root aegis=C:\\Tmp\\AegisSync\\AegisEndpointJobs", serviceLaunch);
        Assert.Contains("--orchestrator-id local-orchestrator", serviceLaunch);
        Assert.DoesNotContain($"\"AegisSync.{legacyRole[..1].ToUpperInvariant()}{legacyRole[1..]}\"", serviceLaunch);
        Assert.DoesNotContain($"--role {legacyRole}", serviceLaunch);
        Assert.DoesNotContain("--endpoint-" + "jobs", serviceLaunch);
        Assert.DoesNotContain(legacyIdOption, serviceLaunch);

        Assert.Contains("\"AegisSync.Endpoint.LocalPair\"", endpointLaunch);
        Assert.Contains("--role endpoint", endpointLaunch);
        Assert.Contains(@"--endpoint-job-root firebird=C:\\Tmp\\AegisSync\\FirebirdEndpointJobs", endpointLaunch);
        Assert.Contains(@"--endpoint-job-root aegis=C:\\Tmp\\AegisSync\\AegisEndpointJobs", endpointLaunch);
        Assert.Contains("\"AegisSync.Endpoint.Firebird\"", endpointLaunch);
        Assert.Contains("--endpoint-id firebird", endpointLaunch);
        Assert.Contains(@"--jobs C:\\Tmp\\AegisSync\\FirebirdEndpointJobs", endpointLaunch);
        Assert.Contains("--orchestrator-id local-orchestrator", endpointLaunch);
        Assert.DoesNotContain("\"AegisSync.Endpoint.Aegis\"", endpointLaunch);
        Assert.DoesNotContain("\"AegisSync.Endpoint\"", endpointLaunch);
        Assert.DoesNotContain(legacyIdOption, endpointLaunch);

        Assert.Contains("\"AegisSync.Endpoint.Aegis\"", aegisEndpointLaunch);
        Assert.Contains("--endpoint-id aegis", aegisEndpointLaunch);
        Assert.Contains(@"--jobs C:\\Tmp\\AegisSync\\AegisEndpointJobs", aegisEndpointLaunch);
        Assert.Contains("--orchestrator-id local-orchestrator", aegisEndpointLaunch);
        Assert.DoesNotContain("\"AegisSync.Endpoint.Firebird\"", aegisEndpointLaunch);
        Assert.DoesNotContain("\"AegisSync.Endpoint\"", aegisEndpointLaunch);
        Assert.DoesNotContain(legacyIdOption, aegisEndpointLaunch);

        Assert.Contains("\"DebugTarget\": \"AegisSync.Orchestrator\"", solutionLaunch);
        Assert.Contains("\"Path\": \"src\\\\AegisSync.Service.Endpoint\\\\AegisSync.Service.Endpoint.csproj\"", solutionLaunch);
        Assert.Contains("\"DebugTarget\": \"AegisSync.Endpoint.LocalPair\"", solutionLaunch);
        Assert.DoesNotContain("\"DebugTarget\": \"AegisSync.Endpoint.Firebird\"", solutionLaunch);
        Assert.DoesNotContain("\"DebugTarget\": \"AegisSync.Endpoint.Aegis\"", solutionLaunch);
    }

    [Fact]
    public void OrchestratorRoleComposesControlPreparationSubmissionExecutionAndRecovery()
    {
        var program = ReadRepoFile("src/AegisSync.Service/Program.cs");
        var hostedService = ReadRepoFile("src/AegisSync.Service/Roles/OrchestratorHostedService.cs");
        var startupRecovery = ReadRepoFile("src/AegisSync.Service/Roles/OrchestratorStartupRecovery.cs");

        Assert.Contains("OrchestratorHttpEndpoints.MapAll(app)", program);
        Assert.Contains("OrchestratorEngineEndpoints.MapAll(app)", program);
        Assert.Contains("OrchestratorSetupEndpoints.MapAll(app)", program);
        Assert.Contains("OrchestratorConfigurationEndpoints.MapAll(app)", program);
        Assert.Contains("new OrchestratorPlanSubmissionService(", program);
        Assert.Contains("new DestinationSpaceScheduler(", program);
        Assert.Contains("new SuspiciousBatchPlanSafetyGuard(", program);
        Assert.DoesNotContain("new Staged" + "TransferExecutor(", program);
        Assert.Contains("new FileEndpointExecutionWorkClient(", program);
        Assert.Contains("new EndpointCoordinatedStagedExecutor(", program);
        Assert.DoesNotContain("endpointSymmetricExecutionActive", program);
        Assert.DoesNotContain("compatibility staged execution", hostedService);
        Assert.Contains("endpoint work", hostedService);
        Assert.Contains("new ResumableStagedExecutor(", program);
        Assert.Contains("new OrchestratorJobReconciliationService(", program);
        Assert.Contains("new OrchestratorJobRecoveryService(", program);
        Assert.Contains("new JsonPerformanceHistoryStore(", program);
        Assert.Contains("builder.Services.AddSingleton(performanceHistoryStore)", program);
        Assert.Contains("builder.Services.AddSingleton<IOrchestratorStartupRecovery, OrchestratorStartupRecovery>()", program);
        Assert.Contains("IOrchestratorStartupRecovery startupRecovery", hostedService);
        Assert.Contains("IHostApplicationLifetime applicationLifetime", hostedService);
        Assert.Contains("WaitForApplicationStartedAsync(stoppingToken)", hostedService);
        Assert.Contains("InspectActiveJobsAsync", startupRecovery);
        Assert.Contains("RecoverInactiveClaimsAsync", hostedService);
        Assert.Contains("CompleteDeferredJobsAsync", hostedService);
        Assert.Contains("new EndpointRootMonitor", program);
        Assert.Contains("builder.Services.AddSingleton<OrchestratorHostedService>()", program);
        Assert.Contains("builder.Services.AddHostedService(sp => sp.GetRequiredService<OrchestratorHostedService>())", program);
        Assert.Contains("new FileEndpointRunPreparationWorker(", program);
        Assert.Contains("builder.Services.AddSingleton<IEndpointRunPreparationWorker>(endpointPreparationWorker)", program);
        Assert.Contains("builder.Services.AddSingleton<EndpointDeepVerificationService>()", program);
        Assert.DoesNotContain("LocalEndpoint" + "RunPreparationWorker", program);
        Assert.Contains("builder.Services.AddHostedService<WizardTaskHostedService>()", program);
    }

    [Fact]
    public void EndpointRoleComposesEndpointWorkProcessingAndRecoveryOnly()
    {
        var program = ReadRepoFile("src/AegisSync.Service/Program.cs");
        var consoleBridge = ReadRepoFile("src/AegisSync.Service/Logging/ConsoleFileLogBridge.cs");
        var diagnosticLog = ReadRepoFile("src/AegisSync.Service/Logging/DiagnosticLogFile.cs");

        Assert.Contains("ConsoleFileLogBridge.Install(diagnosticLogPath)", program);
        Assert.Contains("DiagnosticLogFile.CurrentPath(diagnosticLogPath)", program);
        Assert.Contains("TimeSpan.FromHours(24)", diagnosticLog);
        Assert.Contains("$\"{_prefix}-*.log\"", diagnosticLog);
        Assert.Equal(
            2,
            program.Split(
                "builder.Logging.AddProvider(new AegisSync.Service.Logging.AegisSyncFileLoggerProvider(diagnosticLogPath))",
                StringSplitOptions.None).Length - 1);
        Assert.Contains("Console.SetOut", consoleBridge);
        Assert.Contains("Console.SetError", consoleBridge);
        Assert.Contains("new EndpointWorkService(", program);
        Assert.Contains("new EndpointWorkRecoveryService(", program);
        Assert.Contains("new EndpointWorkRunner(", program);
        Assert.Contains("builder.Services.AddSingleton<IHostedService>(_ => BuildEndpointHostedService(", program);
        Assert.Contains("new EndpointHostedService(", program);
        Assert.Contains("EndpointWorkRunner workRunner", ReadRepoFile("src/AegisSync.Service/Roles/EndpointHostedService.cs"));
        Assert.Contains("UseConfiguredAllowlist", program);
        Assert.DoesNotContain("new Endpoint" + "Service(", program);
        Assert.DoesNotContain("new Endpoint" + "RecoveryService(", program);
        Assert.DoesNotContain("new Endpoint" + "Runner(", program);
    }

    private static string ReadRepoFile(string relativePath)
    {
        var normalized = relativePath.Replace('/', Path.DirectorySeparatorChar);
        var configuredRoot = Environment.GetEnvironmentVariable("AEGISSYNC_REPO_ROOT");
        if (!string.IsNullOrWhiteSpace(configuredRoot))
        {
            var configuredPath = Path.Combine(configuredRoot, normalized);
            if (File.Exists(configuredPath))
                return File.ReadAllText(configuredPath);
        }

        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory is not null;
             directory = directory.Parent)
        {
            var path = Path.Combine(directory.FullName, normalized);
            if (File.Exists(path))
                return File.ReadAllText(path);
        }

        throw new FileNotFoundException($"Could not locate repository file '{relativePath}'.");
    }
}
