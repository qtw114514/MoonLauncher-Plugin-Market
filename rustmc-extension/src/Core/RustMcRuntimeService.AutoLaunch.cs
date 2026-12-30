using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MoonLauncher.Core.Accounts;
using MoonLauncher.Core.Game;
using MoonLauncher.Core.Http;
using MoonLauncher.Core.Settings;

namespace MoonLauncher.RustMcExtension.Core
{
    public sealed partial class RustMcRuntimeService
    {
        private const string DefaultMcVersion = "26.4.1";
        private const string PrepareTagRegexPattern = "Installed\\s+(\\S+?)\\.?(\\s|$)";
        private static readonly Regex AnsiRegex = new Regex("\u001b\\[[0-9;]*[a-zA-Z]", RegexOptions.Compiled);
        private readonly Func<CancellationToken, Task<IGameSession>> _sessionProvider;
        private readonly IHorizonProcessRunner _runner;
        private readonly int _observeSeconds;
        private readonly SemaphoreSlim _launchGate = new SemaphoreSlim(1, 1);


        private sealed class PreparedHorizon
        {
            public string VersionDir;
            public string Tag;
            public string McVersion;
            public string ResourcesDir;
            public string ClientExe;
        }

        public static Func<CancellationToken, Task<IGameSession>> CreateSessionProvider(AccountService accounts, Settings settings)
        {
            return async ct =>
            {
                MicrosoftAccount account = FindMicrosoftAccount(accounts);
                if (account == null) throw new InvalidOperationException(L.Plugin.ErrorNoJavaAccount);
                var auth = new MicrosoftAuth(new NetHttpClient(NetHttpClient.DefaultTimeout, settings));
                return await accounts.OpenSessionAsync(account, auth, ct).ConfigureAwait(false);
            };
        }

        internal static MicrosoftAccount FindMicrosoftAccount(AccountService accounts)
        {
            if (accounts == null) return null;
            bool Usable(MicrosoftAccount m) => m != null && !string.IsNullOrWhiteSpace(m.RefreshToken)
                && !string.Equals(m.RefreshToken, AccountService.ExternalSessionRefreshMarker, StringComparison.Ordinal);
            if (Usable(accounts.SelectedAccount as MicrosoftAccount)) return (MicrosoftAccount)accounts.SelectedAccount;
            return accounts.Store?.List().OfType<MicrosoftAccount>().FirstOrDefault(Usable);
        }

        internal static string BuildSessionJson(IGameSession session)
        {
            if (session == null) throw new ArgumentNullException(nameof(session));
            var map = new Dictionary<string, object>
            {
                ["name"] = session.PlayerName ?? string.Empty,
                ["uuid"] = session.Uuid ?? string.Empty,
                ["access_token"] = session.AccessToken ?? string.Empty,
                ["user_type"] = "msa"
            };
            if (!string.IsNullOrWhiteSpace(session.Xuid)) map["xuid"] = session.Xuid;
            return JsonSerializer.Serialize(map);
        }

        internal static string BuildClientArguments(string resourcesDir, string instanceDir)
        {
            return "--resources " + QuoteArg(resourcesDir)
                + " --game-dir " + QuoteArg(instanceDir)
                + " --home " + QuoteArg(instanceDir)
                + " --width 1280 --height 720 --session-stdin";
        }

        private static string QuoteArg(string value) => "\"" + (value ?? string.Empty).Replace("\"", "\\\"") + "\"";

