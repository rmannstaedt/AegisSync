using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace AegisSync.Infrastructure;

// Checks the configured Windows principals permitted to write endpoint artifacts.
[SupportedOSPlatform("windows")]
public static class WindowsArtifactWriterPolicy
{
    private const FileSystemRights MutationRights = FileSystemRights.Write |
        FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles |
        FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;

    public static void RequireKnownWriters(string path, params SecurityIdentifier[] writers)
    {
        var directory = new DirectoryInfo(path);
        if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException($"Artifact directory '{path}' is a reparse point.");

        var known = new HashSet<SecurityIdentifier>(writers)
        {
            new(WellKnownSidType.LocalSystemSid, null),
            new(WellKnownSidType.BuiltinAdministratorsSid, null)
        };
        var acl = directory.GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
        if (acl.GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier owner || !known.Contains(owner))
            throw new UnauthorizedAccessException($"Artifact directory '{path}' has an untrusted owner.");

        foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType == AccessControlType.Allow &&
                (rule.FileSystemRights & MutationRights) != 0 &&
                !known.Contains((SecurityIdentifier)rule.IdentityReference))
                throw new UnauthorizedAccessException($"Artifact directory '{path}' grants writes to an untrusted principal.");
        }
    }
}
