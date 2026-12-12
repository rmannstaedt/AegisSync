using Microsoft.AspNetCore.Builder;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;

namespace AegisSync.Service.Tests;

// Verifies orchestrator local channel behavior against its callers' expectations.
public sealed class OrchestratorLocalChannelTests
{
    [Fact]
    public async Task OrdinaryWorkstationListensOnTheWindowsPipeAndDoesNotBindTcp()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var reservation = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        reservation.Start();
        var selector = ((System.Net.IPEndPoint)reservation.LocalEndpoint).Port;
        var builder = WebApplication.CreateBuilder();
        new Roles.WorkstationControlBoundary(null, null).Configure(builder, selector);
        await using var app = builder.Build();
        app.MapGet("/health", () => "available");
        await app.StartAsync(limit.Token);

        using var client = WindowsLocalControlChannel.CreateClient(selector);
        Assert.Equal("available", await client.GetStringAsync("health", limit.Token));
    }

    [Fact]
    public void SharedPipeGrantsTheGuiGroupOnlyClientRightsAndDeniesNetworkLogons()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var account = WindowsIdentity.GetCurrent();
        var operators = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
        var acl = WindowsLocalControlChannel.AccessList(account.User!, operators);
        var rules = acl.GetAccessRules(true, false, typeof(SecurityIdentifier))
            .OfType<PipeAccessRule>().ToArray();
        var recorded = new List<(string Principal, PipeAccessRights Rights, bool Denied)>();
        foreach (var rule in rules)
            recorded.Add((rule.IdentityReference.Value, rule.PipeAccessRights, rule.AccessControlType == AccessControlType.Deny));
        var operatorSid = operators.Value;
        var groupRule = Assert.Single(recorded, rule => rule.Principal == operatorSid);
        Assert.True(groupRule.Rights.HasFlag(PipeAccessRights.ReadData));
        Assert.True(groupRule.Rights.HasFlag(PipeAccessRights.WriteData));
        Assert.False(groupRule.Rights.HasFlag(PipeAccessRights.CreateNewInstance));
        var networkSid = new SecurityIdentifier(WellKnownSidType.NetworkSid, null).Value;
        Assert.Contains(recorded, rule => rule.Denied && rule.Principal == networkSid);
    }
}
