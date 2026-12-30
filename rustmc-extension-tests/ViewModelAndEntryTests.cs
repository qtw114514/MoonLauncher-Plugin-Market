using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using MoonLauncher.ViewModels.Ui.Plugins;
using MoonLauncher.RustMcExtension.Core;
using MoonLauncher.RustMcExtension.ViewModels;
using Xunit;

namespace MoonLauncher.RustMcExtension.Tests
{
    public class ViewModelAndEntryTests
    {
        private static RustMcReleaseItem Remote(string tag, string channel, string mc) =>
            new RustMcReleaseItem { Tag = tag, Channel = channel, McVersion = mc, Version = mc, Title = tag.StartsWith("nightly") ? "Nightly 2026-12-29 · fbf1ec3" : "Release " + tag };

        [Fact]
        public void RebuildRows_MergesLocalAndRemoteByTagWithMcTitlesAndDefaultAllFilter()
        {
            var remote1 = Remote("nightly-2026-12-29-fbf1ec3", "preview", "26.4.1");
            var remote2 = Remote("v2026.10.13", "release", "26.0");
            var service = new FakeRustMcRuntimeService
            {
                Cached = new List<RustMcReleaseItem> { remote1, remote2 },
                Installed = new List<RustMcLocalPackage>
                {
                    new RustMcLocalPackage { Tag = "nightly-2026-12-29-fbf1ec3", Version = "26.4.1", McVersion = "26.4.1" },
                    new RustMcLocalPackage { Tag = "nightly-2026-12-01-aaaabbbb", Version = "26.3", McVersion = "26.3" }
                }
            };
            string root = CoreRuntimeTests.TempRoot();
            try
            {
                var vm = new RustMcDownloadViewModel(new FakeContext(root), service);
                Assert.Equal("all", vm.SelectedRustMcTypeFilter.Value);
                Assert.Equal(3, vm.RustMcRows.Count);
                RustMcRowViewModel localRow = vm.RustMcRows.First(r => r.Item.Tag == "nightly-2026-12-29-fbf1ec3");
                Assert.True(localRow.IsLocal);
                Assert.Contains("Rust MC 26.4.1", localRow.Version);
                Assert.DoesNotContain("0.2", localRow.Version);
                Assert.Equal(L.Plugin.Launch, localRow.ActionText);
                Assert.Contains(L.Plugin.LocalBadge, localRow.SubtitleText);
                RustMcRowViewModel remoteRow = vm.RustMcRows.First(r => r.Item.Tag == "v2026.10.13");
                Assert.False(remoteRow.IsLocal);
                Assert.Equal(L.Plugin.Download, remoteRow.ActionText);

                vm.SelectedRustMcTypeFilter = vm.RustMcTypeFilters.First(f => f.Value == "release");
                Assert.DoesNotContain(vm.RustMcRows, r => r.Item.Tag.StartsWith("nightly-2026-12-29", StringComparison.Ordinal));
                vm.SelectedRustMcTypeFilter = vm.RustMcTypeFilters.First(f => f.Value == "preview");
                Assert.Contains(vm.RustMcRows, r => r.Item.Tag == "nightly-2026-12-29-fbf1ec3");
            }
            finally { Directory.Delete(root, true); }
        }

        [Fact]
        public void HeaderSearch_FiltersByVersionAndTag()
        {
            var service = new FakeRustMcRuntimeService
            {
                Cached = new List<RustMcReleaseItem>
                {
                    Remote("nightly-2026-12-29-fbf1ec3", "preview", "26.4.1"),
                    Remote("v2026.10.13", "release", "26.0")
                }
            };
            string root = CoreRuntimeTests.TempRoot();
            try
            {
                var vm = new RustMcDownloadViewModel(new FakeContext(root), service);
                Assert.Equal(2, vm.RustMcRows.Count);
                vm.HeaderSearchText = "2026.10.13";
                Assert.Single(vm.RustMcRows);
                Assert.False(vm.IsEmpty);
                vm.HeaderSearchText = "zzz-none";
                Assert.True(vm.IsEmpty);
            }
            finally { Directory.Delete(root, true); }
        }

