namespace AegisSync.Application;

public interface IEndpointVolumeIdentityResolver
{
    string ResolveLaneKey(string localPath);
}
