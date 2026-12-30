using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using MoonLauncher.Core.Game.Bedrock.Auth;
using MoonLauncher.BedrockExtension.Platform;
using PlatformInfo = MoonLauncher.Core.Platform.PlatformInfo;

namespace MoonLauncher.Core.Game.Bedrock
{
    public sealed class BedrockRuntimeService : IBedrockRuntimeService
    {
        private readonly BedrockPackageManager _packages;
        private readonly BedrockDeploymentService _deployment;
        private readonly McpelauncherService _mcp;
        private readonly OfficialBedrockService _official;
        private readonly BedrockUnifiedCatalogService _catalog;
        private readonly BedrockGdkInstallService _gdk;
        private readonly BedrockLoaderService _loaders;
        private IList<UnifiedBedrockCatalogItem> _cachedCatalog = new List<UnifiedBedrockCatalogItem>();

        public BedrockRuntimeService(string storageRoot)
        {
            _packages = new BedrockPackageManager(storageRoot);
            _deployment = new BedrockDeploymentService(storageRoot);
            _mcp = new McpelauncherService();
            _official = new OfficialBedrockService(storageRoot);
            _catalog = new BedrockUnifiedCatalogService(storageRoot);
            _cachedCatalog = _catalog.LoadCachedOnly();
            _gdk = new BedrockGdkInstallService(storageRoot);
            _loaders = new BedrockLoaderService(storageRoot, _gdk);
            Sessions = new BedrockSessionManager(storageRoot);
            if (PlatformInfo.IsWindows)
            {
                PlatformKind = BedrockPlatformKind.Windows;
            }
            else if (_mcp.IsSupportedPlatform)
            {
                PlatformKind = BedrockPlatformKind.Mcpelauncher;
            }
            else
            {
                PlatformKind = BedrockPlatformKind.Unsupported;
            }
        }

        public BedrockPlatformKind PlatformKind { get; private set; }
        public string OfficialStoreWebUrl { get { return BedrockDownloadInfo.OfficialStoreUrl; } }
        public string McpInstallGuideUrl { get { return _mcp.GetInstallGuideUrl(); } }
        public string McpDocsUrl { get { return _mcp.GetDocsUrl(); } }
        public BedrockSessionManager Sessions { get; private set; }

        public bool IsMcpLauncherAvailable() { return _mcp.IsLauncherAvailable(); }
        public IList<BedrockCatalogEntry> GetCatalog() { return _packages.GetCatalog(); }
        public IList<BedrockPackageInfo> GetInstalledPackages() { return _packages.ListInstalledPackages(); }
        public IList<McpProfileInfo> GetMcpProfiles() { return _mcp.GetProfiles(); }
        public IList<UnifiedBedrockCatalogItem> GetCachedUnifiedCatalog() { return _cachedCatalog; }
        public IList<BedrockGdkPackageInfo> GetInstalledGdkPackages() { return _gdk.ListInstalled(); }

        public async Task<IList<UnifiedBedrockCatalogItem>> RefreshUnifiedCatalogAsync(CancellationToken cancellationToken)
        {
            IList<UnifiedBedrockCatalogItem> list = await _catalog.FetchAsync(cancellationToken).ConfigureAwait(false);
            _cachedCatalog = list;
            return list;
        }

        public Task<BedrockGdkPackageInfo> DownloadAndExtractGdkAsync(UnifiedBedrockCatalogItem item, IProgress<double> progress, CancellationToken cancellationToken)
        {
            return _gdk.DownloadAndExtractAsync(item, progress, cancellationToken);
        }

        public Task<bool> LaunchGdkPackageAsync(BedrockGdkPackageInfo package, CancellationToken cancellationToken)
        {
            if (package == null) return Task.FromResult(false);
            return LaunchLocalPackageWithSessionAsync(new BedrockPackageInfo
            {
                Version = package.Version,
                Channel = package.Channel,
                DirectoryPath = package.DirectoryPath,
                ExecutablePath = package.ExecutablePath,
                IsGdkPackage = true,
                LoaderKind = package.LoaderKind,
                LoaderVersion = package.LoaderVersion,
            }, false, cancellationToken);
        }

        public Task<string> ResolveLeviVersionAsync(string gameVersion, CancellationToken cancellationToken)
        {
            return _loaders.ResolveLeviVersionAsync(gameVersion, cancellationToken);
        }

        public async Task<BedrockPackageInfo> InstallLocalGdkLoaderAsync(BedrockPackageInfo package, string loaderKind, IProgress<double> progress, CancellationToken cancellationToken)
        {
            if (package == null || string.IsNullOrWhiteSpace(package.DirectoryPath)) throw new ArgumentException("Package directory is required", nameof(package));
            string dir = package.DirectoryPath;
            if (string.Equals(loaderKind, BedrockLoaderService.LeviLaminaLoader, StringComparison.Ordinal))
            {
                BedrockPackageInfo levi = await InstallLeviLaminaForPackageAsync(package, progress, cancellationToken).ConfigureAwait(false);
                package.LoaderKind = levi.LoaderKind;
                package.LoaderVersion = levi.LoaderVersion;
                return package;
            }

            if (string.Equals(loaderKind, BedrockLoaderService.BLoaderKind, StringComparison.Ordinal))
            {
                string loaderPath = await _gdk.EnsureBLoaderAsync(progress, cancellationToken).ConfigureAwait(false);
                string version = System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(loaderPath)) ?? "0.2.80";
                BedrockLoaderService.WriteMarker(dir, BedrockLoaderService.BLoaderKind, version);
                package.LoaderKind = BedrockLoaderService.BLoaderKind;
                package.LoaderVersion = version;
                return package;
            }

