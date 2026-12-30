using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MoonLauncher.Core.Game;
using MoonLauncher.Core.Http;

namespace MoonLauncher.RustMcExtension.Core
{
    public sealed partial class RustMcRuntimeService
    {
        private MoonLauncher.Core.Settings.Settings _downloadSettings;

        internal sealed class VanillaInputSet
        {
            public string VersionJson;
            public string ClientJar;
            public string ServerJar;
            public string LibrariesDir;
            public string AssetsDir;
            public string JavaHome;
        }

        internal Func<string, IProgress<string>, CancellationToken, Task<VanillaInputSet>> VanillaFilesOverride { get; set; }

        private async Task<VanillaInputSet> GetVanillaInputsAsync(string mcVersion, string versionDir, IProgress<string> stage, CancellationToken ct)
        {
            if (VanillaFilesOverride != null) return await VanillaFilesOverride(mcVersion, stage, ct).ConfigureAwait(false);
            VanillaInputSet inputs = await DownloadVanillaInputsAsync(mcVersion, stage, ct).ConfigureAwait(false);
            await PinManifestAndLibrariesAsync(versionDir, mcVersion, inputs, ct).ConfigureAwait(false);
            return inputs;
        }

        internal static List<(string RelPath, string Url, string Sha1)> FindMissingLibraryArtifacts(string manifestPath, string librariesDir)
        {
            var result = new List<(string, string, string)>();
            using (var doc = JsonDocument.Parse(File.ReadAllText(manifestPath)))
            {
                if (!doc.RootElement.TryGetProperty("libraries", out JsonElement libs) || libs.ValueKind != JsonValueKind.Array) return result;
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (JsonElement lib in libs.EnumerateArray())
                {
                    if (!lib.TryGetProperty("downloads", out JsonElement dl) || !dl.TryGetProperty("artifact", out JsonElement art)) continue;
                    if (!art.TryGetProperty("path", out JsonElement pEl) || !art.TryGetProperty("url", out JsonElement uEl)) continue;
                    string rel = pEl.GetString();
                    string url = uEl.GetString();
                    if (string.IsNullOrWhiteSpace(rel) || string.IsNullOrWhiteSpace(url) || !seen.Add(rel)) continue;
                    string dest = Path.Combine(librariesDir, rel.Replace('/', Path.DirectorySeparatorChar));
                    string sha = art.TryGetProperty("sha1", out JsonElement sEl) ? sEl.GetString() : null;
                    if (!File.Exists(dest)) result.Add((rel, url, sha));
                    else if (!string.IsNullOrWhiteSpace(sha) && !string.Equals(HashFileSha1(dest), sha, StringComparison.OrdinalIgnoreCase))
                        result.Add((rel, url, sha));
                }
            }
            return result;
        }

        private async Task PinManifestAndLibrariesAsync(string versionDir, string mcVersion, VanillaInputSet inputs, CancellationToken ct)
        {
            string lockPath = Path.Combine(versionDir, "research-lock.json");
            string primarySha = null;
            using (var lockDoc = JsonDocument.Parse(File.ReadAllText(lockPath)))
            {
                if (lockDoc.RootElement.TryGetProperty("minecraft", out JsonElement mc) && mc.TryGetProperty("manifest_sha1", out JsonElement ms))
                    primarySha = ms.GetString();
            }
            string manifestUrl = !string.IsNullOrWhiteSpace(primarySha)
                ? "https://piston-meta.mojang.com/v1/packages/" + primarySha + "/" + mcVersion + ".json"
                : "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json";
            string pinnedDir = Path.Combine(versionDir, ".local", "minecraft", mcVersion);
            Directory.CreateDirectory(pinnedDir);
            string pinnedPath = Path.Combine(pinnedDir, "manifest.json");

            if (!string.IsNullOrWhiteSpace(primarySha))
                await DownloadCheckedAsync(manifestUrl, pinnedPath, primarySha, ct).ConfigureAwait(false);
            inputs.VersionJson = pinnedPath;

            List<(string RelPath, string Url, string Sha1)> missing = FindMissingLibraryArtifacts(pinnedPath, inputs.LibrariesDir);
            if (missing.Count > 0)
            {
                using (var sem = new SemaphoreSlim(10, 10))
                {
                    var tasks = missing.Select(item => Task.Run(async () =>
                    {
                        await sem.WaitAsync(ct).ConfigureAwait(false);
                        try
                        {
                            string dest = Path.Combine(inputs.LibrariesDir, item.RelPath.Replace('/', Path.DirectorySeparatorChar));
                            await DownloadCheckedAsync(item.Url, dest, item.Sha1, ct).ConfigureAwait(false);
                        }
                        finally { sem.Release(); }
                    })).ToArray();
                    await Task.WhenAll(tasks).ConfigureAwait(false);
                }
            }
        }

