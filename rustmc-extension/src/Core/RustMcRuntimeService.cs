using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MoonLauncher.Core.Game;

namespace MoonLauncher.RustMcExtension.Core
{
    public sealed partial class RustMcRuntimeService : IRustMcRuntimeService
    {
        internal const string AssetName = "horizon-windows-x64.zip";
        internal const string ExeName = "horizon-client.exe";
        internal const string InfoFileName = "ml-client-info.json";
        private const string ZipRootPrefix = "horizon-windows-x64/";
        private const string DistReleasesUrl = "https://dl.playhorizon.dev/dist/releases.json";
        private static readonly char[] InvalidFileChars = Path.GetInvalidFileNameChars()
            .Concat(new[] { '<', '>', ':', '"', '/', '\\', '|', '?', '*' }).Distinct().ToArray();
        private static readonly Regex DateRegex = new Regex("(\\d{4}-\\d{2}-\\d{2})", RegexOptions.Compiled);
        private readonly HttpClient _http;

        public RustMcRuntimeService(string storageRoot, HttpClient httpClient = null,
            Func<CancellationToken, Task<IGameSession>> sessionProvider = null,
            IHorizonProcessRunner processRunner = null,
            int observeSeconds = 15,
            MoonLauncher.Core.Settings.Settings downloadSettings = null)
        {
            if (string.IsNullOrWhiteSpace(storageRoot)) throw new ArgumentException("storageRoot is required", nameof(storageRoot));
            StorageRoot = Path.GetFullPath(storageRoot);
            OfficialDataDirectory = Path.Combine(StorageRoot, "official-data");
            VersionsDirectory = Path.Combine(OfficialDataDirectory, "versions");
            ArchivesDirectory = Path.Combine(StorageRoot, "archives");
            ResourcePacksDirectory = Path.Combine(StorageRoot, "resourcepacks");
            _http = httpClient ?? DirectHttpClientFactory.Create(Timeout.InfiniteTimeSpan);
            _sessionProvider = sessionProvider;
            _runner = processRunner ?? new DefaultHorizonProcessRunner();
            _observeSeconds = Math.Max(1, observeSeconds);
            _downloadSettings = downloadSettings;
            EnsureDirectories();
        }

        public string StorageRoot { get; }
        public string OfficialDataDirectory { get; }
        public string VersionsDirectory { get; }
        public string ArchivesDirectory { get; }
        public string ResourcePacksDirectory { get; }
        public string GameInstanceDirectory { get { return Path.Combine(StorageRoot, "game-instance"); } }

        public void EnsureDirectories()
        {
            Directory.CreateDirectory(VersionsDirectory);
            Directory.CreateDirectory(ArchivesDirectory);
            Directory.CreateDirectory(ResourcePacksDirectory);
        }

        internal string GetArchivePathForTag(string tag)
        {
            return Path.Combine(ArchivesDirectory, SanitizeDirectoryName(tag) + "-game.zip");
        }

        internal static string SanitizeDirectoryName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "rustmc";
            var sb = new StringBuilder(name.Length);
            foreach (char ch in name)
            {
                if (ch < 32 || InvalidFileChars.Contains(ch)) sb.Append('-');
                else sb.Append(ch);
            }
            string cleaned = sb.ToString().Trim();
            while (cleaned.EndsWith(".", StringComparison.Ordinal)) cleaned = cleaned.Substring(0, cleaned.Length - 1);
            if (cleaned.Length > 80) cleaned = cleaned.Substring(0, 80);
            cleaned = cleaned.TrimEnd(' ', '.');
            return string.IsNullOrEmpty(cleaned) ? "rustmc" : cleaned;
        }

        internal static string GetSafeKey(string tag)
        {
            string baseName = SanitizeDirectoryName(tag);
            byte[] hash;
            using (var sha = SHA256.Create()) hash = sha.ComputeHash(Encoding.UTF8.GetBytes(tag ?? string.Empty));
            string suffix = BitConverter.ToString(hash, 0, 4).Replace("-", string.Empty).ToLowerInvariant();
            return baseName + "-" + suffix;
        }