            BedrockLoaderService.WriteMarker(dir, BedrockLoaderService.VanillaKind, string.Empty);
            package.LoaderKind = BedrockLoaderService.VanillaKind;
            package.LoaderVersion = string.Empty;
            return package;
        }

        public async Task<BedrockPackageInfo> InstallLeviLaminaForPackageAsync(BedrockPackageInfo package, IProgress<double> progress, CancellationToken cancellationToken)
        {
            if (package == null || string.IsNullOrWhiteSpace(package.DirectoryPath))
            {
                throw new ArgumentException("Package directory is required", nameof(package));
            }

            string manifestVersion = null;
            string manifestPath = BedrockManifestEditor.ResolveManifestPath(package.DirectoryPath);
            if (System.IO.File.Exists(manifestPath))
            {
                manifestVersion = BedrockPackageManager.ReadManifestInfo(manifestPath).PackageVersion;
            }

            string version = await _loaders.EnsureInstalledAsync(package.DirectoryPath, package.Version ?? manifestVersion, progress, cancellationToken).ConfigureAwait(false);
            package.LoaderKind = BedrockLoaderService.LeviLaminaLoader;
            package.LoaderVersion = version;
            return package;
        }

        public async Task<bool> LaunchLocalPackageWithSessionAsync(BedrockPackageInfo package, bool sharedSaves, CancellationToken cancellationToken, IProgress<string> stage = null)
        {
            if (package == null || string.IsNullOrWhiteSpace(package.DirectoryPath)) return false;
            string dir = System.IO.Path.GetFullPath(package.DirectoryPath);
            string manifestPath = BedrockManifestEditor.ResolveManifestPath(dir);
            bool isGdk = package.IsGdkPackage || System.IO.File.Exists(System.IO.Path.Combine(dir, "MicrosoftGame.Config"));
            string loaderKind = isGdk ? _loaders.ResolveLoaderKind(dir, package.LoaderKind) : null;
            if (isGdk) manifestPath = BedrockManifestEditor.EnsureEdited(dir, "Minecraft");
            BedrockManifestInfo info = BedrockPackageManager.ReadManifestInfo(manifestPath);

            bool needsDeveloperMode = !isGdk || loaderKind == BedrockLoaderService.VanillaKind;
            if (needsDeveloperMode)
            {
                if (!await IsDeveloperModeEnabledAsync(cancellationToken).ConfigureAwait(false)) await EnableDeveloperModeAsync(cancellationToken).ConfigureAwait(false);
                if (!await IsDeveloperModeEnabledAsync(cancellationToken).ConfigureAwait(false)) throw new BedrockException(BedrockErrorCode.DeveloperModeRequired);
            }

            var deployPackage = new BedrockPackageInfo
            {
                Version = package.Version,
                Channel = package.Channel ?? "release",
                DirectoryPath = dir,
                ManifestPath = manifestPath,
                IdentityName = info.IdentityName,
                PackageFamilyName = string.IsNullOrWhiteSpace(info.IdentityName) ? package.PackageFamilyName : info.IdentityName + "_8wekyb3d8bbwe",
                Architecture = info.Architecture,
            };

            IProgress<string> stages = stage ?? new InlineProgress<string>(_ => { });
            BedrockXUserSession session = null;
            try { session = await Sessions.GetActiveSessionAsync(cancellationToken).ConfigureAwait(false); }
            catch (BedrockException) { session = null; }
            catch (OperationCanceledException) { throw; }

            if (isGdk)
            {
                string exePath = package.ExecutablePath;
                if (string.IsNullOrWhiteSpace(exePath) || !System.IO.File.Exists(exePath)) exePath = System.IO.Path.Combine(dir, "Minecraft.Windows.exe");
                if (loaderKind == BedrockLoaderService.VanillaKind)
                {
                    await _deployment.ActivatePackageAsync(deployPackage, sharedSaves, Array.Empty<string>(), stages, cancellationToken, true).ConfigureAwait(false);
                    return true;
                }

                if (loaderKind == BedrockLoaderService.BLoaderKind)
                {
                    string loaderPath = await _gdk.EnsureBLoaderAsync(new InlineProgress<double>(p => { }), cancellationToken).ConfigureAwait(false);
                    stages.Report("launch");
                    Process running = session != null
                        ? await Task.Run(() => WindowsGdkProcessLauncher.Launch(exePath, string.Empty, loaderPath, session, TimeSpan.FromSeconds(60), cancellationToken), cancellationToken).ConfigureAwait(false)
                        : await Task.Run(() => WindowsGdkProcessLauncher.LaunchWithLoaderOnly(exePath, string.Empty, loaderPath, cancellationToken), cancellationToken).ConfigureAwait(false);
                    if (running == null) return false;
                    bool alive = !running.HasExited;
                    running.Dispose();
                    return alive;
                }

                if (loaderKind == BedrockLoaderService.LeviLaminaLoader)
                {
                    string gameVersion = !string.IsNullOrWhiteSpace(package.Version) ? package.Version : info.PackageVersion;
                    await _loaders.EnsureInstalledAsync(dir, gameVersion, null, cancellationToken).ConfigureAwait(false);
                    stages.Report("launch");
                    if (session != null)
                    {
                        string loaderPath = await _gdk.EnsureBLoaderAsync(new InlineProgress<double>(p => { }), cancellationToken).ConfigureAwait(false);
                        Process injected = await Task.Run(() => WindowsGdkProcessLauncher.Launch(exePath, string.Empty, loaderPath, session, TimeSpan.FromSeconds(60), cancellationToken), cancellationToken).ConfigureAwait(false);
                        if (injected == null) return false;
                        bool alive = !injected.HasExited;
                        injected.Dispose();
                        return alive;
                    }

                    using (Process direct = Process.Start(new ProcessStartInfo
                    {
                        FileName = exePath,
                        WorkingDirectory = dir,
                        UseShellExecute = false
                    }))
                    {
                        return direct != null && !direct.HasExited;
                    }
                }
            }

            if (session == null)
            {
                await _deployment.ActivatePackageAsync(deployPackage, sharedSaves, Array.Empty<string>(), stages, cancellationToken, true).ConfigureAwait(false);
                return true;
            }

            string loader = await _gdk.EnsureBLoaderAsync(new InlineProgress<double>(p => { }), cancellationToken).ConfigureAwait(false);
            await _deployment.ActivatePackageAsync(deployPackage, sharedSaves, Array.Empty<string>(), stages, cancellationToken, false).ConfigureAwait(false);
            string appId = string.IsNullOrWhiteSpace(info.ApplicationId) ? "App" : info.ApplicationId;
            int pid = await Task.Run(() => WindowsApplicationActivator.Activate(deployPackage.PackageFamilyName, appId), cancellationToken).ConfigureAwait(false);
            if (pid <= 0) throw new BedrockException(BedrockErrorCode.LaunchFailed, "Activation returned no process id");
            await WindowsGdkProcessLauncher.AttachSessionToProcessAsync(pid, loader, session, TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
            return true;
        }

        public Task<bool> IsDeveloperModeEnabledAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(_deployment.IsDeveloperModeEnabled());
        }

