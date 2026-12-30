using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using MoonLauncher.Abstractions.Ui;
using MoonLauncher.Core.Game.Bedrock;
using MoonLauncher.Core.Settings;
using MoonLauncher.Core.Ui.Tasks;
using MoonLauncher.BedrockExtension.ViewModels;
using Xunit;

namespace MoonLauncher.BedrockExtension.Tests
{
    public class BedrockBugFixRegressionTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "ml-bedrock-fix-test-" + Guid.NewGuid().ToString("N"));

        public BedrockBugFixRegressionTests()
        {
            Directory.CreateDirectory(_dir);
        }

        public void Dispose()
        {
            try { Directory.Delete(_dir, true); } catch { }
        }

        [Fact]
        public void SelectedMcpProfileRaisesPropertyChanged()
        {
            var runtime = new FakeBedrockRuntimeService { PlatformKind = BedrockPlatformKind.Mcpelauncher };
            var context = new FakeContext { GameRepo = new MoonLauncher.Core.Game.GameRepo(Path.Combine(_dir, "game")) };
            var vm = new BedrockDownloadViewModel(context, runtime);
            var notified = new List<string>();
            vm.PropertyChanged += (s, e) => notified.Add(e.PropertyName);

            var profile = new McpProfileInfo { Name = "prof-1" };
            vm.SelectedMcpProfile = profile;

            Assert.Contains("SelectedMcpProfile", notified);
            Assert.Same(profile, vm.SelectedMcpProfile);
        }

        [Fact]
        public async Task TaskChannelFailureUpdatesStatusAndToastAndAllowsRetry()
        {
            var item = new UnifiedBedrockCatalogItem { Version = "1.20.0", Channel = "release", PackageKind = "UWP", UpdateId = Guid.NewGuid().ToString(), Architecture = "x64", RevisionNumber = 1 };
            var runtime = new FakeBedrockRuntimeService { UnifiedCatalog = new List<UnifiedBedrockCatalogItem> { item }, ThrowOnDownload = true };
            var notifications = new RecordingNotifications();
            var context = new FakeContext
            {
                GameRepo = new MoonLauncher.Core.Game.GameRepo(Path.Combine(_dir, "game")),
                Tasks = new TaskService(new Settings(Path.Combine(_dir, "tasks.json"))),
                Notifications = notifications,
                Shell = new NoopShell()
            };
            var vm = new BedrockDownloadViewModel(context, runtime);
            vm.OnBedrockSectionEntered();
            for (int i = 0; i < 100 && vm.BedrockRows.Count == 0; i++) await Task.Delay(20);
            Assert.NotEmpty(vm.BedrockRows);

            BedrockDownloadViewModel.BedrockUnifiedRowViewModel target = vm.BedrockRows[0];
            var toasts = new List<string>();
            vm.ToastRequested += message => toasts.Add(message);
            var method = typeof(BedrockDownloadViewModel).GetMethod("RunUnifiedRowPipelineAsync", BindingFlags.Instance | BindingFlags.NonPublic);

            await (Task)method.Invoke(vm, new object[] { target });
            Assert.True(await WaitUntilAsync(() => runtime.DownloadCalls >= 1 && !vm.IsBedrockTaskBusy));
            Assert.Contains("boom-network", vm.BedrockStatusText);
            Assert.Contains(toasts, t => t != null && t.Contains("boom-network"));

            await (Task)method.Invoke(vm, new object[] { target });
            Assert.True(await WaitUntilAsync(() => runtime.DownloadCalls >= 2 && !vm.IsBedrockTaskBusy));
            Assert.Equal(2, runtime.DownloadCalls);
        }

        private static async Task<bool> WaitUntilAsync(Func<bool> condition)
        {
            for (int i = 0; i < 250; i++)
            {
                if (condition()) return true;
                await Task.Delay(20);
            }
            return condition();
        }

        [Fact]
        public void ExtractLogoUrlPrefersThumbnailAndFallsBackToFullOrEmpty()
        {
            using (var doc1 = System.Text.Json.JsonDocument.Parse("{\"logo\":{\"thumbnailUrl\":\"https://media.forgecdn.net/t.png\",\"url\":\"https://media.forgecdn.net/f.png\"}}"))
            {
                Assert.Equal("https://media.forgecdn.net/t.png", BedrockCommunityViewModel.ExtractLogoUrl(doc1.RootElement));
            }
            using (var doc2 = System.Text.Json.JsonDocument.Parse("{\"logo\":{\"thumbnailUrl\":null,\"url\":\"https://media.forgecdn.net/f.png\"}}"))
            {
                Assert.Equal("https://media.forgecdn.net/f.png", BedrockCommunityViewModel.ExtractLogoUrl(doc2.RootElement));
            }
            using (var doc3 = System.Text.Json.JsonDocument.Parse("{\"name\":\"no logo\"}"))
            {
                Assert.Equal(string.Empty, BedrockCommunityViewModel.ExtractLogoUrl(doc3.RootElement));
            }
        }

        private sealed class RecordingNotifications : INotificationService
        {
            public readonly List<string> Messages = new List<string>();
            public void Show(string title, string message) { Messages.Add(message); }
        }

        private sealed class NoopShell : IShellService
        {
            public void OpenUrl(string url) { }
            public void OpenFolder(string path) { }
            public Task<bool> RegisterProtocolAsync(string scheme) { return Task.FromResult(true); }
            public bool TryMoveToRecycle(string path) { return false; }
        }
    }
}
