using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using MoonLauncher.Abstractions.Plugins;
using MoonLauncher.Abstractions.Ui;
using MoonLauncher.Core.Accounts;
using MoonLauncher.Core.Game;
using MoonLauncher.Core.Http;
using MoonLauncher.Core.Settings;
using MoonLauncher.Core.Ui.Tasks;
using MoonLauncher.ViewModels.Game;
using MoonLauncher.ViewModels.Ui.Plugins;
using MoonLauncher.RustMcExtension.Core;

namespace MoonLauncher.RustMcExtension.Tests
{
    internal sealed class InlineDispatcher : IUiDispatcher
    {
        public bool IsUiThread => true;
        public void Post(Action action) => action();
        public void Send(Action action) => action();
    }

    internal sealed class FakeContext : IInProcessL1Context
    {
        public FakeContext(string dir)
        {
            GameRepo = new GameRepo(System.IO.Path.Combine(dir, "game"));
            Settings = new Settings(System.IO.Path.Combine(dir, "settings.json"));
        }

        public IUiDispatcher Dispatcher { get; } = new InlineDispatcher();
        public IShellService Shell { get; } = DispatchProxy.Create<IShellService, DefaultProxy>();
        public IDialogService Dialogs { get; } = DispatchProxy.Create<IDialogService, DefaultProxy>();
        public IFilePickerService FilePicker { get; } = DispatchProxy.Create<IFilePickerService, DefaultProxy>();
        public INavigationService Navigation { get; } = DispatchProxy.Create<INavigationService, DefaultProxy>();
        public IWidgetManager WidgetManager { get; } = DispatchProxy.Create<IWidgetManager, DefaultProxy>();
        public INotificationService Notifications { get; } = DispatchProxy.Create<INotificationService, DefaultProxy>();
        public AccountService Accounts => null;
        public GameRepo GameRepo { get; }
        public Settings Settings { get; }
        public IHttpClient Http => null;
        public ITaskService Tasks { get; } = DispatchProxy.Create<ITaskService, DefaultProxy>();
        public VersionSettingsViewModel VersionSettings => null;
    }

    public class DefaultProxy : DispatchProxy
    {
        protected override object Invoke(MethodInfo targetMethod, object[] args)
        {
            if (targetMethod.ReturnType == typeof(Task)) return Task.CompletedTask;
            if (targetMethod.ReturnType.IsValueType) return Activator.CreateInstance(targetMethod.ReturnType);
            return null;
        }
    }

    internal sealed class FakeRustMcRuntimeService : IRustMcRuntimeService
    {
        public string StorageRoot => System.IO.Path.GetTempPath();
        public string VersionsDirectory => System.IO.Path.Combine(System.IO.Path.GetTempPath(), "versions");
        public string GameInstanceDirectory => System.IO.Path.Combine(System.IO.Path.GetTempPath(), "game-instance");
        public string ResourcePacksDirectory => System.IO.Path.Combine(System.IO.Path.GetTempPath(), "packs");
        public List<RustMcLocalPackage> Installed { get; set; } = new List<RustMcLocalPackage>();
        public List<RustMcReleaseItem> Cached { get; set; } = new List<RustMcReleaseItem>();
        public List<RustMcReleaseItem> Refreshed { get; set; }

        public List<RustMcLocalPackage> ListInstalled() => Installed;
        public List<RustMcReleaseItem> GetCachedReleases() => Cached;
        public Task<List<RustMcReleaseItem>> RefreshReleasesAsync(CancellationToken cancellationToken) => Task.FromResult(Refreshed ?? Cached);
        public Task<RustMcLocalPackage> DownloadAndInstallAsync(RustMcReleaseItem item, IProgress<double> progress, CancellationToken cancellationToken) => Task.FromResult<RustMcLocalPackage>(null);
        public Task<bool> LaunchAsync(RustMcLocalPackage package, CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<bool> LaunchAutoAsync(RustMcLocalPackage package, IProgress<string> stage, CancellationToken cancellationToken) => Task.FromResult(true);
        public Task<string> PrepareEngineAndResourcesAsync(RustMcLocalPackage package, IProgress<string> stage, CancellationToken cancellationToken) => Task.FromResult<string>(null);
        public void DeleteLocalPackage(RustMcLocalPackage package) { }
        public void EnsureDirectories() { }
    }
}
