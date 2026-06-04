namespace AegisSync.Application.Tests.Services;

public sealed class CurrentTopologyOwnershipCharacterizationTests
{
    [Fact]
    public void MasterSubmissionServiceOwnsCurrentSubmissionSafetyAndExecutionScheduling()
    {
        AssertConstructorContains<MasterPlanSubmissionService, IJobStore>();
        AssertConstructorContains<MasterPlanSubmissionService, ISyncPlanReader>();
        AssertConstructorContains<MasterPlanSubmissionService, IStagedPlanExecutor>();
        AssertConstructorContains<MasterPlanSubmissionService, DestinationSpaceScheduler>();
        AssertConstructorContains<MasterPlanSubmissionService, IPlanSafetyGuard>();
        AssertConstructorContains<MasterPlanSubmissionService, IMarkdownReportWriter>();
        AssertConstructorContains<MasterPlanSubmissionService, IJsonReportWriter>();
    }

    [Fact]
    public void MasterRecoveryUsesEndpointResultsAndTheStagedExecutor()
    {
        AssertConstructorContains<MasterJobRecoveryService, IJobStore>();
        AssertConstructorContains<MasterJobRecoveryService, IStagedPlanExecutor>();
        AssertConstructorContains<MasterJobRecoveryService, MasterJobReconciliationService>();
        AssertConstructorContains<MasterJobReconciliationService, IEndpointResultReader>();
        AssertConstructorContains<MasterJobReconciliationService, IAbandonedRecordReader>();
    }

    [Fact]
    public void MasterWizardTasksOwnCurrentPreparationWorkflow()
    {
        AssertConstructorContains<WizardTaskService, WizardEngineService>();
        AssertConstructorContains<WizardTaskService, IWizardTaskStore>();
        AssertConstructorContains<WizardTaskService, WizardWorkspaceOptions>();
        AssertConstructorContains<WizardEngineService, ScanService>();
        AssertConstructorContains<WizardEngineService, PreflightService>();
        AssertConstructorContains<WizardEngineService, ISyncPlanReader>();
        AssertConstructorContains<WizardEngineService, ISyncPlanWriter>();
        AssertConstructorContains<WizardEngineService, IManifestReader>();
        AssertConstructorContains<WizardEngineService, IManifestWriter>();
    }

    [Fact]
    public void StagedTransferExecutorCurrentlyStagesAndPollsEndpointResults()
    {
        AssertConstructorContains<StagedTransferExecutor, MasterStagingService>();
        AssertConstructorContains<StagedTransferExecutor, IEndpointResultReader>();
        AssertConstructorContains<StagedTransferExecutor, IEndpointClaimEventLog>();
    }

    [Fact]
    public void EndpointServicesOwnCurrentMarkerProcessingRecoveryAndResultArtifacts()
    {
        AssertConstructorContains<EndpointService, IReadyMarkerReader>();
        AssertConstructorContains<EndpointService, IEndpointResultWriter>();
        AssertConstructorContains<EndpointService, IEndpointClaimEventLog>();
        AssertConstructorContains<EndpointService, IEndpointOperationRegistry>();
        AssertConstructorContains<EndpointService, IReadyMarkerTrustService>();
        AssertConstructorContains<EndpointRecoveryService, IReadyMarkerReader>();
        AssertConstructorContains<EndpointRecoveryService, IEndpointResultWriter>();
        AssertConstructorContains<EndpointRecoveryService, IEndpointClaimEventLog>();
        AssertConstructorContains<EndpointRecoveryService, IAbandonedRecordWriter>();
        AssertConstructorContains<EndpointRecoveryService, IEndpointOperationRegistry>();
        AssertConstructorContains<EndpointRecoveryService, IReadyMarkerTrustService>();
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
