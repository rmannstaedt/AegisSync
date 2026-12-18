using System.IO.Pipes;
using System.Net.Http;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace AegisSync.Infrastructure;

// Connects local operator clients to the orchestrator through a Windows named pipe.
public static class WindowsLocalControlChannel
{
    public static string PipeName(int selector) =>
        selector is > 0 and <= 65535
            ? "AegisSync.Control." + selector.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : throw new ArgumentOutOfRangeException(nameof(selector));

    public static string LocalAddress(string selector)
    {
        var uri = new Uri(selector, UriKind.Absolute);
        if (!uri.IsLoopback || uri.Port <= 0 ||
            (uri.Scheme != "http" && uri.Scheme != "aegissync") ||
            uri.AbsolutePath != "/" || uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.UserInfo.Length != 0)
            throw new ArgumentException("Select the Orchestrator on this workstation with an explicit port number.", nameof(selector));
        return $"aegissync://localhost:{uri.Port}";
    }

    [SupportedOSPlatform("windows")]
    public static HttpClient CreateClient(int selector)
    {
        var pipeName = PipeName(selector);
        var transport = new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            ConnectCallback = async (_, ct) =>
            {
                var pipe = new NamedPipeClientStream(".", pipeName,
                    (PipeAccessRights.ReadWrite & ~PipeAccessRights.CreateNewInstance) | PipeAccessRights.Synchronize,
                    PipeOptions.Asynchronous, TokenImpersonationLevel.Identification, HandleInheritability.None);
                try
                {
                    // Connecting to a stopped local service should fail promptly. File-lock waits
                    // and admission processing retain their independent timeouts once connected.
                    await pipe.ConnectAsync(5000, ct);
                    return pipe;
                }
                catch
                {
                    await pipe.DisposeAsync();
                    throw;
                }
            }
        };
        return new HttpClient(transport) { BaseAddress = new Uri($"http://localhost:{selector}/") };
    }

    [SupportedOSPlatform("windows")]
    public static PipeSecurity AccessList(SecurityIdentifier service, SecurityIdentifier operators)
    {
        var acl = new PipeSecurity();
        acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        acl.AddAccessRule(new PipeAccessRule(service, PipeAccessRights.FullControl, AccessControlType.Allow));
        if (operators != service)
        {
            acl.AddAccessRule(new PipeAccessRule(operators,
                (PipeAccessRights.ReadWrite & ~PipeAccessRights.CreateNewInstance) | PipeAccessRights.Synchronize,
                AccessControlType.Allow));
        }
        return acl;
    }

    [SupportedOSPlatform("windows")]
    public static SecurityIdentifier ResolvePrincipal(string principal) =>
        principal.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase)
            ? new SecurityIdentifier(principal)
            : (SecurityIdentifier)new NTAccount(principal).Translate(typeof(SecurityIdentifier));
}
