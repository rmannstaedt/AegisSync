namespace AegisSync.Service.Tests;

public sealed class CurrentServiceTopologyCharacterizationTests
{
    [Fact]
    public void ServiceProgramParsesOrchestratorMasterAndEndpointRoles()
    {
        var program = ReadRepoFile("src/AegisSync.Service/Program.cs");

        Assert.Contains("Service role: 'orchestrator', 'master', or 'endpoint'.", program);
        Assert.Contains("var roleValue = pr.GetValue(roleOption) ?? config?.Role;", program);
        Assert.Contains("\"orchestrator\" or \"master\" => await RunMasterAsync(", program);
        Assert.Contains("\"endpoint\" => await RunEndpointAsync(", program);
        Assert.Contains("Supported roles: orchestrator, master, endpoint.", program);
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
    public void LaunchProfilesPreferOrchestratorAndKeepMasterCompatibility()
    {
        var serviceLaunch = ReadRepoFile("src/AegisSync.Service/Properties/launchSettings.json");
        var endpointLaunch = ReadRepoFile("src/AegisSync.Service.Endpoint/Properties/launchSettings.json");
        var solutionLaunch = ReadRepoFile("AegisSync.slnLaunch");
        var program = ReadRepoFile("src/AegisSync.Service/Program.cs");

        Assert.Contains("--endpoint-job-root", program);
        Assert.Contains("--endpoint-jobs", program);
        Assert.Contains("\"AegisSync.Orchestrator\"", serviceLaunch);
        Assert.Contains("--role orchestrator", serviceLaunch);
        Assert.Contains(@"--endpoint-job-root firebird=C:\\Tmp\\AegisSync\\FirebirdEndpointJobs", serviceLaunch);
        Assert.Contains(@"--endpoint-job-root aegis=C:\\Tmp\\AegisSync\\AegisEndpointJobs", serviceLaunch);
        Assert.Contains(@"--endpoint-jobs C:\\Tmp\\AegisSync\\AegisEndpointJobs", serviceLaunch);
        Assert.Contains("\"AegisSync.Master\"", serviceLaunch);
        Assert.Contains("--role master", serviceLaunch);
        Assert.Contains(@"--endpoint-jobs C:\\Tmp\\AegisSync\\EndpointJobs", serviceLaunch);

        Assert.Contains("\"AegisSync.Endpoint.Firebird\"", endpointLaunch);
        Assert.Contains("--endpoint-id firebird", endpointLaunch);
        Assert.Contains("\"AegisSync.Endpoint.Aegis\"", endpointLaunch);
        Assert.Contains("--endpoint-id aegis", endpointLaunch);

        Assert.Contains("\"DebugTarget\": \"AegisSync.Orchestrator\"", solutionLaunch);
        Assert.Contains("\"DebugTarget\": \"AegisSync.Endpoint.Firebird\"", solutionLaunch);
        Assert.Contains("\"DebugTarget\": \"AegisSync.Endpoint.Aegis\"", solutionLaunch);
    }

    [Fact]
    public void OrchestratorRoleComposesControlPreparationSubmissionExecutionAndRecovery()
    {
        var program = ReadRepoFile("src/AegisSync.Service/Program.cs");
        var hostedService = ReadRepoFile("src/AegisSync.Service/Roles/MasterHostedService.cs");

        Assert.Contains("MasterHttpEndpoints.MapAll(app)", program);
        Assert.Contains("MasterEngineEndpoints.MapAll(app)", program);
        Assert.Contains("MasterSetupEndpoints.MapAll(app)", program);
        Assert.Contains("MasterConfigurationEndpoints.MapAll(app)", program);
        Assert.Contains("new MasterPlanSubmissionService(", program);
        Assert.Contains("new DestinationSpaceScheduler(", program);
        Assert.Contains("new SuspiciousBatchPlanSafetyGuard(", program);
        Assert.Contains("new StagedTransferExecutor(", program);
        Assert.Contains("new FileEndpointExecutionWorkClient(", program);
        Assert.Contains("new EndpointCoordinatedStagedExecutor(", program);
        Assert.Contains("endpointSymmetricExecutionActive", program);
        Assert.Contains("compatibility staged execution", hostedService);
        Assert.Contains("endpoint-symmetric primary execution", hostedService);
        Assert.Contains("new ResumableStagedExecutor(", program);
        Assert.Contains("new OrchestratorJobReconciliationService(", program);
        Assert.Contains("new OrchestratorJobRecoveryService(", program);
        Assert.Contains("OrchestratorJobRecoveryService recoveryService", hostedService);
        Assert.Contains("ReconciliationEndpointJobsFolders()", hostedService);
        Assert.Contains("reconciliationRoots", hostedService);
        Assert.Contains("builder.Services.AddSingleton<MasterHostedService>()", program);
        Assert.Contains("builder.Services.AddHostedService<OrchestratorHostedService>()", program);
        Assert.Contains("builder.Services.AddSingleton<IEndpointPreparationWorker, LocalEndpointPreparationWorker>()", program);
        Assert.Contains("builder.Services.AddHostedService<WizardTaskHostedService>()", program);
    }

    [Fact]
    public void EndpointRoleCurrentlyComposesReadyMarkerProcessingVerificationFinalizationAndRecovery()
    {
        var program = ReadRepoFile("src/AegisSync.Service/Program.cs");
        var endpointService = ReadRepoFile("src/AegisSync.Application/Services/EndpointService.cs");
        var endpointRecovery = ReadRepoFile("src/AegisSync.Application/Services/EndpointRecoveryService.cs");

        Assert.Contains("new EndpointService(", program);
        Assert.Contains("new EndpointWorkService(", program);
        Assert.Contains("new EndpointRecoveryService(", program);
        Assert.Contains("new EndpointWorkRecoveryService(", program);
        Assert.Contains("new EndpointRunner(", program);
        Assert.Contains("new EndpointWorkRunner(", program);
        Assert.Contains("builder.Services.AddHostedService<EndpointHostedService>()", program);
        Assert.Contains("EndpointWorkRunner workRunner", ReadRepoFile("src/AegisSync.Service/Roles/EndpointHostedService.cs"));
        Assert.Contains("UseConfiguredAllowlist", program);
        Assert.Contains("_trustService.Validate(marker)", endpointService);
        Assert.Contains("allowlist.IsAllowed(marker.FinalDestinationPath)", endpointService);
        Assert.Contains("HashWithProgressAsync", endpointService);
        Assert.Contains("_fs.Move(marker.StagedPayloadPath, marker.FinalDestinationPath, overwrite)", endpointService);
        Assert.Contains("FailedPayloadPath", endpointService);
        Assert.Contains("public sealed class EndpointRecoveryService", endpointRecovery);
        Assert.Contains("AbandonReason", endpointRecovery);
    }

    private static string ReadRepoFile(string relativePath)
    {
        var normalized = relativePath.Replace('/', Path.DirectorySeparatorChar);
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
