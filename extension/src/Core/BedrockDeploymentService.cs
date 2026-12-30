using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MoonLauncher.Core.Json;
using MoonLauncher.Core.Logging;
using MoonLauncher.BedrockExtension.Platform;
using PlatformInfo = MoonLauncher.Core.Platform.PlatformInfo;

namespace MoonLauncher.Core.Game.Bedrock
{
    public sealed class BedrockDeploymentService
    {
        private const string UnlockKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock";
        private const string UnlockValueName = "AllowDevelopmentWithoutDevLicense";
        private static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(3);
        private static readonly SemaphoreSlim DeploymentLock = new SemaphoreSlim(1, 1);
        private static readonly Regex SafeNameRegex = new Regex("^[A-Za-z0-9._-]+$", RegexOptions.Compiled);
        private readonly string _storageRoot;
        private readonly IWindowsCommandRunner _runner;
        private readonly Func<string, string, CancellationToken, Task<long>> _shellLaunch;

        internal Func<bool> DeveloperModeProbe { get; set; }

        public BedrockDeploymentService(string storageRoot, IWindowsCommandRunner runner = null, Func<string, string, CancellationToken, Task<long>> shellLaunch = null)
        {
            if (string.IsNullOrWhiteSpace(storageRoot))
            {
                throw new ArgumentException("Storage root is required", nameof(storageRoot));
            }

            _storageRoot = Path.GetFullPath(storageRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            _runner = runner ?? new WindowsCommandRunner();
            _shellLaunch = shellLaunch ?? (runner == null
                ? new Func<string, string, CancellationToken, Task<long>>((f, a, ct) => { ct.ThrowIfCancellationRequested(); return Task.FromResult(MoonLauncher.BedrockExtension.Platform.WindowsShellActivation.OpenAppsFolder(f, a)); })
                : LaunchViaRunnerForTestsAsync);
        }

        private async Task<long> LaunchViaRunnerForTestsAsync(string family, string applicationId, CancellationToken cancellationToken)
        {
            WindowsCommandResult result = await _runner.RunAsync("cmd.exe", "/c start \"\" \"" + MoonLauncher.BedrockExtension.Platform.WindowsShellActivation.BuildAppsFolderPath(family, applicationId) + "\"", TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
            return result.ExitCode == 0 && result.Started ? 42 : Math.Max(1, Math.Abs(result.ExitCode));
        }

        internal static bool IsPathUnderRoot(string root, string candidate)
        {
            if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(candidate))
            {
                return false;
            }

            try
            {
                string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string fullCandidate = Path.GetFullPath(candidate).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (string.Equals(fullRoot, fullCandidate, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                string prefix = fullRoot + Path.DirectorySeparatorChar;
                return fullCandidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return false;
            }
        }

        public bool IsDeveloperModeEnabled()
        {
            if (DeveloperModeProbe != null)
            {
                return DeveloperModeProbe();
            }

            if (!PlatformInfo.IsWindows)
            {
                return false;
            }

            try
            {
                WindowsCommandResult result = _runner.RunAsync("reg.exe", "query \"HKLM\\" + UnlockKeyPath + "\" /v " + UnlockValueName, TimeSpan.FromSeconds(10), CancellationToken.None).GetAwaiter().GetResult();
                if (result == null || result.ExitCode != 0 || string.IsNullOrEmpty(result.StandardOutput))
                {
                    return false;
                }

                string[] lines = result.StandardOutput.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (string line in lines)
                {
                    if (line.IndexOf(UnlockValueName, StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        continue;
                    }

                    int hexIndex = line.IndexOf("0x", StringComparison.OrdinalIgnoreCase);
                    int value;
                    if (hexIndex >= 0 && int.TryParse(line.Substring(hexIndex + 2).Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value))
                    {
                        return value == 1;
                    }
                }
            }
            catch (Exception)
            {
            }

            return false;
        }

        public async Task<BedrockDeploymentStatus> GetStatusAsync(string identityName, CancellationToken cancellationToken)
        {
            var status = new BedrockDeploymentStatus { DeveloperModeEnabled = IsDeveloperModeEnabled() };
            if (!PlatformInfo.IsWindows || !IsSafeName(identityName))
            {
                return status;
            }

            string script = "$ErrorActionPreference='Stop'; Get-AppxPackage -Name '" + identityName + "' -ErrorAction Stop | Select-Object Name,PackageFullName,PackageFamilyName,InstallLocation,Version,IsDevelopmentMode | ConvertTo-Json -Compress -Depth 3";
            WindowsCommandResult result = await RunPowerShellAsync(script, DefaultTimeout, cancellationToken).ConfigureAwait(false);
            if (result.ExitCode != 0 || string.IsNullOrWhiteSpace(result.StandardOutput))
            {
                if (result.ExitCode != 0)
                {
                    throw new BedrockException(BedrockErrorCode.DeploymentFailed, ExtractDetail(result.StandardError, result.StandardOutput));
                }

                return status;
            }

            JNode parsed;
            try
            {
                parsed = JNode.Parse(ExtractJson(result.StandardOutput));
            }
            catch (Exception ex)
            {
                throw new BedrockException(BedrockErrorCode.DeploymentFailed, ShortDetail(ex.Message), ex);
            }

            var items = new List<JNode>();
            if (parsed.Type == JNodeType.Array)
            {
                for (int i = 0; i < parsed.Count; i++)
                {
                    items.Add(parsed.Get(i));
                }
            }
            else if (parsed.Type == JNodeType.Object)
            {
                items.Add(parsed);
            }

            JNode preferred = null;
            foreach (JNode item in items)
            {
                bool dev = ReadBool(item, "IsDevelopmentMode");
                string location = ReadString(item, "InstallLocation");
                bool inRoot = IsPathUnderRoot(_storageRoot, location);
                if (!dev || !inRoot)
                {
                    status.HasConflictingPackage = true;
                }
                else
                {
                    status.IsManagedRegistration = true;
                }

                if (preferred == null || (dev && !ReadBool(preferred, "IsDevelopmentMode")))
                {
                    preferred = item;
                }
            }

            if (preferred != null)
            {
                status.CurrentPackageFullName = ReadString(preferred, "PackageFullName");
                status.CurrentInstallLocation = ReadString(preferred, "InstallLocation");
                status.CurrentPackageFamilyName = ReadString(preferred, "PackageFamilyName");
            }

            return status;
        }

        public async Task EnableDeveloperModeAsync(CancellationToken cancellationToken)
        {
            if (!PlatformInfo.IsWindows)
            {
                throw new BedrockException(BedrockErrorCode.NotWindows);
            }

            if (IsDeveloperModeEnabled())
            {
                return;
            }

            string args = "add \"HKLM\\" + UnlockKeyPath + "\" /v " + UnlockValueName + " /t REG_DWORD /d 1 /f";
            WindowsCommandResult result = await _runner.RunElevatedAsync("reg.exe", args, TimeSpan.FromMinutes(3), cancellationToken).ConfigureAwait(false);
            for (int i = 0; i < 30; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (IsDeveloperModeEnabled())
                {
                    return;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken).ConfigureAwait(false);
            }

            throw new BedrockException(BedrockErrorCode.DeveloperModeRequired, result.Started ? "reg.exe exit " + result.ExitCode : ShortDetail(result.StandardError));
        }

        public async Task ActivatePackageAsync(BedrockPackageInfo package, bool sharedSaves, IList<string> localDependencyPaths, IProgress<string> stage, CancellationToken cancellationToken, bool launchAfter = true)
        {
            if (!PlatformInfo.IsWindows)
            {
                throw new BedrockException(BedrockErrorCode.NotWindows);
            }

            if (package == null || string.IsNullOrWhiteSpace(package.ManifestPath) || !File.Exists(package.ManifestPath))
            {
                throw new BedrockException(BedrockErrorCode.DeploymentFailed, "Manifest not found");
            }

            if (string.IsNullOrWhiteSpace(package.DirectoryPath) || !Directory.Exists(package.DirectoryPath) || !IsPathUnderRoot(_storageRoot, package.DirectoryPath))
            {
                throw new BedrockException(BedrockErrorCode.DeploymentFailed, "Package directory is outside managed storage");
            }

            if (!IsSafeName(package.IdentityName))
            {
                throw new BedrockException(BedrockErrorCode.DeploymentFailed, "Invalid package identity");
            }

            await DeploymentLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                Report(stage, "developer");
                if (!IsDeveloperModeEnabled())
                {
                    throw new BedrockException(BedrockErrorCode.DeveloperModeRequired);
                }

                BedrockManifestInfo manifest = BedrockPackageManager.ReadManifestInfo(package.ManifestPath);
                if (manifest == null || string.IsNullOrWhiteSpace(manifest.ApplicationId) || !IsSafeName(manifest.ApplicationId))
                {
                    throw new BedrockException(BedrockErrorCode.DeploymentFailed, "Invalid ApplicationId");
                }

                Report(stage, "dependencies");
                await EnsureDependenciesAsync(manifest, localDependencyPaths, cancellationToken).ConfigureAwait(false);

                BedrockDeploymentStatus current = await GetStatusAsync(package.IdentityName, cancellationToken).ConfigureAwait(false);
                if (current.HasConflictingPackage)
                {
                    throw new BedrockException(BedrockErrorCode.OfficialPackageConflict, current.CurrentPackageFullName);
                }

                string oldDirectory = current.IsManagedRegistration && IsPathUnderRoot(_storageRoot, current.CurrentInstallLocation)
                    ? current.CurrentInstallLocation
                    : null;

                Report(stage, "register");
                string script = BuildRegistrationScript(package.IdentityName, package.ManifestPath, package.DirectoryPath, manifest.ApplicationId, _storageRoot);
                WindowsCommandResult result = await RunPowerShellAsync(script, DefaultTimeout, cancellationToken).ConfigureAwait(false);
                if (cancellationToken.IsCancellationRequested)
                {
                    throw new OperationCanceledException(cancellationToken);
                }

                string stderr = result.StandardError ?? string.Empty;
                if (result.ExitCode == 41 || stderr.IndexOf("BEDROCK_CONFLICT", StringComparison.Ordinal) >= 0)
                {
                    throw new BedrockException(BedrockErrorCode.OfficialPackageConflict, ExtractDetail(stderr, result.StandardOutput));
                }

                JNode registrationJson = null;
                if (result.ExitCode == 0 && stderr.IndexOf("BEDROCK_ERROR", StringComparison.Ordinal) < 0)
                {
                    try
                    {
                        registrationJson = JNode.Parse(ExtractJson(result.StandardOutput));
                    }
                    catch (Exception)
                    {
                        registrationJson = null;
                    }
                }

                string family = registrationJson == null ? null : ReadString(registrationJson, "PackageFamilyName");
                if (result.ExitCode != 0 || stderr.IndexOf("BEDROCK_ERROR", StringComparison.Ordinal) >= 0 || string.IsNullOrWhiteSpace(family))
                {
                    await RollbackRegistrationAsync(oldDirectory).ConfigureAwait(false);
                    if (stderr.IndexOf("BEDROCK_CONFLICT", StringComparison.Ordinal) >= 0)
                    {
                        throw new BedrockException(BedrockErrorCode.OfficialPackageConflict, ExtractDetail(stderr, result.StandardOutput));
                    }

                    throw new BedrockException(BedrockErrorCode.DeploymentFailed, ExtractDetail(stderr, result.StandardOutput));
                }

                Report(stage, "saves");
                ApplySaves(package, family, sharedSaves);

                if (launchAfter)
                {
                    Report(stage, "launch");
                    await LaunchAsync(family, manifest.ApplicationId, cancellationToken).ConfigureAwait(false);
                }
                Report(stage, "done");
            }
            finally
            {
                DeploymentLock.Release();
            }
        }

        internal static string BuildRegistrationScript(string identityName, string manifestPath, string installDir, string applicationId, string managedRoot)
        {
            string identity = PsStringLiteral(identityName);
            string appId = PsStringLiteral(applicationId);
            return "$ErrorActionPreference='Stop'; " +
                "$identity=" + identity + "; " +
                PsVar("manifest", manifestPath) + " " +
                PsVar("dir", installDir) + " " +
                PsVar("managedRoot", managedRoot) + " " +
                "function Test-Managed($loc) { if ([string]::IsNullOrWhiteSpace($loc)) { return $false }; $r=[IO.Path]::GetFullPath($managedRoot).TrimEnd('\\'); $l=[IO.Path]::GetFullPath($loc).TrimEnd('\\'); return $l.StartsWith($r + '\\', [StringComparison]::OrdinalIgnoreCase) } " +
                "try { " +
                "$pkgs=@(Get-AppxPackage -Name $identity -ErrorAction Stop); " +
                "foreach($p in $pkgs) { if (-not $p.IsDevelopmentMode -or -not (Test-Managed $p.InstallLocation)) { [Console]::Error.WriteLine('BEDROCK_CONFLICT'); exit 41 } } " +
                "try { Add-AppxPackage -Register $manifest -ForceUpdateFromAnyVersion -ForceApplicationShutdown -ErrorAction Stop } catch { " +
                "foreach($p in @(Get-AppxPackage -Name $identity -ErrorAction Stop)) { if ($p.IsDevelopmentMode -and (Test-Managed $p.InstallLocation)) { Remove-AppxPackage -Package $p.PackageFullName -PreserveApplicationData -ErrorAction Stop } } " +
                "Add-AppxPackage -Register $manifest -ForceUpdateFromAnyVersion -ForceApplicationShutdown -ErrorAction Stop } " +
                "$after=@(Get-AppxPackage -Name $identity -ErrorAction Stop); " +
                "$expected=[IO.Path]::GetFullPath($dir).TrimEnd('\\'); " +
                "$match=@($after | Where-Object { $_.IsDevelopmentMode -and $_.InstallLocation -and ([IO.Path]::GetFullPath($_.InstallLocation).TrimEnd('\\') -eq $expected) }); " +
                "if ($match.Count -lt 1) { [Console]::Error.WriteLine('BEDROCK_ERROR: InstallLocation verification failed'); exit 43 } " +
                "[PSCustomObject]@{PackageFamilyName=$match[0].PackageFamilyName; PackageFullName=$match[0].PackageFullName; InstallLocation=$match[0].InstallLocation; ApplicationId=" + appId + "} | ConvertTo-Json -Compress " +
                "} catch { $m=[string]$_.Exception.Message; if ($m.Length -gt 180) { $m=$m.Substring(0,180) }; [Console]::Error.WriteLine('BEDROCK_ERROR: ' + $m); exit 42 }";
        }

        private async Task EnsureDependenciesAsync(BedrockManifestInfo manifest, IList<string> localDependencyPaths, CancellationToken cancellationToken)
        {
            var requirements = manifest.Dependencies ?? new List<BedrockDependencyRequirement>();
            foreach (BedrockDependencyRequirement requirement in requirements)
            {
                if (requirement == null || string.IsNullOrWhiteSpace(requirement.Name))
                {
                    continue;
                }

                if (await IsDependencySatisfiedAsync(requirement, cancellationToken).ConfigureAwait(false))
                {
                    continue;
                }

                if (localDependencyPaths != null && localDependencyPaths.Count > 0)
                {
                    foreach (string localPath in localDependencyPaths)
                    {
                        ValidateLocalDependencyPackage(localPath);
                        await VerifyMicrosoftSignatureAsync(localPath, cancellationToken).ConfigureAwait(false);
                    }

                    foreach (string localPath in localDependencyPaths)
                    {
                        await InstallAppxAsync(localPath, cancellationToken).ConfigureAwait(false);
                    }

                    if (await IsDependencySatisfiedAsync(requirement, cancellationToken).ConfigureAwait(false))
                    {
                        continue;
                    }
                }

                string url = ResolveOfficialDependencyUrl(requirement);
                if (url == null)
                {
                    continue;
                }

                string cacheDir = Path.Combine(_storageRoot, "downloads", "dependencies");
                Directory.CreateDirectory(cacheDir);
                string archSuffix = string.Equals(requirement.Architecture, "x86", StringComparison.OrdinalIgnoreCase) ? "x86" : "x64";
                string cachedPath = Path.Combine(cacheDir, SanitizeFileName(requirement.Name) + "-" + archSuffix + ".appx");
                bool validCached = false;
                if (File.Exists(cachedPath))
                {
                    try
                    {
                        await VerifyMicrosoftSignatureAsync(cachedPath, cancellationToken).ConfigureAwait(false);
                        validCached = true;
                    }
                    catch (Exception)
                    {
                        try { File.Delete(cachedPath); } catch (Exception) { }
                    }
                }

                if (!validCached)
                {
                    await DownloadDependencyAsync(url, cachedPath, cancellationToken).ConfigureAwait(false);
                    await VerifyMicrosoftSignatureAsync(cachedPath, cancellationToken).ConfigureAwait(false);
                }

                await InstallAppxAsync(cachedPath, cancellationToken).ConfigureAwait(false);
            }

            var stillMissing = new List<string>();
            foreach (BedrockDependencyRequirement requirement in requirements)
            {
                if (requirement != null && !string.IsNullOrWhiteSpace(requirement.Name) && !await IsDependencySatisfiedAsync(requirement, cancellationToken).ConfigureAwait(false))
                {
                    stillMissing.Add(requirement.Name);
                }
            }

            if (stillMissing.Count > 0)
            {
                throw new BedrockException(BedrockErrorCode.DependencyMissing, string.Join(", ", stillMissing));
            }
        }

        private async Task<bool> IsDependencySatisfiedAsync(BedrockDependencyRequirement requirement, CancellationToken cancellationToken)
        {
            if (!IsSafeName(requirement.Name))
            {
                return false;
            }

            Version minimum;
            if (!Version.TryParse(requirement.MinVersion, out minimum))
            {
                minimum = new Version(0, 0, 0, 0);
            }

            minimum = NormalizeVersion(minimum);
            string script = "$ErrorActionPreference='Stop'; @(Get-AppxPackage -Name '" + requirement.Name + "' -ErrorAction Stop | Where-Object { $_.Name -eq '" + requirement.Name + "' } | ForEach-Object { $_.Version }) -join \"`n\"";
            WindowsCommandResult result = await RunPowerShellAsync(script, DefaultTimeout, cancellationToken).ConfigureAwait(false);
            if (result.ExitCode != 0)
            {
                return false;
            }

            foreach (string line in SplitLines(result.StandardOutput))
            {
                Version installed;
                if (Version.TryParse(line.Trim(), out installed) && NormalizeVersion(installed) >= minimum)
                {
                    return true;
                }
            }

            return false;
        }

        private async Task VerifyMicrosoftSignatureAsync(string path, CancellationToken cancellationToken)
        {
            string script = "$ErrorActionPreference='Stop'; " + PsVar("p", path) + " $s=Get-AuthenticodeSignature -LiteralPath $p -ErrorAction Stop; [Console]::Out.Write($s.Status.ToString() + \"`n\" + $(if ($s.SignerCertificate) { $s.SignerCertificate.Subject } else { '' }))";
            WindowsCommandResult result = await RunPowerShellAsync(script, DefaultTimeout, cancellationToken).ConfigureAwait(false);
            string[] lines = SplitLines(result.StandardOutput).Select(x => x.Trim()).ToArray();
            bool ok = result.ExitCode == 0 && lines.Length >= 2 && string.Equals(lines[0], "Valid", StringComparison.Ordinal) && lines[1].StartsWith("CN=Microsoft Corporation", StringComparison.Ordinal);
            if (!ok)
            {
                throw new BedrockException(BedrockErrorCode.DependencyMissing, Path.GetFileName(path));
            }
        }

        private async Task InstallAppxAsync(string path, CancellationToken cancellationToken)
        {
            string script = "$ErrorActionPreference='Stop'; " + PsVar("p", path) + " try { Add-AppxPackage -Path $p -ErrorAction Stop } catch { $m=[string]$_.Exception.Message; if ($m.Length -gt 180) { $m=$m.Substring(0,180) }; [Console]::Error.WriteLine('BEDROCK_ERROR: ' + $m); exit 42 }";
            WindowsCommandResult result = await RunPowerShellAsync(script, DefaultTimeout, cancellationToken).ConfigureAwait(false);
            if (result.ExitCode != 0 || result.StandardError.IndexOf("BEDROCK_ERROR", StringComparison.Ordinal) >= 0)
            {
                throw new BedrockException(BedrockErrorCode.DependencyMissing, ExtractDetail(result.StandardError, result.StandardOutput));
            }
        }

        private async Task DownloadDependencyAsync(string url, string targetPath, CancellationToken cancellationToken)
        {
            using (var handler = new HttpClientHandler { AllowAutoRedirect = true })
            using (var client = new HttpClient(handler))
            {
                client.Timeout = TimeSpan.FromMinutes(5);
                using (HttpResponseMessage response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
                {
                    response.EnsureSuccessStatusCode();
                    Uri finalUri = response.RequestMessage == null ? null : response.RequestMessage.RequestUri;
                    string host = finalUri == null ? string.Empty : finalUri.Host;
                    if (!IsMicrosoftDownloadHost(host))
                    {
                        throw new BedrockException(BedrockErrorCode.DependencyMissing, "Untrusted redirect host: " + host);
                    }

                    string tempPath = targetPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        using (Stream input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var output = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            await input.CopyToAsync(output).ConfigureAwait(false);
                        }

                        File.Copy(tempPath, targetPath, true);
                    }
                    finally
                    {
                        if (File.Exists(tempPath))
                        {
                            try { File.Delete(tempPath); } catch (Exception) { }
                        }
                    }
                }
            }
        }

        private async Task RollbackRegistrationAsync(string oldDirectory)
        {
            if (string.IsNullOrWhiteSpace(oldDirectory) || !IsPathUnderRoot(_storageRoot, oldDirectory))
            {
                return;
            }

            string manifestPath = Path.Combine(oldDirectory, "AppxManifest.xml");
            if (!File.Exists(manifestPath))
            {
                return;
            }

            try
            {
                string script = "$ErrorActionPreference='Stop'; " + PsVar("m", manifestPath) + " try { Add-AppxPackage -Register $m -ForceUpdateFromAnyVersion -ForceApplicationShutdown -ErrorAction Stop } catch { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }";
                WindowsCommandResult result = await RunPowerShellAsync(script, TimeSpan.FromSeconds(30), CancellationToken.None).ConfigureAwait(false);
                if (result.ExitCode != 0)
                {
                    Log.Warn("Bedrock rollback registration failed: " + ShortDetail(result.StandardError));
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Bedrock rollback exception: " + ShortDetail(ex.Message));
            }
        }

        private void ApplySaves(BedrockPackageInfo package, string family, bool sharedSaves)
        {
            string localState = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", family, "LocalState");
            string gamesDir = Path.Combine(localState, "games");
            Directory.CreateDirectory(gamesDir);
            string linkPath = Path.Combine(gamesDir, "com.mojang");
            string statePath = Path.Combine(_storageRoot, "save-junction-state.json");
            string instanceDir = GetInstanceSaveDirectory(package);
            Directory.CreateDirectory(instanceDir);

            JNode previousState = ReadSaveState(statePath);
            bool alreadyCopied = string.Equals(ReadString(previousState, "InstanceDir"), instanceDir, StringComparison.OrdinalIgnoreCase);

            if (sharedSaves)
            {
                if (WindowsJunction.IsJunction(linkPath))
                {
                    WindowsJunction.Remove(linkPath);
                }

                if (File.Exists(statePath))
                {
                    File.Delete(statePath);
                }

                Log.Info("Bedrock shared saves enabled; original backups remain under " + Path.Combine(_storageRoot, "save-backups"));
                return;
            }

            string movedBackup = null;
            try
            {
                if (WindowsJunction.IsJunction(linkPath))
                {
                    WindowsJunction.Remove(linkPath);
                }
                else if (Directory.Exists(linkPath))
                {
                    if (!alreadyCopied && !DirectoryHasEntries(instanceDir))
                    {
                        CopyDirectory(linkPath, instanceDir);
                    }

                    string backupDir = Path.Combine(_storageRoot, "save-backups", DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(backupDir);
                    movedBackup = Path.Combine(backupDir, "com.mojang");
                    Directory.Move(linkPath, movedBackup);
                }

                WindowsJunction.Create(linkPath, instanceDir);
                var state = JNode.CreateObject();
                state["Family"] = JNode.CreateString(family);
                state["LinkPath"] = JNode.CreateString(linkPath);
                state["InstanceDir"] = JNode.CreateString(instanceDir);
                state["BackupPath"] = JNode.CreateString(movedBackup);
                state["TimeUtc"] = JNode.CreateString(DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
                WriteAllTextAtomic(statePath, state.Serialize());
            }
            catch (Exception ex)
            {
                try
                {
                    if (!string.IsNullOrEmpty(movedBackup) && Directory.Exists(movedBackup) && !Directory.Exists(linkPath))
                    {
                        Directory.Move(movedBackup, linkPath);
                    }
                }
                catch (Exception restoreEx)
                {
                    Log.Warn("Bedrock save restore failed: " + restoreEx.Message);
                }

                throw new BedrockException(BedrockErrorCode.DeploymentFailed, ShortDetail(ex.Message), ex);
            }
        }

        private string GetInstanceSaveDirectory(BedrockPackageInfo package)
        {
            string savesRoot = Path.Combine(_storageRoot, "saves");
            string name = !string.IsNullOrWhiteSpace(package.Version) && IsSafeName(package.Version) ? package.Version : ShortHash(package.DirectoryPath);
            string candidate = Path.GetFullPath(Path.Combine(savesRoot, name));
            if (!IsPathUnderRoot(savesRoot, candidate))
            {
                candidate = Path.Combine(savesRoot, ShortHash(package.DirectoryPath));
            }

            return candidate;
        }

        private async Task LaunchAsync(string family, string applicationId, CancellationToken cancellationToken)
        {
            if (!IsSafeName(family) || !IsSafeName(applicationId))
            {
                throw new BedrockException(BedrockErrorCode.LaunchFailed, "Invalid AUMID components");
            }

            long code = await _shellLaunch(family, applicationId, cancellationToken).ConfigureAwait(false);
            if (code > 32)
            {
                return;
            }

            throw new BedrockException(BedrockErrorCode.LaunchFailed, "ShellExecute=" + code.ToString(CultureInfo.InvariantCulture));
        }

        private async Task<WindowsCommandResult> RunPowerShellAsync(string body, TimeSpan timeout, CancellationToken cancellationToken)
        {
            string script = "$ErrorActionPreference='Stop'; $ProgressPreference='SilentlyContinue'; [Console]::OutputEncoding=[Text.Encoding]::UTF8; " + body;
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            return await _runner.RunAsync("powershell.exe", "-NoProfile -NonInteractive -OutputFormat Text -ExecutionPolicy Bypass -EncodedCommand " + encoded, timeout, cancellationToken).ConfigureAwait(false);
        }

        private static string PsVar(string name, string value)
        {
            string b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(value ?? string.Empty));
            return "$" + name + "=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('" + b64 + "')); ";
        }

        private static string PsStringLiteral(string value)
        {
            return "'" + (value ?? string.Empty).Replace("'", "''") + "'";
        }

        private static bool IsSafeName(string value)
        {
            return !string.IsNullOrWhiteSpace(value) && SafeNameRegex.IsMatch(value);
        }

        private static Version NormalizeVersion(Version version)
        {
            return new Version(version.Major, version.Minor, Math.Max(0, version.Build), Math.Max(0, version.Revision));
        }

        private static string ResolveOfficialDependencyUrl(BedrockDependencyRequirement requirement)
        {
            bool x86 = string.Equals(requirement.Architecture, "x86", StringComparison.OrdinalIgnoreCase);
            if (string.Equals(requirement.Name, "Microsoft.VCLibs.140.00", StringComparison.Ordinal))
            {
                return x86 ? "https://aka.ms/Microsoft.VCLibs.x86.14.00.appx" : "https://aka.ms/Microsoft.VCLibs.x64.14.00.appx";
            }

            if (string.Equals(requirement.Name, "Microsoft.VCLibs.140.00.UWPDesktop", StringComparison.Ordinal))
            {
                return x86 ? "https://aka.ms/Microsoft.VCLibs.x86.14.00.Desktop.appx" : "https://aka.ms/Microsoft.VCLibs.x64.14.00.Desktop.appx";
            }

            return null;
        }

        private static bool IsMicrosoftDownloadHost(string host)
        {
            return string.Equals(host, "microsoft.com", StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith(".microsoft.com", StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith(".mp.microsoft.com", StringComparison.OrdinalIgnoreCase);
        }

        private static void ValidateLocalDependencyPackage(string path)
        {
            string ext = Path.GetExtension(path ?? string.Empty);
            bool extOk = ext.Equals(".appx", StringComparison.OrdinalIgnoreCase) ||
                ext.Equals(".appxbundle", StringComparison.OrdinalIgnoreCase) ||
                ext.Equals(".msix", StringComparison.OrdinalIgnoreCase) ||
                ext.Equals(".msixbundle", StringComparison.OrdinalIgnoreCase);
            if (!extOk || !File.Exists(path))
            {
                throw new BedrockException(BedrockErrorCode.DependencyMissing, Path.GetFileName(path ?? string.Empty));
            }
        }

        private static void CopyDirectory(string source, string destination)
        {
            Directory.CreateDirectory(destination);
            foreach (string file in Directory.GetFiles(source))
            {
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                {
                    continue;
                }

                File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), true);
            }

            foreach (string dir in Directory.GetDirectories(source))
            {
                if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
                {
                    Log.Warn("Skipped reparse point during save migration: " + dir);
                    continue;
                }

                CopyDirectory(dir, Path.Combine(destination, Path.GetFileName(dir)));
            }
        }

        private static bool DirectoryHasEntries(string directory)
        {
            return Directory.Exists(directory) && (Directory.GetFiles(directory).Length > 0 || Directory.GetDirectories(directory).Length > 0);
        }

        private static JNode ReadSaveState(string path)
        {
            try
            {
                return File.Exists(path) ? JNode.Parse(File.ReadAllText(path)) : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static void WriteAllTextAtomic(string path, string content)
        {
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, content, Encoding.UTF8);
            File.Copy(temp, path, true);
            File.Delete(temp);
        }

        private static string ExtractJson(string output)
        {
            int objectStart = output.IndexOf('{');
            int arrayStart = output.IndexOf('[');
            int start;
            char close;
            if (arrayStart >= 0 && (objectStart < 0 || arrayStart < objectStart))
            {
                start = arrayStart;
                close = ']';
            }
            else
            {
                start = objectStart;
                close = '}';
            }

            int end = output.LastIndexOf(close);
            if (start < 0 || end <= start)
            {
                throw new FormatException("No JSON payload in PowerShell output");
            }

            return output.Substring(start, end - start + 1);
        }

        private static string ExtractDetail(string stderr, string stdout)
        {
            foreach (string raw in SplitLines(stderr).Concat(SplitLines(stdout)))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line == "BEDROCK_CONFLICT")
                {
                    continue;
                }

                if (line.IndexOf("0x", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return ShortDetail(TrimErrorPrefix(line), 180);
                }
            }

            foreach (string raw in SplitLines(stderr).Concat(SplitLines(stdout)))
            {
                string line = raw.Trim();
                if (line.Length > 0)
                {
                    return ShortDetail(TrimErrorPrefix(line), 180);
                }
            }

            return "PowerShell command failed";
        }

        private static string TrimErrorPrefix(string line)
        {
            return line.StartsWith("BEDROCK_ERROR:", StringComparison.Ordinal) ? line.Substring("BEDROCK_ERROR:".Length).Trim() : line;
        }

        private static string ShortDetail(string value, int max = 240)
        {
            string text = string.IsNullOrWhiteSpace(value) ? "unknown" : value.Trim();
            return text.Length <= max ? text : text.Substring(0, max);
        }

        private static string[] SplitLines(string text)
        {
            return (text ?? string.Empty).Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        }

        private static string ReadString(JNode node, string key)
        {
            JNode child = node == null ? null : node[key];
            return child != null && child.Type == JNodeType.String ? child.AsString() : null;
        }

        private static bool ReadBool(JNode node, string key)
        {
            JNode child = node == null ? null : node[key];
            return child != null && child.Type == JNodeType.Bool && child.AsBool();
        }

        private static string ShortHash(string value)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(value ?? string.Empty));
                var builder = new StringBuilder();
                for (int i = 0; i < 6; i++)
                {
                    builder.Append(bytes[i].ToString("x2", CultureInfo.InvariantCulture));
                }

                return builder.ToString();
            }
        }

        private static string SanitizeFileName(string value)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var chars = value.Select(c => invalid.Contains(c) ? '_' : c).ToArray();
            return new string(chars);
        }

        private static void Report(IProgress<string> stage, string value)
        {
            if (stage != null)
            {
                stage.Report(value);
            }
        }
    }
}
