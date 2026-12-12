namespace AegisSync.Application.Tests.Services;

// Verifies current topology ownership characterization behavior against its callers' expectations.
public sealed class CurrentTopologyOwnershipCharacterizationTests
{
    [Fact]
    public void OrchestratorSubmissionServiceOwnsCurrentSubmissionSafetyAndExecutionScheduling()
    {
        AssertConstructorContains<OrchestratorPlanSubmissionService, IJobStore>();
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
        AssertConstructorContains<OrchestratorJobRecoveryService, IJobStore>();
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
