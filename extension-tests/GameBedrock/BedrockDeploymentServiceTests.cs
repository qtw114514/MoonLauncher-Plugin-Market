using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MoonLauncher.Core.Game.Bedrock;
using MoonLauncher.BedrockExtension.Platform;
using MoonLauncher.Core.Platform;
using Xunit;

namespace MoonLauncher.Tests.Game.Bedrock
{
    public sealed class BedrockDeploymentServiceTests
    {
        private sealed class FakeWindowsCommandRunner : IWindowsCommandRunner
        {
            public List<string> Scripts { get; } = new List<string>();
            public List<KeyValuePair<string, string>> Elevated { get; } = new List<KeyValuePair<string, string>>();
            public Func<string, WindowsCommandResult> ScriptHandler { get; set; }
            public Action<string, string> OnElevated { get; set; }

            public Task<WindowsCommandResult> RunAsync(string fileName, string arguments, TimeSpan timeout, CancellationToken cancellationToken)
            {
                const string marker = "-EncodedCommand ";
                int index = arguments.IndexOf(marker, StringComparison.Ordinal);
                string script = string.Empty;
                if (index >= 0)
                {
                    string b64 = arguments.Substring(index + marker.Length).Trim();
                    script = Encoding.Unicode.GetString(Convert.FromBase64String(b64));
                }

                Scripts.Add(script);
                WindowsCommandResult result = ScriptHandler != null
                    ? ScriptHandler(script)
                    : new WindowsCommandResult(0, string.Empty, string.Empty);
                return Task.FromResult(result);
            }

            public Task<WindowsCommandResult> RunElevatedAsync(string fileName, string arguments, TimeSpan timeout, CancellationToken cancellationToken)
            {
                Elevated.Add(new KeyValuePair<string, string>(fileName, arguments));
                if (OnElevated != null)
                {
                    OnElevated(fileName, arguments);
                }

                return Task.FromResult(new WindowsCommandResult(0, string.Empty, string.Empty));
            }
        }

        [Fact]
        public void PathBoundaryRequiresSeparator()
        {
            Assert.True(BedrockDeploymentService.IsPathUnderRoot("/x/root", "/x/root/pkg"));
            Assert.False(BedrockDeploymentService.IsPathUnderRoot("/x/root", "/x/root2/pkg"));
        }

        [Fact]
        public void RegistrationScriptUsesSafeRemovalAndErrorHandling()
        {
            string script = BedrockDeploymentService.BuildRegistrationScript("Microsoft.MinecraftWindowsBeta", @"C:\pkg\AppxManifest.xml", @"C:\store\pkg", "App", @"C:\store");
            Assert.Contains("-ErrorAction Stop", script);
            Assert.Contains("-PreserveApplicationData", script);
            Assert.Contains("Remove-AppxPackage", script);
            Assert.Contains("Test-Managed", script);
            Assert.DoesNotContain("RemoveForAllUsers", script);
        }

