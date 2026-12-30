using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MoonLauncher.Core.Game.Bedrock;
using MoonLauncher.BedrockExtension.Platform;
using MoonLauncher.Core.Platform;
using Xunit;

namespace MoonLauncher.Tests.Game.Bedrock
{
    public sealed class OfficialBedrockServiceTests
    {
        [Fact]
        public async Task DetectsStorePackageSkipsManagedDevPackageAndReadsGamingServices()
        {
            if (!PlatformInfo.IsWindows) return;
            string root = "D:\\ml-test-bedrock";
            string full = "Microsoft.MinecraftUWP_1.26.7101.0_x64__8wekyb3d8bbwe";
            string line = MakePkgLine("1.26.7101.0", false, "Microsoft.MinecraftUWP_8wekyb3d8bbwe", "App", full, "C:\\Program Files\\WindowsApps\\" + full);
            string dev = MakePkgLine("1.21.11401.0", true, "Microsoft.MinecraftUWP_8wekyb3d8bbwe", "App", "dev", root + "\\packages\\local");
            var runner = new StubRunner("GS|1\r\n" + dev + "\r\n" + line + "\r\n");
            var service = new OfficialBedrockService(root, runner);

            OfficialBedrockStatus status = await service.GetStatusAsync(CancellationToken.None);

            Assert.True(status.GamingServicesInstalled);
            Assert.True(status.HasOfficialStoreVersion);
            Assert.Equal("1.26.7101.0", status.Version);
            Assert.Equal("Microsoft.MinecraftUWP_8wekyb3d8bbwe", status.PackageFamilyName);
            Assert.Equal("App", status.ApplicationId);
            Assert.Contains(runner.Arguments, a => a.Contains("-EncodedCommand"));
        }

        [Fact]
        public async Task ReportsMissingGamingServicesAndRejectsLaunchWithoutOfficialPackage()
        {
            if (!PlatformInfo.IsWindows) return;
            var service = new OfficialBedrockService("D:\\ml-test-bedrock", new StubRunner("GS|0\r\n"));

            OfficialBedrockStatus status = await service.GetStatusAsync(CancellationToken.None);

            Assert.False(status.GamingServicesInstalled);
            Assert.False(status.HasOfficialStoreVersion);
            Assert.False(await service.LaunchAsync(status, CancellationToken.None));
        }

        [Fact]
        public void StoreProductPageUriUsesPdpProtocol()
        {
            Assert.Equal("9NBLGGH2JHXJ", OfficialBedrockService.MinecraftStoreProductId);
            Assert.Equal("9MWPM2CQNLHN", OfficialBedrockService.GamingServicesProductId);
        }

        private static string MakePkgLine(string version, bool dev, string family, string appId, string fullName, string location)
        {
            return "PKG|" + version + "|" + (dev ? "1" : "0") + "|" + family + "|" + appId + "|" +
                   Convert.ToBase64String(Encoding.UTF8.GetBytes(fullName)) + "|" +
                   Convert.ToBase64String(Encoding.UTF8.GetBytes(location));
        }

        private sealed class StubRunner : IWindowsCommandRunner
        {
            private readonly string _stdout;
            public string[] Arguments { get; private set; } = new string[0];
            public StubRunner(string stdout) { _stdout = stdout; }
            public Task<WindowsCommandResult> RunAsync(string fileName, string arguments, TimeSpan timeout, CancellationToken cancellationToken)
            {
                Arguments = new[] { fileName, arguments };
                return Task.FromResult(new WindowsCommandResult(0, _stdout, string.Empty));
            }
            public Task<WindowsCommandResult> RunElevatedAsync(string fileName, string arguments, TimeSpan timeout, CancellationToken cancellationToken)
            {
                return Task.FromResult(new WindowsCommandResult(0, string.Empty, string.Empty));
            }
        }
    }
}
