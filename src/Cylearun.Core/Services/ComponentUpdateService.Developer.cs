#if DEVELOPER
namespace Cylearun.Core.Services;

public sealed partial class ComponentUpdateService
{
    private const string Asset = "Developer-win-x64";
    private const string ReleaseIndex = Releases + "download/v0.0.0-developer-channel/Developer-win-x64.signed";
    private const string ReleaseVersion = StableVersion + @"(?:-dev\.[1-9][0-9]*)?\z";
    public bool IsDeveloperChannel => IsReleaseChannel;
}
#endif
