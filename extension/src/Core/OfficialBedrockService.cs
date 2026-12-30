using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MoonLauncher.BedrockExtension.Platform;
using PlatformInfo = MoonLauncher.Core.Platform.PlatformInfo;

namespace MoonLauncher.Core.Game.Bedrock
{
    public sealed class OfficialBedrockService
    {
        public const string MinecraftStoreProductId = "9NBLGGH2JHXJ";
        public const string GamingServicesProductId = "9MWPM2CQNLHN";

        private readonly string _managedRoot;
        private readonly IWindowsCommandRunner _runner;

        public OfficialBedrockService(string managedRoot, IWindowsCommandRunner runner = null)
        {
            _managedRoot = string.IsNullOrWhiteSpace(managedRoot) ? string.Empty : Path.GetFullPath(managedRoot);
            _runner = runner ?? new WindowsCommandRunner();
        }

        public async Task<OfficialBedrockStatus> GetStatusAsync(CancellationToken cancellationToken)
        {
            var status = new OfficialBedrockStatus();
            if (!PlatformInfo.IsWindows) return status;

            string script =
                "if (@(Get-AppxPackage -Name 'Microsoft.GamingServices' -ErrorAction SilentlyContinue).Count -gt 0) { 'GS|1' } else { 'GS|0' }; " +
                "$items = @(Get-AppxPackage -Name 'Microsoft.MinecraftUWP' -ErrorAction SilentlyContinue); " +
                "foreach ($p in $items) { " +
                "$app = (Get-AppxPackageManifest -Package $p.PackageFullName -ErrorAction SilentlyContinue).Package.Applications.Application | Select-Object -First 1; " +
                "$appId = [string]$app.Id; if ([string]::IsNullOrWhiteSpace($appId)) { $appId = 'App' }; " +
                "$fullB64 = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes([string]$p.PackageFullName)); " +
                "$locB64 = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes([string]$p.InstallLocation)); " +
                "$dev = if ($p.IsDevelopmentMode) { '1' } else { '0' }; " +
                "[Console]::Out.WriteLine('PKG|' + $p.Version + '|' + $dev + '|' + $p.PackageFamilyName + '|' + $appId + '|' + $fullB64 + '|' + $locB64) }";

            WindowsCommandResult result = await RunPowerShellAsync(script, cancellationToken).ConfigureAwait(false);
            if (result.ExitCode != 0 || string.IsNullOrWhiteSpace(result.StandardOutput)) return status;

            string[] lines = result.StandardOutput.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string line in lines)
            {
                string[] parts = line.Trim().Split('|');
                if (parts.Length == 2 && parts[0] == "GS")
                {
                    status.GamingServicesInstalled = parts[1] == "1";
                    continue;
                }

                if (parts.Length < 7 || parts[0] != "PKG") continue;
                try
                {
                    string fullName = Encoding.UTF8.GetString(Convert.FromBase64String(parts[5]));
                    string location = Encoding.UTF8.GetString(Convert.FromBase64String(parts[6]));
                    bool isDev = parts[2] == "1";
                    bool insideManaged = IsInsideManagedRoot(location);
                    if (isDev && insideManaged) continue;

                    status.HasOfficialStoreVersion = true;
                    status.Version = parts[1];
                    status.PackageFullName = fullName;
                    status.PackageFamilyName = parts[3];
                    status.ApplicationId = string.IsNullOrWhiteSpace(parts[4]) ? "App" : parts[4];
                    status.InstallLocation = location;
                    break;
                }
                catch (FormatException) { }
            }

            return status;
        }

        public Task<bool> LaunchAsync(OfficialBedrockStatus status, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (status == null || !status.HasOfficialStoreVersion || !IsSafeName(status.PackageFamilyName) || !IsSafeName(status.ApplicationId))
            {
                return Task.FromResult(false);
            }

            long code = WindowsShellActivation.OpenAppsFolder(status.PackageFamilyName, status.ApplicationId);
            return Task.FromResult(code > 32);
        }

        public Task<bool> OpenStoreProductAsync(bool gamingServices, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string productId = gamingServices ? GamingServicesProductId : MinecraftStoreProductId;
            long code = WindowsShellActivation.OpenStoreProductPage(productId);
            return Task.FromResult(code > 32);
        }

        private bool IsInsideManagedRoot(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(_managedRoot)) return false;
            try
            {
                string root = Path.GetFullPath(_managedRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string candidate = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                return candidate.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || string.Equals(candidate, root, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private async Task<WindowsCommandResult> RunPowerShellAsync(string body, CancellationToken cancellationToken)
        {
            string script = "$ErrorActionPreference='SilentlyContinue'; $ProgressPreference='SilentlyContinue'; [Console]::OutputEncoding=[Text.Encoding]::UTF8; " + body;
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            return await _runner.RunAsync("powershell.exe", "-NoProfile -NonInteractive -OutputFormat Text -ExecutionPolicy Bypass -EncodedCommand " + encoded, TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
        }

        private static bool IsSafeName(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            foreach (char c in value) if (!char.IsLetterOrDigit(c) && c != '.' && c != '_' && c != '-') return false;
            return true;
        }
    }
}