        [Fact]
        public void LaunchModeToggle_RequiresTargetsAndPersistsState()
        {
            var service = new FakeRustMcRuntimeService();
            string root = CoreRuntimeTests.TempRoot();
            try
            {
                var ctx = new FakeContext(root);
                var vm = new RustMcLaunchModeViewModel(ctx, service);
                Assert.False(vm.HasTargets);
                vm.ToggleCommand.Execute(null);
                Assert.False(vm.IsActive);
                service.Installed.Add(new RustMcLocalPackage { Version = "0.2.16", Tag = "launcher@0.2.163" });
                vm.RefreshCommand.Execute(null);
                vm.ToggleCommand.Execute(null);
                Assert.True(vm.IsActive);
                Assert.Equal(L.Plugin.HomeJavaTab, vm.ToggleLabel);
                var vm2 = new RustMcLaunchModeViewModel(ctx, service);
                Assert.True(vm2.IsActive);
            }
            finally { Directory.Delete(root, true); }
        }

        [Fact]
        public void Localization_ChineseAndEnglishKeysMatchAndAreReadable()
        {
            var assembly = typeof(L).Assembly;
            using var zh = new StreamReader(assembly.GetManifestResourceStream("MoonLauncher.RustMcExtension.Localization.Strings.zh-CN.json"));
            using var en = new StreamReader(assembly.GetManifestResourceStream("MoonLauncher.RustMcExtension.Localization.Strings.en-US.json"));
            var zhKeys = System.Text.Json.JsonDocument.Parse(zh.ReadToEnd()).RootElement.EnumerateObject().Select(p => p.Name).OrderBy(x => x).ToList();
            var enKeys = System.Text.Json.JsonDocument.Parse(en.ReadToEnd()).RootElement.EnumerateObject().Select(p => p.Name).OrderBy(x => x).ToList();
            Assert.Equal(zhKeys, enKeys);
            Assert.False(string.IsNullOrWhiteSpace(L.Plugin.AccountHint));
            Assert.False(string.IsNullOrWhiteSpace(L.Plugin.ErrorNotWindows));
        }

        [AvaloniaFact]
        public void EntryInitialize_BuildsNativeViewsSectionsAndLaunchMode()
        {
            string root = CoreRuntimeTests.TempRoot();
            try
            {
                if (!Avalonia.Application.Current.Resources.ContainsKey("VersionItemTheme"))
                {
                    Avalonia.Application.Current.Resources["VersionItemTheme"] = new Avalonia.Styling.ControlTheme(typeof(ListBoxItem));
                }
                var entry = new RustMcExtensionEntry();
                entry.Initialize(new FakeContext(root));
                Assert.Equal("ml-official-rustmc", entry.PluginId);
                Assert.Single(entry.DownloadSections);
                IInProcessL1DownloadSection primary = entry.DownloadSections[0];
                Assert.Equal("rustmc", primary.Key);
                Assert.IsAssignableFrom<UserControl>(primary.View);
                Assert.IsAssignableFrom<UserControl>(primary.HeaderView);
                Assert.Equal(3, primary.ResourceSections.Count);
                Assert.IsAssignableFrom<UserControl>(primary.ResourceSections[0].View);
                Assert.NotSame(primary.ResourceSections[0].View, primary.ResourceSections[1].View);
                Assert.NotSame(primary.ResourceSections[1].View, primary.ResourceSections[2].View);
                Assert.Contains("rustmc-mods", primary.ResourceSections.Select(s => s.Key));
                Assert.Contains("rustmc-shaders", primary.ResourceSections.Select(s => s.Key));
                Assert.Contains("rustmc-resourcepacks", primary.ResourceSections.Select(s => s.Key));
                Assert.NotNull(entry.LaunchMode);
                Assert.IsAssignableFrom<UserControl>(entry.LaunchMode.ListView);
                Assert.False(string.IsNullOrWhiteSpace(entry.LaunchMode.ToggleLabel));
            }
            finally { try { Directory.Delete(root, true); } catch { } }
        }
    }
}
