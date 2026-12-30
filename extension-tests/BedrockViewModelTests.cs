using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MoonLauncher.BedrockExtension.ViewModels;
using MoonLauncher.Core.Game;
using MoonLauncher.Core.Game.Bedrock;
using MoonLauncher.Core.Settings;
using Xunit;

namespace MoonLauncher.BedrockExtension.Tests
{
    public sealed class BedrockViewModelTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "ml-bedrock-vm-tests", Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
        }

        [Fact]
        public void DownloadFiltersCapsulesAndSearchNarrowUnifiedRows()
        {
            var service = new FakeBedrockRuntimeService
            {
                UnifiedCatalog = new List<UnifiedBedrockCatalogItem>
                {
                    new UnifiedBedrockCatalogItem { Version = "1.21.0", Channel = "release", PackageKind = "UWP", UpdateId = "12345678abcdef" },
                    new UnifiedBedrockCatalogItem { Version = "1.21.1", Channel = "preview", PackageKind = "GDK", DownloadUrl = "https://cdn.test/p.zip" },
                    new UnifiedBedrockCatalogItem { Version = "1.21.2", Channel = "beta", PackageKind = "GDK", DownloadUrl = "https://cdn.test/b.zip" },
                },
            };
            var vm = new BedrockDownloadViewModel(new FakeContext { GameRepo = new GameRepo(_dir) }, service);

            Assert.Equal(new[] { "release", "preview", "beta", "all" }, vm.BedrockTypeFilters.Select(f => f.Value).ToArray());
            Assert.Equal("release", vm.SelectedBedrockTypeFilter.Value);
            Assert.Single(vm.BedrockRows);
            Assert.Equal("1.21.0", vm.BedrockRows[0].Version);

            var preview = vm.BedrockTypeFilters.First(f => f.Value == "preview");
            vm.SelectedBedrockTypeFilter = preview;
            Assert.True(preview.IsSelected);
            Assert.False(vm.BedrockTypeFilters.First(f => f.Value == "release").IsSelected);
            Assert.Single(vm.BedrockRows);
            Assert.Equal("1.21.1", vm.BedrockRows[0].Version);

            vm.BedrockSearchText = "1.21";
            Assert.Single(vm.BedrockRows);
            vm.BedrockSearchText = "no-such-version";
            Assert.Empty(vm.BedrockRows);
            Assert.False(vm.HasBedrockRows);
        }

        [Fact]
        public void DownloadLocalUwpMatchesCatalogByDirectorySuffixWithoutDuplicates()
        {
            string matchedDir = Path.Combine(_dir, "MinecraftUWP-12345678");
            var matched = new BedrockPackageInfo { Version = "1.21.0.9", Channel = "release", DirectoryPath = matchedDir };
            var orphan = new BedrockPackageInfo { Version = "1.19.0", Channel = "release", DirectoryPath = Path.Combine(_dir, "MinecraftUWP-99999999") };
            var service = new FakeBedrockRuntimeService
            {
                UnifiedCatalog = new List<UnifiedBedrockCatalogItem>
                {
                    new UnifiedBedrockCatalogItem { Version = "1.21.0", Channel = "release", PackageKind = "UWP", UpdateId = "12345678abcdef" },
                },
                InstalledPackages = new List<BedrockPackageInfo> { matched, orphan },
            };
            var vm = new BedrockDownloadViewModel(new FakeContext { GameRepo = new GameRepo(_dir) }, service);

            Assert.Equal(2, vm.BedrockRows.Count);
            var catalogRow = Assert.Single(vm.BedrockRows, r => r.Version == "1.21.0");
            Assert.True(catalogRow.IsLocal);
            Assert.Same(matched, catalogRow.LocalUwp);
            Assert.Single(vm.BedrockRows, r => ReferenceEquals(r.LocalUwp, matched));
            Assert.Single(vm.BedrockRows, r => ReferenceEquals(r.LocalUwp, orphan));
        }

        [Fact]
        public void LaunchModeWithoutPackagesStaysInactiveEvenWhenSavedBedrock()
        {
            string settingsPath = Path.Combine(_dir, "settings-empty.json");
            var settings = new Settings(settingsPath);
            settings.Set("home.launchEdition", "bedrock");
            var service = new FakeBedrockRuntimeService();
            var vm = new BedrockLaunchModeViewModel(new FakeContext { GameRepo = new GameRepo(_dir), Settings = settings }, service);

            Assert.False(vm.HasTargets);
            Assert.False(vm.IsActive);
            Assert.Null(vm.SelectedHomeBedrockPackage);

            vm.ToggleCommand.Execute(null);
            vm.ActivateBedrock();
            Assert.False(vm.IsActive);
        }

        [Fact]
        public void LaunchModeWithPackagesTogglesAndPersistsEdition()
        {
            string settingsPath = Path.Combine(_dir, "settings-installed.json");
            var settings = new Settings(settingsPath);
            settings.Set("home.launchEdition", "bedrock");
            var service = new FakeBedrockRuntimeService
            {
                InstalledPackages = new List<BedrockPackageInfo>
                {
                    new BedrockPackageInfo { Version = "1.21.114.1", Channel = "release", DirectoryPath = Path.Combine(_dir, "pkg1") },
                },
            };
            var vm = new BedrockLaunchModeViewModel(new FakeContext { GameRepo = new GameRepo(_dir), Settings = settings }, service);

            Assert.True(vm.HasTargets);
            Assert.True(vm.IsActive);
            Assert.NotNull(vm.SelectedHomeBedrockPackage);

            vm.ToggleCommand.Execute(null);
            Assert.False(vm.IsActive);
            Assert.Equal("java", settings.GetString("home.launchEdition", "java"));

            vm.ToggleCommand.Execute(null);
            Assert.True(vm.IsActive);
            Assert.Equal("bedrock", settings.GetString("home.launchEdition", "java"));
        }
    }
}
