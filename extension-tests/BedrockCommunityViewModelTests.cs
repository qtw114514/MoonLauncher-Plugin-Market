using System;
using System.IO;
using System.Reflection;
using MoonLauncher.BedrockExtension.ViewModels;
using MoonLauncher.Core.Game;
using Xunit;

namespace MoonLauncher.BedrockExtension.Tests
{
    public sealed class BedrockCommunityViewModelTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "ml-bedrock-community-tests", Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
        }

        [Theory]
        [InlineData("addon.mcpack", true)]
        [InlineData("skin.MCADDON", true)]
        [InlineData("map.mcworld", true)]
        [InlineData("mod.zip", false)]
        [InlineData("plugin.dll", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void PackExtensionFilterAcceptsOnlyBedrockPackages(string fileName, bool expected)
        {
            var method = typeof(BedrockCommunityViewModel).GetMethod("IsPackExtension", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.NotNull(method);
            Assert.Equal(expected, (bool)method.Invoke(null, new object[] { fileName }));
        }

        [Fact]
        public void CategoriesAndItemMappingExposeExpectedMetadata()
        {
            var context = new FakeContext { GameRepo = new GameRepo(_dir) };
            var vm = new BedrockCommunityViewModel(context);

            Assert.Equal(4, vm.Categories.Count);
            Assert.Equal(4984, vm.Categories[0].ClassId);
            Assert.Null(vm.Categories[0].CategoryId);
            Assert.Equal(6929, vm.Categories[1].ClassId);
            Assert.Null(vm.Categories[1].CategoryId);
            Assert.Equal(6913, vm.Categories[2].ClassId);
            Assert.Equal(6929, vm.Categories[3].ClassId);
            Assert.Equal(6939, vm.Categories[3].CategoryId);
            Assert.Equal(Path.Combine(_dir, "bedrock", "imports"), vm.ImportsDirectory);

            var item = new BedrockCommunityItemViewModel(vm, "42", "Addon", null, null, 12345);
            Assert.Equal(string.Empty, item.Author);
            Assert.Equal(string.Empty, item.Summary);
            Assert.False(string.IsNullOrEmpty(item.DownloadLabel));
            item.IsDownloading = true;
            Assert.True(item.IsDownloading);
            Assert.False(vm.DownloadCommand.CanExecute(item));
            item.IsDownloading = false;
            Assert.True(vm.DownloadCommand.CanExecute(item));
        }
    }
}