        public async Task<string> PrepareEngineAndResourcesAsync(RustMcLocalPackage package, IProgress<string> stage, CancellationToken cancellationToken)
        {
            if (!await _launchGate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
            {
                stage?.Report(L.Plugin.StageLaunchBusy);
                return null;
            }
            try
            {
                PreparedHorizon prepared = await PrepareCoreAsync(package, stage, cancellationToken).ConfigureAwait(false);
                return prepared.ResourcesDir;
            }
            finally { _launchGate.Release(); }
        }

        public async Task<bool> LaunchAutoAsync(RustMcLocalPackage package, IProgress<string> stage, CancellationToken cancellationToken)
        {
            if (!await _launchGate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
            {
                stage?.Report(L.Plugin.StageLaunchBusy);
                return false;
            }
            try
            {
                stage?.Report(L.Plugin.StageSession);
                IGameSession session = _sessionProvider != null ? await _sessionProvider(cancellationToken).ConfigureAwait(false) : null;
                if (session == null || string.IsNullOrWhiteSpace(session.AccessToken) || string.IsNullOrWhiteSpace(session.PlayerName))
                    throw new InvalidOperationException(L.Plugin.ErrorNoJavaAccount);

                PreparedHorizon prepared = await PrepareCoreAsync(package, stage, cancellationToken).ConfigureAwait(false);
                string standaloneDir = MirrorStandaloneBuild(prepared.VersionDir, StorageRoot);
                string clientExe = Path.Combine(standaloneDir, "horizon-client.exe");
                string instanceDir = GameInstanceDirectory;
                Directory.CreateDirectory(instanceDir);
                HorizonSystemLanguage.ApplyToInstance(instanceDir, prepared.ResourcesDir);
                string clientArgs = BuildClientArguments(prepared.ResourcesDir, instanceDir);
                string sessionJson = BuildSessionJson(session);
                stage?.Report(string.Format(CultureInfo.CurrentCulture, L.Plugin.StageLaunchingFormat, session.PlayerName));
                HorizonGameRunResult result = await _runner.RunGameWithSessionAsync(
                    clientExe, clientArgs, standaloneDir, instanceDir, sessionJson,
                    TimeSpan.FromSeconds(_observeSeconds), cancellationToken).ConfigureAwait(false);

                if (result == null) throw new InvalidOperationException(string.Format(CultureInfo.CurrentCulture, L.Plugin.ErrorLaunchFormat, "no result"));
                if (result.SawNotSignedIn) throw new InvalidOperationException(L.Plugin.ErrorSessionRejected);
                if (result.ExitedEarly)
                    throw new InvalidOperationException(string.Format(CultureInfo.CurrentCulture, L.Plugin.ErrorLaunchFormat, ShortTail(result.TailText, 500, session.AccessToken)));
                stage?.Report(string.Format(CultureInfo.CurrentCulture, L.Plugin.LaunchedAutoFormat, session.PlayerName, prepared.McVersion));
                return true;
            }
            finally { _launchGate.Release(); }
        }

        private async Task<PreparedHorizon> PrepareCoreAsync(RustMcLocalPackage package, IProgress<string> stage, CancellationToken ct)
        {
            if (package == null || string.IsNullOrWhiteSpace(package.DirectoryPath) || !File.Exists(Path.Combine(package.DirectoryPath, "horizon-client.exe")))
                throw new FileNotFoundException("horizon-client.exe not found for selected build", package?.DirectoryPath);
            string versionDir = Path.GetFullPath(package.DirectoryPath);
            string launcherHome = OfficialDataDirectory;
            Directory.CreateDirectory(launcherHome);
            string mcVersion = ReadMinecraftVersion(Path.Combine(versionDir, "research-lock.json"));
            if (string.IsNullOrWhiteSpace(mcVersion)) mcVersion = string.IsNullOrWhiteSpace(package.McVersion) ? DefaultMcVersion : package.McVersion;
            string resourcesDir = Path.Combine(versionDir, ".local", "horizon-client", mcVersion);
            string prepareExe = Path.Combine(versionDir, "horizon-prepare.exe");

            HorizonCliResult check = await RunPrepareCheckAsync(prepareExe, versionDir, resourcesDir, launcherHome, ct).ConfigureAwait(false);
            if (check.ExitCode != 0)
            {
                VanillaInputSet inputs = await GetVanillaInputsAsync(mcVersion, versionDir, stage, ct).ConfigureAwait(false);
                stage?.Report(string.Format(CultureInfo.CurrentCulture, L.Plugin.StagePrepareFormat, mcVersion));
                DateTime lastReport = DateTime.MinValue;
                Action<string> onLine = line =>
                {
                    if (string.IsNullOrWhiteSpace(line)) return;
                    DateTime now = DateTime.UtcNow;
                    if ((now - lastReport).TotalMilliseconds < 500) return;
                    lastReport = now;
                    string clean = AnsiRegex.Replace(line, string.Empty).Trim();
                    double fraction = -1;
                    string message = clean;
                    if (clean.StartsWith("{", StringComparison.Ordinal))
                    {
                        try
                        {
                            using (var doc = JsonDocument.Parse(clean))
                            {
                                if (doc.RootElement.TryGetProperty("fraction", out JsonElement fr) && fr.ValueKind == JsonValueKind.Number) fraction = fr.GetDouble();
                                if (doc.RootElement.TryGetProperty("message", out JsonElement ms) && ms.ValueKind == JsonValueKind.String) message = ms.GetString();
                            }
                        }
                        catch (JsonException) { }
                    }
                    if (string.IsNullOrWhiteSpace(message)) message = clean;
                    if (message.Length > 70) message = message.Substring(0, 70);
                    stage?.Report(fraction >= 0
                        ? string.Format(CultureInfo.CurrentCulture, L.Plugin.StagePrepareProgressFormat, (int)Math.Round(fraction * 100), message)
                        : message);
                };
                string prepareArgs = BuildHorizonPrepareArguments(inputs, versionDir, resourcesDir);
                HorizonCliResult prep = await _runner.RunCliAsync(
                    prepareExe, prepareArgs, versionDir, launcherHome, TimeSpan.FromMinutes(30), onLine, ct).ConfigureAwait(false);
                if (prep.ExitCode != 0)
                    throw new InvalidOperationException(string.Format(CultureInfo.CurrentCulture, L.Plugin.ErrorPrepareFormat, ShortTail(prep.TailText)));
                check = await RunPrepareCheckAsync(prepareExe, versionDir, resourcesDir, launcherHome, ct).ConfigureAwait(false);
                if (check.ExitCode != 0)
                    throw new InvalidOperationException(string.Format(CultureInfo.CurrentCulture, L.Plugin.ErrorPrepareFormat, ShortTail(check.TailText)));
            }

            return new PreparedHorizon
            {
                VersionDir = versionDir,
                Tag = Path.GetFileName(versionDir),
                McVersion = mcVersion,
                ResourcesDir = resourcesDir,
                ClientExe = Path.Combine(versionDir, "horizon-client.exe")
            };
        }

        internal static string BuildHorizonPrepareArguments(VanillaInputSet inputs, string versionDir, string resourcesDir)
        {
            return "--prepare --version-json " + QuoteArg(inputs.VersionJson)
                + " --client-jar " + QuoteArg(inputs.ClientJar)
                + " --server-jar " + QuoteArg(inputs.ServerJar)
                + " --libraries-dir " + QuoteArg(inputs.LibrariesDir)
                + " --assets-dir " + QuoteArg(inputs.AssetsDir)
                + " --java-home " + QuoteArg(inputs.JavaHome)
                + " --root " + QuoteArg(versionDir)
                + " --output " + QuoteArg(resourcesDir)
                + " --complete --progress json";
        }

        private Task<HorizonCliResult> RunPrepareCheckAsync(string prepareExe, string versionDir, string resourcesDir, string launcherHome, CancellationToken ct)
        {
            return _runner.RunCliAsync(prepareExe, "--check --root " + QuoteArg(versionDir) + " --output " + QuoteArg(resourcesDir),
                versionDir, launcherHome, TimeSpan.FromMinutes(2), null, ct);
        }

        private static string ExtractInstalledTag(string stdout)
        {
            if (string.IsNullOrWhiteSpace(stdout)) return null;
            string[] lines = stdout.Split('\n');
            for (int i = lines.Length - 1; i >= 0; i--)
            {
                string line = lines[i].Trim();
                if (!line.StartsWith("{", StringComparison.Ordinal)) continue;
                try
                {
                    using (var doc = JsonDocument.Parse(line))
                    {
                        if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("installed", out JsonElement el) && el.ValueKind == JsonValueKind.String)
                        {
                            string tag = el.GetString();
                            if (!string.IsNullOrWhiteSpace(tag)) return tag.Trim();
                        }
                    }
                }
                catch (JsonException) { }
            }
            Match m = Regex.Match(stdout, PrepareTagRegexPattern);
            return m.Success ? m.Groups[1].Value.Trim().TrimEnd('.') : null;
        }

        private static string ResolveBuildDirectory(string versionsRoot, string parsedTag)
        {
            if (!Directory.Exists(versionsRoot)) throw new DirectoryNotFoundException("Horizon versions directory not found");
            if (!string.IsNullOrWhiteSpace(parsedTag))
            {
                string exact = Path.Combine(versionsRoot, parsedTag);
                if (IsCompleteBuildDir(exact)) return exact;
            }
            string best = Directory.GetDirectories(versionsRoot)
                .Where(IsCompleteBuildDir)
                .OrderByDescending(d => Directory.GetLastWriteTimeUtc(d))
                .FirstOrDefault();
            if (best == null) throw new InvalidOperationException("Horizon client engine build directory not found");
            return best;
        }

        private static bool IsCompleteBuildDir(string dir)
        {
            return Directory.Exists(dir)
                && File.Exists(Path.Combine(dir, "horizon-client.exe"))
                && File.Exists(Path.Combine(dir, "horizon-prepare.exe"))
                && File.Exists(Path.Combine(dir, "research-lock.json"));
        }

        private static string ReadMinecraftVersion(string lockJsonPath)
        {
            try
            {
                using (var doc = JsonDocument.Parse(File.ReadAllText(lockJsonPath)))
                {
                    if (doc.RootElement.TryGetProperty("minecraft", out JsonElement mc) && mc.ValueKind == JsonValueKind.Object
                        && mc.TryGetProperty("version", out JsonElement ver) && ver.ValueKind == JsonValueKind.String)
                    {
                        string value = ver.GetString();
                        if (!string.IsNullOrWhiteSpace(value)) return value;
                    }
                }
            }
            catch (Exception) { }
            return DefaultMcVersion;
        }

        internal static string MirrorStandaloneBuild(string versionDir, string storageRoot)
        {
            string tagDir = SanitizeDirectoryName(Path.GetFileName(versionDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
            string targetRoot = Path.Combine(storageRoot, "standalone-build", tagDir);
            Directory.CreateDirectory(targetRoot);

            var sourceRootExes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string exe in Directory.GetFiles(versionDir, "*.exe", SearchOption.TopDirectoryOnly))
                sourceRootExes.Add(Path.GetFileName(exe));
            foreach (string oldExe in Directory.GetFiles(targetRoot, "*.exe", SearchOption.TopDirectoryOnly))
                if (!sourceRootExes.Contains(Path.GetFileName(oldExe))) File.Delete(oldExe);

            foreach (string srcFile in Directory.EnumerateFiles(versionDir, "*", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(versionDir, srcFile);
                string[] parts = rel.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
                if (Array.Exists(parts, s => string.Equals(s, ".local", StringComparison.OrdinalIgnoreCase) || string.Equals(s, "crates", StringComparison.OrdinalIgnoreCase) || string.Equals(s, "tools", StringComparison.OrdinalIgnoreCase))) continue;
                string destFile = Path.Combine(targetRoot, rel);
                var srcInfo = new FileInfo(srcFile);
                if (File.Exists(destFile) && new FileInfo(destFile).Length == srcInfo.Length) continue;
                string parent = Path.GetDirectoryName(destFile);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                File.Copy(srcFile, destFile, true);
            }
            string mirroredExe = Path.Combine(targetRoot, "horizon-client.exe");
            if (!File.Exists(mirroredExe)) throw new FileNotFoundException("standalone horizon-client.exe missing", mirroredExe);
            return targetRoot;
        }

        private static string ShortTail(string text, int maxChars = 150, string secret = null)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            string clean = AnsiRegex.Replace(text, string.Empty).Trim();
            if (!string.IsNullOrEmpty(secret)) clean = clean.Replace(secret, "***", StringComparison.Ordinal);
            return clean.Length <= maxChars ? clean : clean.Substring(clean.Length - maxChars);
        }
    }
}
