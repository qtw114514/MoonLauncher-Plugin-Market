using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MoonLauncher.Core.Game.Bedrock.Auth;

namespace MoonLauncher.Core.Game.Bedrock
{
    public interface IBedrockRuntimeService
    {
        BedrockPlatformKind PlatformKind { get; }
        string OfficialStoreWebUrl { get; }
        string McpInstallGuideUrl { get; }
        string McpDocsUrl { get; }
        BedrockSessionManager Sessions { get; }
        bool IsMcpLauncherAvailable();
        IList<BedrockCatalogEntry> GetCatalog();
        IList<BedrockPackageInfo> GetInstalledPackages();
        IList<McpProfileInfo> GetMcpProfiles();
        IList<UnifiedBedrockCatalogItem> GetCachedUnifiedCatalog();
        Task<IList<UnifiedBedrockCatalogItem>> RefreshUnifiedCatalogAsync(CancellationToken cancellationToken);
        IList<BedrockGdkPackageInfo> GetInstalledGdkPackages();
        Task<BedrockGdkPackageInfo> DownloadAndExtractGdkAsync(UnifiedBedrockCatalogItem item, IProgress<double> progress, CancellationToken cancellationToken);
        Task<bool> LaunchGdkPackageAsync(BedrockGdkPackageInfo package, CancellationToken cancellationToken);
        Task<bool> LaunchLocalPackageWithSessionAsync(BedrockPackageInfo package, bool sharedSaves, CancellationToken cancellationToken, IProgress<string> stage = null);
        Task<string> ResolveLeviVersionAsync(string gameVersion, CancellationToken cancellationToken);
        Task<BedrockPackageInfo> InstallLeviLaminaForPackageAsync(BedrockPackageInfo package, IProgress<double> progress, CancellationToken cancellationToken);
        Task<BedrockPackageInfo> InstallLocalGdkLoaderAsync(BedrockPackageInfo package, string loaderKind, IProgress<double> progress, CancellationToken cancellationToken);
        Task<bool> IsDeveloperModeEnabledAsync(CancellationToken cancellationToken);
        Task<BedrockDeploymentStatus> GetDeploymentStatusAsync(string identityName, CancellationToken cancellationToken);
        Task EnableDeveloperModeAsync(CancellationToken cancellationToken);
        Task<BedrockPackageInfo> DownloadPackageAsync(BedrockCatalogEntry entry, IProgress<double> progress, CancellationToken cancellationToken);
        Task<BedrockPackageInfo> ImportPackageAsync(string filePath, IProgress<double> progress, CancellationToken cancellationToken);
        Task ActivatePackageAsync(BedrockPackageInfo package, bool sharedSaves, IList<string> dependencyPaths, IProgress<string> stage, CancellationToken cancellationToken, bool launchAfter = true);
        Task OpenMcpLauncherAsync(CancellationToken cancellationToken);
        Task LaunchMcpProfileAsync(string profileName, CancellationToken cancellationToken);
        Task<OfficialBedrockStatus> GetOfficialBedrockStatusAsync(CancellationToken cancellationToken);
        Task<bool> LaunchOfficialBedrockAsync(OfficialBedrockStatus status, CancellationToken cancellationToken);
        Task<bool> OpenOfficialStorePageAsync(bool gamingServices, CancellationToken cancellationToken);
    }
}
