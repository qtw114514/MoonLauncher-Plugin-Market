using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MoonLauncher.Core.Json;

namespace MoonLauncher.Core.Game.Bedrock
{
    public sealed class BedrockLoaderService
    {
        public const string VanillaKind = "vanilla";
        public const string BLoaderKind = "bloader";
        public const string LeviLaminaLoader = "levilamina";
        public const string MarkerFileName = "ml-loader.json";

        private const string KindLeviZip = "levilamina";
        private const string KindPreLoaderZip = "preloader";
        private const string KindPeEditorExe = "pe-editor";
        private const string KindRuntimeDataZip = "runtime-data";
        private const string KindCrashLoggerZip = "crashlogger";
        private const string LeviReleasesApiUrl = "https://api.github.com/repos/LiteLDev/LeviLamina/releases?per_page=100";
        private const string GitHubApiRoot = "https://api.github.com/";
        private const string GhProxyPrefix = "https://gh-proxy.com/";
        private const string RuntimeDataTag = "v26.60.5-client.22";
        private const long MaxDownloadBytes = 200L * 1024L * 1024L;
        private const int DownloadTimeoutSeconds = 120;
        private static readonly TimeSpan ApiTimeout = TimeSpan.FromSeconds(60);
        private static readonly TimeSpan PeEditorTimeout = TimeSpan.FromSeconds(120);
        private static readonly TimeSpan CacheLifetime = TimeSpan.FromMinutes(10);
        private static readonly SemaphoreSlim InstallLock = new SemaphoreSlim(1, 1);

