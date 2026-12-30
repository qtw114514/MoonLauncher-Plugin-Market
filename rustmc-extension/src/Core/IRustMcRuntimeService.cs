using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace MoonLauncher.RustMcExtension.Core
{
    public interface IRustMcRuntimeService
    {
        string StorageRoot { get; }
        string VersionsDirectory { get; }
        string ResourcePacksDirectory { get; }
        string GameInstanceDirectory { get; }
        List<RustMcLocalPackage> ListInstalled();
        List<RustMcReleaseItem> GetCachedReleases();
        Task<List<RustMcReleaseItem>> RefreshReleasesAsync(CancellationToken cancellationToken);
        Task<RustMcLocalPackage> DownloadAndInstallAsync(RustMcReleaseItem item, IProgress<double> progress, CancellationToken cancellationToken);
        Task<bool> LaunchAsync(RustMcLocalPackage package, CancellationToken cancellationToken);
        Task<bool> LaunchAutoAsync(RustMcLocalPackage package, IProgress<string> stage, CancellationToken cancellationToken);
        Task<string> PrepareEngineAndResourcesAsync(RustMcLocalPackage package, IProgress<string> stage, CancellationToken cancellationToken);
        void DeleteLocalPackage(RustMcLocalPackage package);
        void EnsureDirectories();
    }
}