        private async Task DownloadCheckedAsync(string url, string targetPath, string expectedSha1, CancellationToken ct)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(targetPath));
            string part = targetPath + ".part";
            using (var request = new HttpRequestMessage(HttpMethod.Get, url))
            {
                request.Headers.TryAddWithoutValidation("User-Agent", "MoonLauncher");
                using (HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                {
                    response.EnsureSuccessStatusCode();
                    using (Stream input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
                    using (var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
                        await input.CopyToAsync(output, ct).ConfigureAwait(false);
                }
            }
            if (!string.IsNullOrWhiteSpace(expectedSha1) && !string.Equals(HashFileSha1(part), expectedSha1, StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(part); } catch (Exception) { }
                throw new InvalidOperationException(L.Plugin.ErrorHash);
            }
            if (File.Exists(targetPath)) File.Delete(targetPath);
            File.Move(part, targetPath);
        }

        private async Task<VanillaInputSet> DownloadVanillaInputsAsync(string mcVersion, IProgress<string> stage, CancellationToken ct)
        {
            string vanillaDir = Path.Combine(StorageRoot, "vanilla-mc");
            string javaRoot = Path.Combine(StorageRoot, "java-runtime");
            Directory.CreateDirectory(vanillaDir);
            Directory.CreateDirectory(javaRoot);
            stage?.Report(string.Format(CultureInfo.CurrentCulture, L.Plugin.StageVanillaFormat, mcVersion));

            IHttpClient coreHttp = new NetHttpClient(NetHttpClient.DefaultTimeout, _downloadSettings);
            var downloader = new Downloader(coreHttp, _downloadSettings);
            var install = new InstallService(coreHttp, new RacingDownloader(), downloader, vanillaDir, _downloadSettings, null);
            var progress = new ThrottledInstallProgress(stage);
            string installedId = await install.InstallAsync(loader: VersionLoader.Vanilla, mcVersion: mcVersion, loaderVersion: null, customVersionId: null, progress: progress, cancellationToken: ct, checkpoint: null, allowExisting: true).ConfigureAwait(false);

            var javaManager = new JavaManager(coreHttp, downloader, javaRoot, _downloadSettings, null);
            var javaFacade = new JavaSettingsFacade(javaRoot, javaManager);
            JavaRuntimeOption javaOpt = await javaFacade.DownloadJavaAsync("mojang", 25).ConfigureAwait(false);
            string javaHome = ResolveJavaHome(javaOpt.Path);

            string versionJson = Path.Combine(vanillaDir, "versions", installedId, installedId + ".json");
            string clientJar = Path.Combine(vanillaDir, "versions", installedId, installedId + ".jar");
            string serverJar = Path.Combine(vanillaDir, "versions", installedId, "server.jar");
            await EnsureServerJarAsync(versionJson, serverJar, ct).ConfigureAwait(false);

            if (!File.Exists(clientJar) || !File.Exists(versionJson)) throw new FileNotFoundException("Vanilla client files incomplete");
            return new VanillaInputSet
            {
                VersionJson = versionJson,
                ClientJar = clientJar,
                ServerJar = serverJar,
                LibrariesDir = Path.Combine(vanillaDir, "libraries"),
                AssetsDir = Path.Combine(vanillaDir, "assets"),
                JavaHome = javaHome
            };
        }

        private async Task EnsureServerJarAsync(string versionJsonPath, string targetPath, CancellationToken ct)
        {
            string url;
            string sha1;
            using (var doc = JsonDocument.Parse(File.ReadAllText(versionJsonPath)))
            {
                JsonElement server = doc.RootElement.GetProperty("downloads").GetProperty("server");
                url = server.GetProperty("url").GetString();
                sha1 = server.TryGetProperty("sha1", out JsonElement sh) ? sh.GetString() : null;
            }
            if (File.Exists(targetPath) && (sha1 == null || string.Equals(HashFileSha1(targetPath), sha1, StringComparison.OrdinalIgnoreCase))) return;

            using (var request = new HttpRequestMessage(HttpMethod.Get, url))
            {
                request.Headers.TryAddWithoutValidation("User-Agent", "MoonLauncher");
                using (HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                {
                    response.EnsureSuccessStatusCode();
                    string part = targetPath + ".part";
                    using (Stream input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
                    using (var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
                        await input.CopyToAsync(output, ct).ConfigureAwait(false);
                    if (sha1 != null && !string.Equals(HashFileSha1(part), sha1, StringComparison.OrdinalIgnoreCase))
                    {
                        File.Delete(part);
                        throw new InvalidOperationException("Server jar sha1 mismatch");
                    }
                    if (File.Exists(targetPath)) File.Delete(targetPath);
                    File.Move(part, targetPath);
                }
            }
        }

        private static string HashFileSha1(string path)
        {
            using (var sha = SHA1.Create())
            using (var s = File.OpenRead(path)) return BitConverter.ToString(sha.ComputeHash(s)).Replace("-", string.Empty).ToLowerInvariant();
        }

        private static string ResolveJavaHome(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new InvalidOperationException("Java runtime path empty");
            if (Directory.Exists(path)) return path;
            string dir = Path.GetDirectoryName(path);
            return string.Equals(Path.GetFileName(dir), "bin", StringComparison.OrdinalIgnoreCase) ? Directory.GetParent(dir).FullName : dir;
        }

        private sealed class ThrottledInstallProgress : IProgress<InstallProgressInfo>
        {
            private readonly IProgress<string> _outer;
            private DateTime _last;
            public ThrottledInstallProgress(IProgress<string> outer) { _outer = outer; }
            public void Report(InstallProgressInfo value)
            {
                if (value == null || _outer == null) return;
                DateTime now = DateTime.UtcNow;
                if ((now - _last).TotalMilliseconds < 500 && value.Ratio < 0.999) return;
                _last = now;
                _outer.Report(value.Stage ?? string.Empty);
            }
        }
    }
}
