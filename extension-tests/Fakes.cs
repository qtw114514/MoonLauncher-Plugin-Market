using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MoonLauncher.Abstractions.Plugins;
using MoonLauncher.Abstractions.Ui;
using MoonLauncher.Core.Accounts;
using MoonLauncher.Core.Game;
using MoonLauncher.Core.Game.Bedrock;
using MoonLauncher.Core.Game.Bedrock.Auth;
using MoonLauncher.Core.Http;
using MoonLauncher.Core.Settings;
using MoonLauncher.Core.Ui.Tasks;
using MoonLauncher.ViewModels.Game;
using MoonLauncher.ViewModels.Ui.Plugins;

namespace MoonLauncher.BedrockExtension.Tests
{
    internal sealed class InlineDispatcher : IUiDispatcher
    {
        public bool IsUiThread => true;
        public void Post(Action action) => action();
        public void Send(Action action) => action();
    }

    internal sealed class FakeContext : IInProcessL1Context
    {
        public IUiDispatcher Dispatcher { get; set; } = new InlineDispatcher();
        public IShellService Shell { get; set; }
        public IDialogService Dialogs { get; set; }
        public IFilePickerService FilePicker { get; set; }
        public INavigationService Navigation { get; set; }
        public IWidgetManager WidgetManager { get; set; }
        public INotificationService Notifications { get; set; }
        public AccountService Accounts { get; set; }
        public GameRepo GameRepo { get; set; }
        public Settings Settings { get; set; }
        public IHttpClient Http { get; set; }
        public ITaskService Tasks { get; set; }
        public VersionSettingsViewModel VersionSettings { get; set; }
    }

    internal sealed class FakeBedrockRuntimeService : IBedrockRuntimeService
    {
        public BedrockPlatformKind PlatformKind { get; set; } = BedrockPlatformKind.Windows;
        public string OfficialStoreWebUrl => "https://www.microsoft.com/store";
        public string McpInstallGuideUrl => "https://example.test/guide";
        public string McpDocsUrl => "https://example.test/docs";
        public BedrockSessionManager Sessions => null;
        public IList<UnifiedBedrockCatalogItem> UnifiedCatalog { get; set; } = new List<UnifiedBedrockCatalogItem>();
        public IList<BedrockCatalogEntry> Catalog { get; set; } = new List<BedrockCatalogEntry>();
        public IList<BedrockPackageInfo> InstalledPackages { get; set; } = new List<BedrockPackageInfo>();
        public IList<BedrockGdkPackageInfo> InstalledGdkPackages { get; set; } = new List<BedrockGdkPackageInfo>();
        public OfficialBedrockStatus OfficialStatus { get; set; } = new OfficialBedrockStatus();

        public bool IsMcpLauncherAvailable() => false;
        public IList<BedrockCatalogEntry> GetCatalog() => Catalog;
        public IList<BedrockPackageInfo> GetInstalledPackages() => InstalledPackages;
        public IList<McpProfileInfo> GetMcpProfiles() => new List<McpProfileInfo>();
        public IList<UnifiedBedrockCatalogItem> GetCachedUnifiedCatalog() => UnifiedCatalog;
        public Task<IList<UnifiedBedrockCatalogItem>> RefreshUnifiedCatalogAsync(CancellationToken cancellationToken) => Task.FromResult(UnifiedCatalog);
        public IList<BedrockGdkPackageInfo> GetInstalledGdkPackages() => InstalledGdkPackages;
        public Task<BedrockGdkPackageInfo> DownloadAndExtractGdkAsync(UnifiedBedrockCatalogItem item, IProgress<double> progress, CancellationToken cancellationToken) => Task.FromResult<BedrockGdkPackageInfo>(null);
        public Task<bool> LaunchGdkPackageAsync(BedrockGdkPackageInfo package, CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<bool> LaunchLocalPackageWithSessionAsync(BedrockPackageInfo package, bool sharedSaves, CancellationToken cancellationToken, IProgress<string> stage = null) => Task.FromResult(true);
        public Task<string> ResolveLeviVersionAsync(string gameVersion, CancellationToken cancellationToken) => Task.FromResult<string>(null);
        public Task<BedrockPackageInfo> InstallLeviLaminaForPackageAsync(BedrockPackageInfo package, IProgress<double> progress, CancellationToken cancellationToken) => Task.FromResult(package);
        public Task<BedrockPackageInfo> InstallLocalGdkLoaderAsync(BedrockPackageInfo package, string loaderKind, IProgress<double> progress, CancellationToken cancellationToken) => Task.FromResult(package);
        public Task<bool> IsDeveloperModeEnabledAsync(CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<BedrockDeploymentStatus> GetDeploymentStatusAsync(string identityName, CancellationToken cancellationToken) => Task.FromResult<BedrockDeploymentStatus>(null);
        public Task EnableDeveloperModeAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public bool ThrowOnDownload { get; set; }
        public int DownloadCalls { get; set; }
        public Task<BedrockPackageInfo> DownloadPackageAsync(BedrockCatalogEntry entry, IProgress<double> progress, CancellationToken cancellationToken)
        {
            DownloadCalls++;
            if (ThrowOnDownload) return Task.FromException<BedrockPackageInfo>(new InvalidOperationException("boom-network"));
            return Task.FromResult<BedrockPackageInfo>(null);
        }
        public Task<BedrockPackageInfo> ImportPackageAsync(string filePath, IProgress<double> progress, CancellationToken cancellationToken) => Task.FromResult<BedrockPackageInfo>(null);
        public Task ActivatePackageAsync(BedrockPackageInfo package, bool sharedSaves, IList<string> dependencyPaths, IProgress<string> stage, CancellationToken cancellationToken, bool launchAfter = true) => Task.CompletedTask;
        public Task OpenMcpLauncherAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task LaunchMcpProfileAsync(string profileName, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<OfficialBedrockStatus> GetOfficialBedrockStatusAsync(CancellationToken cancellationToken) => Task.FromResult(OfficialStatus);
        public Task<bool> LaunchOfficialBedrockAsync(OfficialBedrockStatus status, CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<bool> OpenOfficialStorePageAsync(bool gamingServices, CancellationToken cancellationToken) => Task.FromResult(true);
    }
}