        private static readonly Dictionary<string, string> FallbackSha256ByAsset = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "levilamina-v26.60.14-client-release-windows-x64.zip", "b16b5e1ec296d6872ace155a005506396ea254f88a2462a1f8e539f6eed8339f" },
            { "preloader-v1.16.8-windows-x64.zip", "1a54b580084cea0e80a1ae9048d71296f81abc81ed5b97cfdf4195428c4da4e5" },
            { "PeEditor.exe", "505b80a252066374c414cfff01f5dbd875aedc7a8399428488ab835e19ee3796" },
            { "bedrock-runtime-data-v26.60.5-client.22-windows-x64.zip", "ca1a9e05fda09d52adacf7e221c116258a84db2891f09d8b86e2167df8cd841b" },
            { "CrashLogger-windows-x64.zip", "7f95e639936b158171ef2ab0e52fa6a8f53aaef0b7f96efe056f1d1d817e1f4e" }
        };

        private readonly string _storageRoot;
        private readonly HttpClient _http;
        private readonly object _cacheLock = new object();
        private readonly Dictionary<string, KeyValuePair<DateTime, string>> _seriesCache = new Dictionary<string, KeyValuePair<DateTime, string>>(StringComparer.Ordinal);

        public BedrockLoaderService(string storageRoot, BedrockGdkInstallService gdk = null, HttpClient httpClient = null)
        {
            if (string.IsNullOrWhiteSpace(storageRoot))
            {
                throw new ArgumentException("Storage root is required", nameof(storageRoot));
            }

            _storageRoot = storageRoot;
            _http = httpClient ?? new HttpClient();
        }

        public string GetSupportedSeriesHint()
        {
            return "26.40 / 26.51 / 26.60";
        }

        public static bool IsValidLoaderKind(string value)
        {
            return string.Equals(value, VanillaKind, StringComparison.OrdinalIgnoreCase)
                || string.Equals(value, BLoaderKind, StringComparison.OrdinalIgnoreCase)
                || string.Equals(value, LeviLaminaLoader, StringComparison.OrdinalIgnoreCase);
        }

        public static string ExtractSeries(string gameVersion)
        {
            if (string.IsNullOrWhiteSpace(gameVersion))
            {
                return string.Empty;
            }

            string[] parts = gameVersion.Trim().Split('.');
            if (parts.Length >= 3 && parts[0] == "1" && int.TryParse(parts[1], out int second) && second >= 20)
            {
                string patchPart = new string(parts[2].TakeWhile(char.IsDigit).ToArray());
                string minor = patchPart.Length > 2 ? patchPart.Substring(0, 2) : patchPart;
                return parts[1] + "." + minor;
            }

            var numbers = new List<string>();
            foreach (string part in parts)
            {
                string digits = new string(part.TakeWhile(char.IsDigit).ToArray());
                if (digits.Length > 0)
                {
                    numbers.Add(digits);
                }
                if (numbers.Count == 2)
                {
                    break;
                }
            }

            return numbers.Count == 2 ? numbers[0] + "." + numbers[1] : string.Empty;
        }

        public static string ReadMarker(string gameDir, out string loaderVersion)
        {
            loaderVersion = null;
            if (string.IsNullOrWhiteSpace(gameDir))
            {
                return null;
            }

            string path = Path.Combine(gameDir, MarkerFileName);
            if (!File.Exists(path))
            {
                return null;
            }

            try
            {
                JNode node = JNode.Parse(File.ReadAllText(path, Encoding.UTF8));
                string loader = ReadString(node, "loader");
                string version = ReadString(node, "loaderVersion");
                if (IsValidLoaderKind(loader))
                {
                    loaderVersion = version;
                    return loader.ToLowerInvariant();
                }
            }
            catch
            {
            }

            return null;
        }

        public static void WriteMarker(string gameDir, string loader, string loaderVersion)
        {
            JNode node = JNode.CreateObject();
            node["loader"] = JNode.CreateString(loader ?? string.Empty);
            node["loaderVersion"] = JNode.CreateString(loaderVersion ?? string.Empty);
            string path = Path.Combine(gameDir, MarkerFileName);
            string temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(temp, node.Serialize(), new UTF8Encoding(false));
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            File.Move(temp, path);
        }

        public string ResolveLoaderKind(string gameDir, string preferredKind)
        {
            if (IsValidLoaderKind(preferredKind))
            {
                return preferredKind.ToLowerInvariant();
            }

            string markerKind = ReadMarker(gameDir, out _);
            if (!string.IsNullOrEmpty(markerKind))
            {
                return markerKind;
            }

            return BLoaderKind;
        }

        public async Task<string> ResolveLeviVersionAsync(string gameVersion, CancellationToken cancellationToken)
        {
            string series = ExtractSeries(gameVersion);
            if (string.IsNullOrEmpty(series))
            {
                return null;
            }

            lock (_cacheLock)
            {
                if (_seriesCache.TryGetValue(series, out KeyValuePair<DateTime, string> cached)
                    && DateTime.UtcNow - cached.Key < CacheLifetime)
                {
                    return cached.Value;
                }
            }

            string json;
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                cts.CancelAfter(ApiTimeout);
                using (var request = new HttpRequestMessage(HttpMethod.Get, LeviReleasesApiUrl))
                {
                    request.Headers.TryAddWithoutValidation("User-Agent", "MoonLauncher");
                    using (HttpResponseMessage response = await _http.SendAsync(request, cts.Token).ConfigureAwait(false))
                    {
                        response.EnsureSuccessStatusCode();
                        json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    }
                }
            }

            string resolved = ResolveLeviVersionFromReleasesJson(json, series);
            lock (_cacheLock)
            {
                _seriesCache[series] = new KeyValuePair<DateTime, string>(DateTime.UtcNow, resolved);
            }

            return resolved;
        }

        internal static string ResolveLeviVersionFromReleasesJson(string json, string series)
        {
            if (string.IsNullOrWhiteSpace(json) || string.IsNullOrWhiteSpace(series))
            {
                return null;
            }

            JNode root;
            try
            {
                root = JNode.Parse(json);
            }
            catch
            {
                return null;
            }

            if (root == null || root.Type != JNodeType.Array)
            {
                return null;
            }

            Version best = null;
            string bestTag = null;
            for (int i = 0; i < root.Count; i++)
            {
                string tag = ReadString(root.Get(i), "tag_name");
                if (string.IsNullOrEmpty(tag) || !tag.StartsWith("v", StringComparison.Ordinal))
                {
                    continue;
                }

                if (!Version.TryParse(tag.Substring(1), out Version version))
                {
                    continue;
                }

                string candidateSeries = version.Major.ToString(CultureInfo.InvariantCulture) + "." + version.Minor.ToString(CultureInfo.InvariantCulture);
                if (!string.Equals(candidateSeries, series, StringComparison.Ordinal))
                {
                    continue;
                }

                if (best == null || version > best)
                {
                    best = version;
                    bestTag = tag.Substring(1);
                }
            }

            return bestTag;
        }

        public Task<string> EnsureInstalledAsync(string gameDir, string gameVersion, IProgress<double> progress, CancellationToken cancellationToken)
        {
            return InstallLeviLaminaAsync(gameDir, gameVersion, progress, cancellationToken);
        }

        public async Task<string> InstallLeviLaminaAsync(string gameDir, string gameVersion, IProgress<double> progress, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(gameDir) || !File.Exists(Path.Combine(gameDir, "Minecraft.Windows.exe")))
            {
                throw new InvalidOperationException("Minecraft.Windows.exe not found in game directory: " + gameDir);
            }

            string series = ExtractSeries(gameVersion);
            string existingDll = Path.Combine(gameDir, "mods", "LeviLamina", "LeviLamina.dll");
            string markerKind = ReadMarker(gameDir, out string markerVersion);
            if (File.Exists(existingDll) && File.Exists(Path.Combine(gameDir, "bedrock_runtime_data")) && string.Equals(markerKind, LeviLaminaLoader, StringComparison.Ordinal)
                && string.Equals(ExtractSeries(markerVersion), series, StringComparison.Ordinal))
            {
                return markerVersion;
            }

            string targetVersion = await ResolveLeviVersionAsync(gameVersion, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrEmpty(targetVersion))
            {
                throw new InvalidOperationException("Game version has no LeviLamina client build: " + gameVersion);
            }

            if (File.Exists(existingDll) && string.Equals(markerVersion, targetVersion, StringComparison.Ordinal))
            {
                WriteMarker(gameDir, LeviLaminaLoader, targetVersion);
                return targetVersion;
            }

            await InstallLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                progress?.Report(0);
                string gameFull = Path.GetFullPath(gameDir);
                var packages = new List<LeviPackageSpec>
                {
                    new LeviPackageSpec { Kind = KindLeviZip, Repo = "LiteLDev/LeviLamina", Tag = "v" + targetVersion, AssetName = "levilamina-v" + targetVersion + "-client-release-windows-x64.zip" },
                    new LeviPackageSpec { Kind = KindPreLoaderZip, Repo = "LiteLDev/PreLoader", Tag = "v1.16.8", AssetName = "preloader-v1.16.8-windows-x64.zip" },
                    new LeviPackageSpec { Kind = KindPeEditorExe, Repo = "LiteLDev/PeEditor", Tag = "v3.9.3", AssetName = "PeEditor.exe" },
                    new LeviPackageSpec { Kind = KindRuntimeDataZip, Repo = "LiteLDev/bedrock-runtime-data", Tag = RuntimeDataTag, AssetName = "bedrock-runtime-data-" + RuntimeDataTag + "-windows-x64.zip" },
                    new LeviPackageSpec { Kind = KindCrashLoggerZip, Repo = "LiteLDev/CrashLogger", Tag = "v1.4.0", AssetName = "CrashLogger-windows-x64.zip" }
                };

                for (int i = 0; i < packages.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    progress?.Report(20.0 + i * 65.0 / packages.Count);
                    LeviPackageSpec spec = packages[i];
                    string cachedFile = await DownloadAssetAsync(spec, cancellationToken).ConfigureAwait(false);
                    if (spec.Kind == KindPeEditorExe)
                    {
                        File.Copy(cachedFile, Path.Combine(gameFull, "PeEditor.exe"), true);
                    }
                    else
                    {
                        ExtractPackageArchive(cachedFile, gameFull, spec.Kind);
                    }

                    progress?.Report(20.0 + (i + 1) * 65.0 / packages.Count);
                }

                string preLoaderDll = Path.Combine(gameFull, "PreLoader.dll");
                string peEditorPath = Path.Combine(gameFull, "PeEditor.exe");
                string runtimeDataDir = Path.Combine(gameFull, "bedrock_runtime_data");
                string crashLoggerExe = Path.Combine(gameFull, "mods", "LeviLamina", "CrashLogger.exe");
                if (!File.Exists(existingDll) || !File.Exists(preLoaderDll) || !File.Exists(peEditorPath)
                    || !File.Exists(crashLoggerExe) || !File.Exists(runtimeDataDir)
                    || new FileInfo(runtimeDataDir).Length == 0)
                {
                    throw new InvalidOperationException("LeviLamina installation verification failed: required files or runtime data missing");
                }

                progress?.Report(85);
                string backupExe = Path.Combine(gameFull, "Minecraft.Windows.exe.bak");
                if (!File.Exists(backupExe))
                {
                    RunResult peResult = await RunPeEditorAsync(peEditorPath, gameFull, cancellationToken).ConfigureAwait(false);
                    if (!File.Exists(backupExe))
                    {
                        throw new InvalidOperationException("PeEditor patching failed to produce Minecraft.Windows.exe.bak (exit " + peResult.ExitCode + "): " + Tail(peResult.Output, 600));
                    }
                }

                progress?.Report(98);
                WriteMarker(gameFull, LeviLaminaLoader, targetVersion);
                progress?.Report(100);
                return targetVersion;
            }
            finally
            {
                InstallLock.Release();
            }
        }

        internal static string MapLeviZipEntry(string kind, string entryFullName)
        {
            if (string.IsNullOrWhiteSpace(entryFullName))
            {
                return null;
            }

            string normalized = entryFullName.Replace('\\', '/');
            if (normalized.EndsWith("/", StringComparison.Ordinal) || normalized.StartsWith("/", StringComparison.Ordinal)
                || normalized.Contains(":") || IsUnsafeSegments(normalized))
            {
                return null;
            }

            if (kind == KindLeviZip)
            {
                const string prefix = "LeviLamina/";
                if (!normalized.StartsWith(prefix, StringComparison.Ordinal))
                {
                    return null;
                }

                string rest = normalized.Substring(prefix.Length);
                if (string.IsNullOrEmpty(rest) || rest.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                return "mods/LeviLamina/" + rest;
            }

            if (kind == KindPreLoaderZip)
            {
                return normalized.EndsWith("bin/PreLoader.dll", StringComparison.OrdinalIgnoreCase) ? "PreLoader.dll" : null;
            }

            if (kind == KindRuntimeDataZip)
            {
                if (string.Equals(normalized, "bedrock_runtime_data", StringComparison.Ordinal)
                    || normalized.EndsWith("/bedrock_runtime_data", StringComparison.Ordinal)) return "bedrock_runtime_data";
                string rest = normalized.StartsWith("bedrock_runtime_data/", StringComparison.Ordinal)
                    ? normalized.Substring("bedrock_runtime_data/".Length)
                    : string.Empty;
                return string.IsNullOrEmpty(rest) ? null : "bedrock_runtime_data/" + rest;
            }

            if (kind == KindCrashLoggerZip)
            {
                return string.Equals(Path.GetFileName(normalized), "CrashLogger.exe", StringComparison.OrdinalIgnoreCase)
                    ? "mods/LeviLamina/CrashLogger.exe"
                    : null;
            }

            return null;
        }

        private async Task<string> DownloadAssetAsync(LeviPackageSpec spec, CancellationToken cancellationToken)
        {
            string apiPath = "repos/" + spec.Repo + "/releases/tags/" + spec.Tag;
            string metadataJson = await FetchReleaseMetadataAsync(apiPath, cancellationToken).ConfigureAwait(false);
            JNode root = JNode.Parse(metadataJson);
            JNode assets = root != null ? root["assets"] : null;
            JNode asset = null;
            if (assets != null && assets.Type == JNodeType.Array)
            {
                for (int i = 0; i < assets.Count; i++)
                {
                    if (string.Equals(ReadString(assets.Get(i), "name"), spec.AssetName, StringComparison.Ordinal))
                    {
                        asset = assets.Get(i);
                        break;
                    }
                }
            }

            if (asset == null)
            {
                throw new InvalidOperationException("Release asset not found for " + spec.Repo + " tag " + spec.Tag + ": " + spec.AssetName);
            }

            string browserUrl = ReadString(asset, "browser_download_url");
            if (string.IsNullOrWhiteSpace(browserUrl))
            {
                throw new InvalidOperationException("Release asset has no browser_download_url: " + spec.AssetName);
            }

            JNode sizeNode = asset["size"];
            if (sizeNode != null && sizeNode.Type == JNodeType.Number && sizeNode.AsNumber() > MaxDownloadBytes)
            {
                throw new InvalidDataException("Release asset exceeds size limit: " + spec.AssetName);
            }

            string expectedSha = ParseDigestSha(asset);
            if (expectedSha == null)
            {
                string fallback;
                if (FallbackSha256ByAsset.TryGetValue(spec.AssetName, out fallback))
                {
                    expectedSha = fallback;
                }
            }

            string cacheDir = Path.Combine(_storageRoot, "tools", "levi-cache");
            Directory.CreateDirectory(cacheDir);
            string safeTag = SanitizeFileName(spec.Tag);
            string cachePath = Path.Combine(cacheDir, safeTag + "-" + spec.AssetName);
            if (expectedSha != null && File.Exists(cachePath) && ComputeFileSha256(cachePath).Equals(expectedSha, StringComparison.OrdinalIgnoreCase))
            {
                return cachePath;
            }

            var urls = new List<string>();
            if (browserUrl.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
            {
                urls.Add(GhProxyPrefix + browserUrl);
            }
            urls.Add(browserUrl);

            Exception lastError = null;
            foreach (string url in urls)
            {
                string partPath = cachePath + ".part";
                try
                {
                    using (var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                    {
                        cts.CancelAfter(TimeSpan.FromSeconds(DownloadTimeoutSeconds));
                        using (var request = new HttpRequestMessage(HttpMethod.Get, url))
                        {
                            request.Headers.TryAddWithoutValidation("User-Agent", "MoonLauncher");
                            using (HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false))
                            {
                                response.EnsureSuccessStatusCode();
                                using (Stream input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                                using (var output = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None))
                                {
                                    var buffer = new byte[81920];
                                    long total = 0;
                                    while (true)
                                    {
                                        int read = await input.ReadAsync(buffer, 0, buffer.Length, cts.Token).ConfigureAwait(false);
                                        if (read == 0)
                                        {
                                            break;
                                        }

                                        total += read;
                                        if (total > MaxDownloadBytes)
                                        {
                                            throw new InvalidDataException("Download exceeds size limit: " + spec.AssetName);
                                        }

                                        output.Write(buffer, 0, read);
                                    }
                                }
                            }
                        }
                    }

                    if (new FileInfo(partPath).Length <= 0)
                    {
                        throw new InvalidDataException("Downloaded file is empty: " + spec.AssetName);
                    }

                    if (expectedSha != null)
                    {
                        string actual = ComputeFileSha256(partPath);
                        if (!actual.Equals(expectedSha, StringComparison.OrdinalIgnoreCase))
                        {
                            throw new InvalidDataException("SHA256 mismatch for " + spec.AssetName + ": " + actual);
                        }
                    }

                    if (spec.Kind != KindPeEditorExe)
                    {
                        using (var stream = File.OpenRead(partPath))
                        using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
                        {
                            if (archive.Entries.Count == 0)
                            {
                                throw new InvalidDataException("Archive has no entries: " + spec.AssetName);
                            }
                        }
                    }

                    if (File.Exists(cachePath))
                    {
                        File.Delete(cachePath);
                    }

                    File.Move(partPath, cachePath);
                    return cachePath;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    TryDeleteFile(partPath);
                    throw;
                }
                catch (Exception ex)
                {
                    lastError = ex;
                    TryDeleteFile(partPath);
                }
            }

            throw new InvalidOperationException("Failed to download release asset: " + spec.AssetName, lastError);
        }

        private async Task<string> FetchReleaseMetadataAsync(string apiPath, CancellationToken cancellationToken)
        {
            string direct = GitHubApiRoot + apiPath;
            var urls = new List<string> { direct };
            if (direct.StartsWith("https://api.github.com/", StringComparison.OrdinalIgnoreCase))
            {
                urls.Add(GhProxyPrefix + direct);
            }

            Exception lastError = null;
            foreach (string url in urls)
            {
                try
                {
                    using (var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                    {
                        cts.CancelAfter(ApiTimeout);
                        using (var request = new HttpRequestMessage(HttpMethod.Get, url))
                        {
                            request.Headers.TryAddWithoutValidation("User-Agent", "MoonLauncher");
                            using (HttpResponseMessage response = await _http.SendAsync(request, cts.Token).ConfigureAwait(false))
                            {
                                if (!response.IsSuccessStatusCode)
                                {
                                    throw new HttpRequestException("GitHub API HTTP " + (int)response.StatusCode);
                                }

                                return await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                            }
                        }
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    lastError = ex;
                }
            }

            throw new InvalidOperationException("Failed to fetch GitHub release metadata: " + apiPath, lastError);
        }

        private static void ExtractPackageArchive(string archivePath, string gameDir, string kind)
        {
            string rootPrefix = Path.GetFullPath(gameDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            using (var stream = File.OpenRead(archivePath))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    string relative = MapLeviZipEntry(kind, entry.FullName);
                    if (string.IsNullOrEmpty(relative))
                    {
                        continue;
                    }

                    string targetPath = Path.GetFullPath(Path.Combine(gameDir, relative.Replace('/', Path.DirectorySeparatorChar)));
                    if (!targetPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException("Archive entry escapes game directory: " + entry.FullName);
                    }

                    string parent = Path.GetDirectoryName(targetPath);
                    if (!string.IsNullOrEmpty(parent))
                    {
                        Directory.CreateDirectory(parent);
                    }

                    using (Stream input = entry.Open())
                    using (var output = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        input.CopyTo(output);
                    }
                }
            }
        }

        private static async Task<RunResult> RunPeEditorAsync(string peEditorPath, string gameDir, CancellationToken cancellationToken)
        {
            var psi = new ProcessStartInfo
            {
                FileName = peEditorPath,
                Arguments = "-mb --exe Minecraft.Windows.exe --inplace",
                WorkingDirectory = gameDir,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            using (var process = new Process { StartInfo = psi, EnableRaisingEvents = true })
            {
                if (!process.Start())
                {
                    throw new InvalidOperationException("Failed to start PeEditor.exe");
                }

                Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
                Task<string> stderrTask = process.StandardError.ReadToEndAsync();
                DateTime deadline = DateTime.UtcNow.Add(PeEditorTimeout);
                while (!process.HasExited)
                {
                    if (cancellationToken.IsCancellationRequested || DateTime.UtcNow >= deadline)
                    {
                        TryKill(process);
                        try { await Task.WhenAny(Task.WhenAll(stdoutTask, stderrTask), Task.Delay(5000)).ConfigureAwait(false); } catch { }
                        cancellationToken.ThrowIfCancellationRequested();
                        throw new InvalidOperationException("PeEditor timed out after " + (int)PeEditorTimeout.TotalSeconds + " seconds");
                    }

                    await Task.Delay(100).ConfigureAwait(false);
                }

                process.WaitForExit();
                string stdout = await stdoutTask.ConfigureAwait(false);
                string stderr = await stderrTask.ConfigureAwait(false);
                return new RunResult { ExitCode = process.ExitCode, Output = (stdout + Environment.NewLine + stderr).Trim() };
            }
        }

        private static bool IsUnsafeSegments(string normalizedPath)
        {
            string[] segments = normalizedPath.Split('/');
            foreach (string segment in segments)
            {
                if (segment == "..")
                {
                    return true;
                }
            }

            return false;
        }

        private static string ParseDigestSha(JNode asset)
        {
            string digest = ReadString(asset, "digest");
            if (string.IsNullOrEmpty(digest) || !digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            string hex = digest.Substring(7).Trim();
            if (hex.Length != 64 || !IsHex(hex))
            {
                return null;
            }

            return hex.ToLowerInvariant();
        }

        private static string ComputeFileSha256(string path)
        {
            using (SHA256 sha = SHA256.Create())
            using (Stream stream = File.OpenRead(path))
            {
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", string.Empty).ToLowerInvariant();
            }
        }

        private static string SanitizeFileName(string value)
        {
            var builder = new StringBuilder(value.Length);
            foreach (char c in value)
            {
                builder.Append(char.IsLetterOrDigit(c) || c == '.' || c == '-' || c == '_' ? c : '_');
            }

            return builder.ToString();
        }

        private static void TryKill(Process process)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill();
                }
            }
            catch
            {
            }
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch
            {
            }
        }

        private static string ReadString(JNode node, string key)
        {
            JNode value = node == null ? null : node[key];
            return value != null && value.Type == JNodeType.String ? value.AsString() : null;
        }

        private static bool IsHex(string value)
        {
            foreach (char c in value)
            {
                bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!ok)
                {
                    return false;
                }
            }

            return true;
        }

        private static string Tail(string value, int maxLength)
        {
            if (string.IsNullOrEmpty(value) || value.Length <= maxLength)
            {
                return value ?? string.Empty;
            }

            return value.Substring(value.Length - maxLength);
        }

        private sealed class LeviPackageSpec
        {
            public string Kind { get; set; }
            public string Repo { get; set; }
            public string Tag { get; set; }
            public string AssetName { get; set; }
        }

        private sealed class RunResult
        {
            public int ExitCode { get; set; }
            public string Output { get; set; }
        }
    }
}