        [Fact]
        public async Task ConflictThrowsWithoutRemovingPackages()
        {
            if (!PlatformInfo.IsWindows) return;
            string root = CreateTempDirectory();
            try
            {
                string pkgDir = Path.Combine(root, "pkg");
                Directory.CreateDirectory(pkgDir);
                string manifest = WriteManifest(pkgDir, "Contoso.Bedrock");
                var runner = new FakeWindowsCommandRunner();
                runner.ScriptHandler = script =>
                {
                    if (script.Contains("Select-Object Name,PackageFullName"))
                    {
                        return new WindowsCommandResult(0, "{\"PackageFullName\":\"Contoso.Bedrock_1.0_x64__abc\",\"PackageFamilyName\":\"Contoso.Bedrock_abc\",\"InstallLocation\":\"C:\\\\Program Files\\\\WindowsApps\\\\store\",\"IsDevelopmentMode\":false}", string.Empty);
                    }

                    return new WindowsCommandResult(0, string.Empty, string.Empty);
                };
                var service = new BedrockDeploymentService(root, runner) { DeveloperModeProbe = () => true };
                var package = new BedrockPackageInfo { IdentityName = "Contoso.Bedrock", DirectoryPath = pkgDir, ManifestPath = manifest, Version = "1.0.0" };

                BedrockException ex = await Assert.ThrowsAsync<BedrockException>(() => service.ActivatePackageAsync(package, false, null, null, CancellationToken.None));
                Assert.Equal(BedrockErrorCode.OfficialPackageConflict, ex.Code);
                Assert.DoesNotContain(runner.Scripts, s => s.Contains("Remove-AppxPackage"));
                Assert.DoesNotContain(runner.Scripts, s => s.Contains("-Register $manifest"));
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        [Theory]
        [InlineData(42, "BEDROCK_ERROR: 0x80073CF6 failure")]
        [InlineData(0, "BEDROCK_ERROR: 0x80073CF6 reported without exit code")]
        public async Task RegistrationFailureRollsBackAndThrowsDeploymentFailed(int exitCode, string stderr)
        {
            if (!PlatformInfo.IsWindows) return;
            string root = CreateTempDirectory();
            try
            {
                string pkgDir = Path.Combine(root, "pkg");
                string oldDir = Path.Combine(root, "old");
                Directory.CreateDirectory(pkgDir);
                Directory.CreateDirectory(oldDir);
                string manifest = WriteManifest(pkgDir, "Contoso.Bedrock");
                File.WriteAllText(Path.Combine(oldDir, "AppxManifest.xml"), "<manifest />");
                var runner = new FakeWindowsCommandRunner();
                bool firstRegister = true;
                runner.ScriptHandler = script =>
                {
                    if (script.Contains("Select-Object Name,PackageFullName"))
                    {
                        return new WindowsCommandResult(0, "{\"PackageFullName\":\"Contoso.Bedrock_dev\",\"PackageFamilyName\":\"Contoso.Bedrock_abc\",\"InstallLocation\":\"" + EscapeJson(oldDir) + "\",\"IsDevelopmentMode\":true}", string.Empty);
                    }

                    if (script.Contains("-Register $manifest"))
                    {
                        if (firstRegister)
                        {
                            firstRegister = false;
                            return new WindowsCommandResult(exitCode, string.Empty, stderr);
                        }

                        return new WindowsCommandResult(0, "{\"PackageFamilyName\":\"Contoso.Bedrock_abc\",\"PackageFullName\":\"Contoso.Bedrock_new\",\"InstallLocation\":\"" + EscapeJson(pkgDir) + "\"}", string.Empty);
                    }

                    return new WindowsCommandResult(0, string.Empty, string.Empty);
                };
                var service = new BedrockDeploymentService(root, runner) { DeveloperModeProbe = () => true };
                var package = new BedrockPackageInfo { IdentityName = "Contoso.Bedrock", DirectoryPath = pkgDir, ManifestPath = manifest, Version = "1.0.0" };

                BedrockException ex = await Assert.ThrowsAsync<BedrockException>(() => service.ActivatePackageAsync(package, false, null, null, CancellationToken.None));
                Assert.Equal(BedrockErrorCode.DeploymentFailed, ex.Code);
                Assert.True(ex.Detail.Length <= 240);
                Assert.Contains(runner.Scripts, s => s.Contains("-Register $m") && s.Contains(Convert.ToBase64String(Encoding.UTF8.GetBytes(Path.Combine(oldDir, "AppxManifest.xml")))));
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        [Fact]
        public async Task EnableDeveloperModeInvokesElevatedRegAdd()
        {
            if (!PlatformInfo.IsWindows) return;
            bool enabled = false;
            var runner = new FakeWindowsCommandRunner();
            runner.OnElevated = (file, args) => { enabled = true; };
            var service = new BedrockDeploymentService(CreateTempDirectory(), runner) { DeveloperModeProbe = () => enabled };
            await service.EnableDeveloperModeAsync(CancellationToken.None);
            Assert.Single(runner.Elevated);
            Assert.Equal("reg.exe", runner.Elevated[0].Key);
            Assert.Contains("AllowDevelopmentWithoutDevLicense", runner.Elevated[0].Value);
            Assert.Contains("/t REG_DWORD /d 1 /f", runner.Elevated[0].Value);
        }

        [Fact]
        public void JunctionLifecyclePreservesTargetContents()
        {
            if (!PlatformInfo.IsWindows) return;
            string root = CreateTempDirectory();
            string target = Path.Combine(root, "target");
            string link = Path.Combine(root, "link");
            Directory.CreateDirectory(target);
            File.WriteAllText(Path.Combine(target, "marker.txt"), "keep");
            try
            {
                WindowsJunction.Create(link, target);
                Assert.True(WindowsJunction.IsJunction(link));
                WindowsJunction.Remove(link);
                Assert.False(Directory.Exists(link));
                Assert.False(WindowsJunction.IsJunction(link));
                Assert.True(File.Exists(Path.Combine(target, "marker.txt")));
            }
            finally
            {
                if (WindowsJunction.IsJunction(link))
                {
                    WindowsJunction.Remove(link);
                }

                Directory.Delete(root, true);
            }
        }

        [Fact]
        public void AppsFolderShellPathUsesNamespaceBackslash()
        {
            Assert.Equal("shell:AppsFolder\\Fam!App", MoonLauncher.BedrockExtension.Platform.WindowsShellActivation.BuildAppsFolderPath("Fam", "App"));
        }

        private static string WriteManifest(string directory, string identity)
        {
            string path = Path.Combine(directory, "AppxManifest.xml");
            File.WriteAllText(path, "<Package xmlns=\"http://schemas.microsoft.com/appx/manifest/foundation/windows10\"><Identity Name=\"" + identity + "\" Publisher=\"CN=Contoso\" Version=\"1.0.0.0\" /><Applications><Application Id=\"App\" Executable=\"app.exe\" EntryPoint=\"Windows.App\" /></Applications></Package>");
            return path;
        }

        private static string EscapeJson(string value)
        {
            return value.Replace("\\", "\\\\");
        }

        private static string CreateTempDirectory()
        {
            string path = Path.Combine(Path.GetTempPath(), "ml-bedrock-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            return path;
        }
    }
}