        public Task<BedrockDeploymentStatus> GetDeploymentStatusAsync(string identityName, CancellationToken cancellationToken)
        {
            return _deployment.GetStatusAsync(identityName, cancellationToken);
        }

        public Task EnableDeveloperModeAsync(CancellationToken cancellationToken)
        {
            return _deployment.EnableDeveloperModeAsync(cancellationToken);
        }

        public Task<BedrockPackageInfo> DownloadPackageAsync(BedrockCatalogEntry entry, IProgress<double> progress, CancellationToken cancellationToken)
        {
            return _packages.DownloadPackageAsync(entry, progress, cancellationToken);
        }

        public Task<BedrockPackageInfo> ImportPackageAsync(string filePath, IProgress<double> progress, CancellationToken cancellationToken)
        {
            return _packages.ImportPackageAsync(filePath, progress, cancellationToken);
        }

        public Task ActivatePackageAsync(BedrockPackageInfo package, bool sharedSaves, IList<string> dependencyPaths, IProgress<string> stage, CancellationToken cancellationToken, bool launchAfter = true)
        {
            return _deployment.ActivatePackageAsync(package, sharedSaves, dependencyPaths, stage, cancellationToken, launchAfter);
        }

        public Task OpenMcpLauncherAsync(CancellationToken cancellationToken)
        {
            return _mcp.OpenLauncherAsync(cancellationToken);
        }

        public Task LaunchMcpProfileAsync(string profileName, CancellationToken cancellationToken)
        {
            return _mcp.LaunchProfileAsync(profileName, cancellationToken);
        }

        public Task<OfficialBedrockStatus> GetOfficialBedrockStatusAsync(CancellationToken cancellationToken)
        {
            return _official.GetStatusAsync(cancellationToken);
        }

        public Task<bool> LaunchOfficialBedrockAsync(OfficialBedrockStatus status, CancellationToken cancellationToken)
        {
            return _official.LaunchAsync(status, cancellationToken);
        }

        public Task<bool> OpenOfficialStorePageAsync(bool gamingServices, CancellationToken cancellationToken)
        {
            return _official.OpenStoreProductAsync(gamingServices, cancellationToken);
        }

        private sealed class InlineProgress<T> : IProgress<T>
        {
            private readonly Action<T> _action;
            public InlineProgress(Action<T> action) { _action = action; }
            public void Report(T value) { _action(value); }
        }
    }
}