        public List<RustMcLocalPackage> ListInstalled()
        {
            EnsureDirectories();
            var result = new List<RustMcLocalPackage>();
            foreach (string dir in Directory.GetDirectories(VersionsDirectory))
            {
                string name = Path.GetFileName(dir);
                if (name.StartsWith(".partial-", StringComparison.Ordinal) || name.StartsWith(".staging-", StringComparison.Ordinal)) continue;
                string exe = Path.Combine(dir, ExeName);
                if (!File.Exists(exe)) continue;
                RustMcLocalPackage pkg = null;
                string infoPath = Path.Combine(dir, InfoFileName);
                if (File.Exists(infoPath))
                {
                    try { pkg = JsonSerializer.Deserialize<RustMcLocalPackage>(File.ReadAllText(infoPath)); } catch (Exception) { pkg = null; }
                }
                if (pkg == null) pkg = new RustMcLocalPackage();
                string mc = string.IsNullOrWhiteSpace(pkg.McVersion) ? ReadMcVersionFromLock(Path.Combine(dir, "research-lock.json")) : pkg.McVersion;
                pkg.DirectoryPath = Path.GetFullPath(dir);
                pkg.ExecutablePath = Path.GetFullPath(exe);
                if (string.IsNullOrWhiteSpace(pkg.Tag)) pkg.Tag = name;
                if (string.IsNullOrWhiteSpace(mc)) mc = pkg.Version;
                pkg.McVersion = mc ?? string.Empty;
                pkg.Version = pkg.McVersion;
                pkg.TargetMc = pkg.McVersion;
                result.Add(pkg);
            }
            return result.OrderByDescending(p => p.Tag, StringComparer.Ordinal).ToList();
        }

        private static string ReadMcVersionFromLock(string lockPath)
        {
            try
            {
                if (!File.Exists(lockPath)) return string.Empty;
                using (var doc = JsonDocument.Parse(File.ReadAllText(lockPath)))
                {
                    if (doc.RootElement.TryGetProperty("minecraft", out JsonElement mc) && mc.TryGetProperty("version", out JsonElement v) && v.ValueKind == JsonValueKind.String)
                        return v.GetString() ?? string.Empty;
                }
            }
            catch (Exception) { }
            return string.Empty;
        }

        public List<RustMcReleaseItem> GetCachedReleases()
        {
            string cachePath = Path.Combine(ArchivesDirectory, "catalog-cache.json");
            if (!File.Exists(cachePath)) return new List<RustMcReleaseItem>();
            try { return ParseReleasesJson(File.ReadAllText(cachePath)); } catch (Exception) { return new List<RustMcReleaseItem>(); }
        }

