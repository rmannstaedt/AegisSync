namespace AegisSync.Domain;

// Carries the removal policy for a compared pair and its reviewed artifacts.
public enum DeletePolicy
{
    Ignore,         // no one-way removals on an unbound diagnostic plan
    Quarantine,     // move to a quarantine folder
    Delete          // reviewed mirror removal, using the Recycle Bin where supported
}

public static class DeletePolicies
{
    public static DeletePolicy ForSavedPair(SyncMode mode) =>
        mode.IsOneWay() ? DeletePolicy.Delete : DeletePolicy.Ignore;
}
