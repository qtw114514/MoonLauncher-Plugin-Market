using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using MoonLauncher.Abstractions.Plugins;
using MoonLauncher.Abstractions.Ui;
using MoonLauncher.Core.Accounts;
using MoonLauncher.Core.Game;
using MoonLauncher.Core.Http;
using MoonLauncher.Core.Settings;
using MoonLauncher.Core.Ui.Tasks;
using MoonLauncher.ViewModels.Game;
using MoonLauncher.ViewModels.Ui.Plugins;
using MoonLauncher.BedrockExtension;
using Xunit;

namespace MoonLauncher.BedrockExtension.Tests
{
    public class HeadlessExtensionSmokeTests
    {
        [AvaloniaFact]
        public void EntryInitializesAllNativeViewsAndLocalizedSections()
        {
            string dir = Path.Combine(Path.GetTempPath(), "ml-ext-smoke-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                if (!Avalonia.Application.Current.Resources.ContainsKey("VersionItemTheme"))
                {
                    Avalonia.Application.Current.Resources["VersionItemTheme"] = new Avalonia.Styling.ControlTheme(typeof(ListBoxItem));
                }

                var entry = new BedrockExtensionEntry();
                entry.Initialize(new SmokeContext(dir));

                Assert.Single(entry.DownloadSections);
                var keys = new List<string>();
                var primary = entry.DownloadSections[0];
                Assert.IsAssignableFrom<UserControl>(primary.View);
                Assert.IsAssignableFrom<UserControl>(primary.HeaderView);
                keys.Add(primary.Key);
                Assert.Equal(4, primary.ResourceSections.Count);
                foreach (var child in primary.ResourceSections)
                {
                    Assert.False(string.IsNullOrWhiteSpace(child.Key));
                    Assert.False(string.IsNullOrWhiteSpace(child.Label));
                    Assert.False(string.IsNullOrWhiteSpace(child.Title));
                    Assert.IsAssignableFrom<UserControl>(child.View);
                    Assert.IsAssignableFrom<UserControl>(child.HeaderView);
                    keys.Add(child.Key);
                }
                Assert.Equal(5, new HashSet<string>(keys).Count);

                Assert.NotNull(entry.LaunchMode);
                Assert.IsAssignableFrom<UserControl>(entry.LaunchMode.ListView);
                Assert.False(string.IsNullOrWhiteSpace(entry.LaunchMode.ToggleLabel));
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        private sealed class SmokeContext : IInProcessL1Context
        {
            public SmokeContext(string dir)
            {
                GameRepo = new GameRepo(Path.Combine(dir, "game"));
                Settings = new Settings(Path.Combine(dir, "settings.json"));
                Dispatcher = new InlineDispatcher();
                Shell = Proxy<IShellService>();
                Dialogs = Proxy<IDialogService>();
                FilePicker = Proxy<IFilePickerService>();
                Navigation = Proxy<INavigationService>();
                WidgetManager = Proxy<IWidgetManager>();
                Notifications = Proxy<INotificationService>();
                Tasks = Proxy<ITaskService>();
            }

            private static T Proxy<T>() where T : class { return DispatchProxy.Create<T, DefaultProxy>(); }
            public IUiDispatcher Dispatcher { get; }
            public IShellService Shell { get; }
            public IDialogService Dialogs { get; }
            public IFilePickerService FilePicker { get; }
            public INavigationService Navigation { get; }
            public IWidgetManager WidgetManager { get; }
            public INotificationService Notifications { get; }
            public AccountService Accounts { get { return null; } }
            public GameRepo GameRepo { get; }
            public Settings Settings { get; }
            public IHttpClient Http { get { return null; } }
            public ITaskService Tasks { get; }
            public VersionSettingsViewModel VersionSettings { get { return null; } }
        }

        private sealed class InlineDispatcher : IUiDispatcher
        {
            public bool IsUiThread { get { return true; } }
            public void Post(Action action) { action(); }
            public void Send(Action action) { action(); }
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
    }
}