        public async Task<List<RustMcReleaseItem>> RefreshReleasesAsync(CancellationToken cancellationToken)
        {
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                cts.CancelAfter(TimeSpan.FromSeconds(60));
                using (var request = new HttpRequestMessage(HttpMethod.Get, DistReleasesUrl))
                {
                    request.Headers.TryAddWithoutValidation("User-Agent", "horizon-launcher/0.2");
                    request.Headers.TryAddWithoutValidation("Accept", "application/json");
                    using (HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, cts.Token).ConfigureAwait(false))
                    {
                        response.EnsureSuccessStatusCode();
                        string json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        List<RustMcReleaseItem> items = ParseReleasesJson(json);
                        string cachePath = Path.Combine(ArchivesDirectory, "catalog-cache.json");
                        File.WriteAllText(cachePath + ".tmp", json);
                        if (File.Exists(cachePath)) File.Delete(cachePath);
                        File.Move(cachePath + ".tmp", cachePath);
                        return items;
                    }
                }
            }
        }

        internal static List<RustMcReleaseItem> ParseReleasesJson(string json)
        {
            var list = new List<RustMcReleaseItem>();
            using (JsonDocument outer = JsonDocument.Parse(json))
            {
                if (outer.RootElement.ValueKind != JsonValueKind.Object)
                    throw new JsonException("Dist releases response must be an object");
                string innerJson = json;
                if (outer.RootElement.TryGetProperty("payload", out JsonElement payloadEl) && payloadEl.ValueKind == JsonValueKind.String)
                    innerJson = Encoding.UTF8.GetString(Convert.FromBase64String(payloadEl.GetString()));
                using (JsonDocument doc = JsonDocument.Parse(innerJson))
                {
                    JsonElement root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("tags", out JsonElement tags) || tags.ValueKind != JsonValueKind.Array)
                        throw new JsonException("Dist payload must contain tags array");
                    var bases = new List<string>();
                    if (root.TryGetProperty("bases", out JsonElement bArr) && bArr.ValueKind == JsonValueKind.Array)
                        foreach (JsonElement b in bArr.EnumerateArray()) if (b.ValueKind == JsonValueKind.String) bases.Add(b.GetString());
                    if (bases.Count == 0)
                        bases.AddRange(new[] { "https://dl.playhorizon.dev/r2/{tag}/{file}", "https://dl.playhorizon.dev/{tag}/{file}" });

                    foreach (JsonElement node in tags.EnumerateArray())
                    {
                        if (node.ValueKind != JsonValueKind.Object) continue;
                        string tag = GetString(node, "tag");
                        if (string.IsNullOrWhiteSpace(tag)) continue;
                        if (tag.StartsWith("launcher@", StringComparison.Ordinal) || tag.StartsWith("launcher-v", StringComparison.Ordinal) || tag.StartsWith("sdk-", StringComparison.Ordinal)) continue;
                        bool isNightly = tag.StartsWith("nightly-", StringComparison.Ordinal);
                        if (!isNightly && !Regex.IsMatch(tag, "^v\\d")) continue;
                        if (!node.TryGetProperty("files", out JsonElement files) || files.ValueKind != JsonValueKind.Array) continue;
                        string sha = null; long size = 0;
                        foreach (JsonElement f in files.EnumerateArray())
                        {
                            if (!string.Equals(GetString(f, "name"), AssetName, StringComparison.Ordinal)) continue;
                            sha = GetString(f, "sha256")?.ToLowerInvariant();
                            size = f.TryGetProperty("size", out JsonElement sz) && sz.ValueKind == JsonValueKind.Number ? sz.GetInt64() : 0;
                            break;
                        }
                        if (string.IsNullOrWhiteSpace(sha) || sha.Length != 64) continue;
                        string mc = GetString(node, "minecraft");
                        if (string.IsNullOrWhiteSpace(mc)) mc = GetString(node, "minecraft_version") ?? string.Empty;
                        string title = GetString(node, "title") ?? tag;
                        var urls = bases.Select(b => b.Replace("{tag}", Uri.EscapeDataString(tag)).Replace("{file}", Uri.EscapeDataString(AssetName))).ToList();
                        string datePart = ExtractDate(tag + " " + title);
                        DateTimeOffset published = DateTimeOffset.MinValue;
                        if (datePart != null) DateTimeOffset.TryParse(datePart, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out published);
                        list.Add(new RustMcReleaseItem
                        {
                            Tag = tag,
                            Version = mc,
                            McVersion = mc,
                            Title = title,
                            Channel = isNightly ? "preview" : "release",
                            TargetMc = mc,
                            DownloadUrls = urls,
                            DownloadUrl = urls[0],
                            BrowserUrl = urls.Count > 1 ? urls[1] : urls[0],
                            Sha256SumsUrl = "https://dl.playhorizon.dev/" + tag + "/SHA256SUMS",
                            SumsSha256 = GetString(node, "sums") ?? string.Empty,
                            Size = size,
                            Sha256 = sha,
                            PublishedAt = published
                        });
                    }
                }
            }
            return list.OrderByDescending(x => x.PublishedAt).ThenByDescending(x => x.Tag, StringComparer.Ordinal).ToList();
        }

        internal static string ExtractDate(string text)
        {
            Match m = DateRegex.Match(text ?? string.Empty);
            return m.Success ? m.Groups[1].Value : null;
        }

        internal static string ParseSha256Sums(string content, string fileName)
        {
            if (string.IsNullOrWhiteSpace(content)) return null;
            foreach (string rawLine in content.Split('\n'))
            {
                string line = rawLine.Trim();
                if (line.Length == 0) continue;
                string[] parts = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) continue;
                string hex = parts[0].Trim();
                string entryName = parts[parts.Length - 1].Trim().TrimStart('*');
                if (hex.Length != 64 || !hex.All(Uri.IsHexDigit)) continue;
                if (string.Equals(entryName, fileName, StringComparison.Ordinal)) return hex.ToLowerInvariant();
            }
            return null;
        }

        public async Task<RustMcLocalPackage> DownloadAndInstallAsync(RustMcReleaseItem item, IProgress<double> progress, CancellationToken cancellationToken)
        {
            if (item == null) throw new ArgumentNullException(nameof(item));
            EnsureDirectories();
            string safeDir = SanitizeDirectoryName(item.Tag);
            string targetDir = Path.Combine(VersionsDirectory, safeDir);
            string targetExe = Path.Combine(targetDir, ExeName);
            RustMcLocalPackage already = ListInstalled().FirstOrDefault(p => string.Equals(p.Tag, item.Tag, StringComparison.Ordinal) && File.Exists(p.ExecutablePath));
            if (already != null) { progress?.Report(100); return already; }
            if (File.Exists(targetExe)) { progress?.Report(100); return BuildLocalFromDir(targetDir); }

            string expectedSha = (item.Sha256 ?? string.Empty).Trim().ToLowerInvariant();
            string archivePath = GetArchivePathForTag(item.Tag);
            bool cachedOk = File.Exists(archivePath)
                && (item.Size <= 0 || new FileInfo(archivePath).Length == item.Size)
                && string.Equals(ComputeSha256Hex(archivePath), expectedSha, StringComparison.OrdinalIgnoreCase);
            if (!cachedOk)
            {
                await DownloadArchiveAsync(item, archivePath, progress, cancellationToken).ConfigureAwait(false);
            }
            else progress?.Report(70);

            await TryCacheSumsAsync(item, cancellationToken).ConfigureAwait(false);
            progress?.Report(75);
            string staging = Path.Combine(VersionsDirectory, ".partial-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            try
            {
                using (var fs = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                    ExtractClientZip(fs, staging);
                string sourceDir = FindExeRoot(staging);
                string sourceExe = Path.Combine(sourceDir, ExeName);
                var exeInfo = new FileInfo(sourceExe);
                if (!exeInfo.Exists || exeInfo.Length <= 0) throw new InvalidDataException("horizon-client.exe missing in archive");
                string mc = ReadMcVersionFromLock(Path.Combine(sourceDir, "research-lock.json"));
                if (string.IsNullOrEmpty(mc)) mc = item.McVersion;
                var meta = new RustMcLocalPackage { Tag = item.Tag, Version = mc, McVersion = mc, Title = item.Title };
                File.WriteAllText(Path.Combine(sourceDir, InfoFileName), JsonSerializer.Serialize(meta));
                progress?.Report(90);
                if (!string.Equals(Path.GetFullPath(sourceDir), Path.GetFullPath(staging), StringComparison.OrdinalIgnoreCase))
                {
                    string tempMove = staging + "-move";
                    Directory.Move(sourceDir, tempMove);
                    Directory.Delete(staging, true);
                    staging = tempMove;
                }
                if (Directory.Exists(targetDir)) Directory.Delete(targetDir, true);
                Directory.Move(staging, targetDir);
                staging = null;
                progress?.Report(100);
                return BuildLocalFromDir(targetDir);
            }
            finally
            {
                if (staging != null && Directory.Exists(staging)) { try { Directory.Delete(staging, true); } catch (Exception) { } }
            }
        }

        private async Task DownloadArchiveAsync(RustMcReleaseItem item, string archivePath, IProgress<double> progress, CancellationToken ct)
        {
            var urls = item.DownloadUrls != null && item.DownloadUrls.Count > 0 ? item.DownloadUrls.ToList() : new List<string>();
            if (urls.Count == 0 && !string.IsNullOrWhiteSpace(item.DownloadUrl)) urls.Add(item.DownloadUrl);
            if (urls.Count == 0 && !string.IsNullOrWhiteSpace(item.BrowserUrl)) urls.Add(item.BrowserUrl);
            string partPath = archivePath + ".part";
            var errors = new List<string>();
            string expectedSha = (item.Sha256 ?? string.Empty).Trim().ToLowerInvariant();
            foreach (string url in urls)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    {
                        cts.CancelAfter(TimeSpan.FromSeconds(240));
                        if (File.Exists(partPath)) File.Delete(partPath);
                        using (var request = new HttpRequestMessage(HttpMethod.Get, url))
                        {
                            request.Headers.TryAddWithoutValidation("User-Agent", "horizon-launcher/0.2");
                            using (HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false))
                            {
                                response.EnsureSuccessStatusCode();
                                long? total = response.Content.Headers.ContentLength ?? (item.Size > 0 ? item.Size : (long?)null);
                                using (Stream input = await response.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false))
                                using (var output = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None))
                                {
                                    byte[] buffer = new byte[131072];
                                    long written = 0;
                                    int read;
                                    while ((read = await input.ReadAsync(buffer, 0, buffer.Length, cts.Token).ConfigureAwait(false)) > 0)
                                    {
                                        await output.WriteAsync(buffer, 0, read, cts.Token).ConfigureAwait(false);
                                        written += read;
                                        if (total.HasValue && total.Value > 0) progress?.Report(Math.Min(70, written * 70.0 / total.Value));
                                    }
                                }
                            }
                        }
                        bool sizeOk = item.Size <= 0 || new FileInfo(partPath).Length == item.Size;
                        if (!sizeOk || !string.Equals(ComputeSha256Hex(partPath), expectedSha, StringComparison.OrdinalIgnoreCase))
                        {
                            File.Delete(partPath);
                            errors.Add("size or sha256 mismatch");
                            continue;
                        }
                        if (File.Exists(archivePath)) File.Delete(archivePath);
                        File.Move(partPath, archivePath);
                        progress?.Report(70);
                        return;
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    errors.Add(ShortText(ex.Message));
                    if (File.Exists(partPath)) { try { File.Delete(partPath); } catch (Exception) { } }
                }
            }
            throw new InvalidOperationException(string.Format(CultureInfo.CurrentCulture, L.Plugin.ErrorDownloadFormat, ShortText(string.Join("; ", errors))));
        }

        private async Task TryCacheSumsAsync(RustMcReleaseItem item, CancellationToken ct)
        {
            try
            {
                string url = string.IsNullOrWhiteSpace(item.Sha256SumsUrl) ? "https://dl.playhorizon.dev/" + item.Tag + "/SHA256SUMS" : item.Sha256SumsUrl;
                using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    cts.CancelAfter(TimeSpan.FromSeconds(20));
                    using (var request = new HttpRequestMessage(HttpMethod.Get, url))
                    {
                        request.Headers.TryAddWithoutValidation("User-Agent", "horizon-launcher/0.2");
                        using (HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false))
                        {
                            if (!response.IsSuccessStatusCode) return;
                            byte[] bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                            if (!string.IsNullOrWhiteSpace(item.SumsSha256))
                            {
                                string fileHash = BitConverter.ToString(SHA256.Create().ComputeHash(bytes)).Replace("-", string.Empty).ToLowerInvariant();
                                if (!string.Equals(fileHash, item.SumsSha256, StringComparison.OrdinalIgnoreCase)) return;
                            }
                            File.WriteAllBytes(GetArchivePathForTag(item.Tag) + ".sha256sums", bytes);
                        }
                    }
                }
            }
            catch (Exception) { }
        }

        internal static void ExtractClientZip(Stream zipStream, string destinationDir)
        {
            string rootFull = Path.GetFullPath(destinationDir);
            string rootSep = rootFull.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal) ? rootFull : rootFull + Path.DirectorySeparatorChar;
            Directory.CreateDirectory(rootFull);
            using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Read, true))
            {
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    string raw = (entry.FullName ?? string.Empty).Replace('\\', '/').TrimStart('/');
                    string sub = raw.StartsWith(ZipRootPrefix, StringComparison.Ordinal) ? raw.Substring(ZipRootPrefix.Length) : raw;
                    if (string.IsNullOrWhiteSpace(sub)) continue;
                    string[] parts = sub.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length == 0) continue;
                    if (parts[0].Equals("crates", StringComparison.OrdinalIgnoreCase) || parts[0].Equals("tools", StringComparison.OrdinalIgnoreCase)) continue;
                    if (Array.Exists(parts, p => p == "..")) continue;
                    string combined = Path.GetFullPath(Path.Combine(rootFull, string.Join("/", parts)));
                    if (!combined.StartsWith(rootSep, StringComparison.OrdinalIgnoreCase)) continue;
                    if (sub.EndsWith("/", StringComparison.Ordinal)) continue;
                    string parent = Path.GetDirectoryName(combined);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                    using (Stream input = entry.Open())
                    using (var output = new FileStream(combined, FileMode.Create, FileAccess.Write, FileShare.None))
                        input.CopyTo(output);
                }
            }
        }

        private static string FindExeRoot(string staging)
        {
            string direct = Path.Combine(staging, ExeName);
            if (File.Exists(direct)) return staging;
            foreach (string file in Directory.GetFiles(staging, ExeName, SearchOption.AllDirectories))
                return Path.GetDirectoryName(file);
            throw new InvalidDataException(ExeName + " not found after extraction");
        }

        private static RustMcLocalPackage BuildLocalFromDir(string dir)
        {
            RustMcLocalPackage pkg = null;
            string infoPath = Path.Combine(dir, InfoFileName);
            if (File.Exists(infoPath)) { try { pkg = JsonSerializer.Deserialize<RustMcLocalPackage>(File.ReadAllText(infoPath)); } catch (Exception) { } }
            if (pkg == null) pkg = new RustMcLocalPackage();
            pkg.DirectoryPath = Path.GetFullPath(dir);
            pkg.ExecutablePath = Path.Combine(pkg.DirectoryPath, ExeName);
            if (string.IsNullOrWhiteSpace(pkg.Tag)) pkg.Tag = Path.GetFileName(dir);
            if (string.IsNullOrWhiteSpace(pkg.McVersion)) pkg.McVersion = ReadMcVersionFromLock(Path.Combine(dir, "research-lock.json"));
            pkg.Version = pkg.McVersion;
            pkg.TargetMc = pkg.McVersion;
            return pkg;
        }

        private static string ComputeSha256Hex(string path)
        {
            using (var sha = SHA256.Create())
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", string.Empty).ToLowerInvariant();
        }

        public Task<bool> LaunchAsync(RustMcLocalPackage package, CancellationToken cancellationToken)
        {
            return LaunchAutoAsync(package, null, cancellationToken);
        }

        public void DeleteLocalPackage(RustMcLocalPackage package)
        {
            if (package == null || string.IsNullOrWhiteSpace(package.DirectoryPath)) return;
            string rootFull = Path.GetFullPath(VersionsDirectory);
            string rootSep = rootFull.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal) ? rootFull : rootFull + Path.DirectorySeparatorChar;
            string target = Path.GetFullPath(package.DirectoryPath);
            if (!target.StartsWith(rootSep, StringComparison.OrdinalIgnoreCase)) return;
            if (Directory.Exists(target)) Directory.Delete(target, true);
        }

        private static string GetString(JsonElement obj, string name)
        {
            if (obj.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.String) return el.GetString();
            return null;
        }

        private static string ShortText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            return text.Length <= 200 ? text : text.Substring(0, 200);
        }
    }
}
