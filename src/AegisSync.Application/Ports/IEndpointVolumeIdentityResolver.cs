namespace AegisSync.Application;

// Identifies the storage lane for a local path so work on the same volume can be coordinated.
public interface IEndpointVolumeIdentityResolver
{
    string ResolveLaneKey(string localPath);
}
