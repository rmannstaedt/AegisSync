namespace AegisSync.Application.Tests.Services;

// Verifies current topology ownership characterization behavior against its callers' expectations.
public sealed class CurrentTopologyOwnershipCharacterizationTests
{
    [Fact]
    public void DurableCapabilitiesCannotSilentlyReportAbsenceOrFallBackToUnverifiedDispatch()
    {
        foreach (var role in new[] { typeof(IEndpointItemEvidenceStore), typeof(IMirrorIntentStore),
            typeof(IFinalizationIntentStore), typeof(IReservationInventory), typeof(IActiveJobInventory),
            typeof(IRunActivityCheckpoint), typeof(IJobEventPageReader), typeof(IStagedPlanExecutor) })
        {
            Assert.NotEmpty(role.GetMethods());
            Assert.All(role.GetMethods(), method => Assert.True(method.IsAbstract, method.Name));
        }

        Assert.True(typeof(IJobRunStore).GetMethod(nameof(IJobRunStore.TryAcquireRunWriterAsync))!.IsAbstract);
        Assert.True(typeof(IJobPublicationStore).GetMethod(nameof(IJobPublicationStore.WriteCurrentStateAsync))!.IsAbstract);
        Assert.True(typeof(IJobPublicationStore).GetMethod(nameof(IJobPublicationStore.WriteCompletionAsync))!.IsAbstract);
        Assert.True(typeof(IJobRecoveryStore).GetMethod(nameof(IJobRecoveryStore.RecordOrchestratorInterruptionAsync))!.IsAbstract);
        AssertConstructorContains<ResumableStagedExecutor, IStagedPlanExecutor>();
        var execute = Assert.Single(typeof(IStagedPlanExecutor).GetMethods(), method => method.Name == "ExecuteAsync");
        Assert.Contains(execute.GetParameters(), input => input.ParameterType == typeof(EndpointExecutionDispatchPreconditions));
        Assert.Null(typeof(IEndpointWorkTrustService).Assembly.GetType("AegisSync.Application.UnpairedEndpointWorkTrustService"));
    }

    [Fact]
    public void OrchestratorSubmissionServiceOwnsCurrentSubmissionSafetyAndExecutionScheduling()
    {
        AssertConstructorContains<OrchestratorPlanSubmissionService, IJobSubmissionStore>();
        AssertConstructorContains<OrchestratorPlanSubmissionService, ISyncPlanReader>();
        AssertConstructorContains<OrchestratorPlanSubmissionService, IStagedPlanExecutor>();
        AssertConstructorContains<OrchestratorPlanSubmissionService, DestinationSpaceScheduler>();
        AssertConstructorContains<OrchestratorPlanSubmissionService, IPlanSafetyGuard>();
        AssertConstructorContains<OrchestratorPlanSubmissionService, IMarkdownReportWriter>();
        AssertConstructorContains<OrchestratorPlanSubmissionService, IJsonReportWriter>();
    }

    [Fact]
    public void OrchestratorRecoveryUsesEndpointWorkResultsAndTheResumableExecutor()
    {
        AssertConstructorContains<OrchestratorJobRecoveryService, IJobRecoveryStore>();
        AssertConstructorContains<OrchestratorJobRecoveryService, IStagedPlanExecutor>();
        AssertConstructorContains<OrchestratorJobRecoveryService, OrchestratorJobReconciliationService>();
        AssertConstructorContains<OrchestratorJobReconciliationService, IEndpointWorkArtifactStore>();
    }

    [Fact]
    public void OrchestratorWizardTasksOwnCurrentPreparationWorkflow()
    {
        AssertConstructorContains<WizardTaskService, WizardEngineService>();
        AssertConstructorContains<WizardTaskService, IWizardTaskStore>();
        AssertConstructorContains<WizardTaskService, WizardWorkspaceOptions>();
        AssertConstructorContains<WizardTaskService, RunPreparationDirector>();
        AssertConstructorContains<RunPreparationDirector, IEndpointRunPreparationWorker>();
        AssertConstructorContains<RunPreparationDirector, IEndpointManifestImporter>();
        AssertConstructorContains<RunPreparationDirector, IManifestReader>();
        AssertConstructorContains<RunPreparationDirector, WizardEngineService>();
        AssertConstructorContains<RunPreparationDirector, PreflightService>();
        AssertConstructorContains<WizardEngineService, PreflightService>();
        AssertConstructorContains<WizardEngineService, ISyncPlanReader>();
        AssertConstructorContains<WizardEngineService, ISyncPlanWriter>();
        AssertConstructorContains<WizardEngineService, IManifestReader>();
    }

    [Fact]
    public void EndpointWorkServicesOwnCurrentProcessingRecoveryAndResultArtifacts()
    {
        AssertConstructorContains<EndpointWorkService, IEndpointWorkArtifactStore>();
        AssertConstructorContains<EndpointWorkService, IEndpointWorkTrustService>();
        AssertConstructorContains<EndpointWorkRecoveryService, IEndpointWorkArtifactStore>();
    }

    private static void AssertConstructorContains<TService, TDependency>()
    {
        var parameterTypes = typeof(TService)
            .GetConstructors()
            .Single()
            .GetParameters()
            .Select(p => p.ParameterType)
            .ToArray();

        Assert.Contains(typeof(TDependency), parameterTypes);
    }
}
