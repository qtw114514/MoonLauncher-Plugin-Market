using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MoonLauncher.RustMcExtension.Core
{
    public sealed class HorizonCommunityItem
    {
        public string Id { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Summary { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public List<string> Authors { get; set; } = new List<string>();
        public string IconUrl { get; set; } = string.Empty;
        public string Version { get; set; } = string.Empty;
        public string Game { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public string DownloadUrl { get; set; } = string.Empty;
        public long Size { get; set; }
        public string Sha256 { get; set; } = string.Empty;
        public string AuthorsText { get { return string.Join(", ", Authors.Where(a => !string.IsNullOrWhiteSpace(a))); } }
    }

    public sealed class HorizonCommunityCatalogService
    {
        private const string PrimaryIndexUrl = "https://horizon-rust.github.io/horizon-mods/index.json";
        private const string MirrorIndexUrl = "https://dl.playhorizon.dev/mods/pages/index.json";
        private static readonly HttpClient Http = DirectHttpClientFactory.Create(TimeSpan.FromSeconds(90));
        private readonly string _storageRoot;
        private readonly string _gameDir;
        private readonly string _catalogDir;
        private readonly SemaphoreSlim _loadGate = new SemaphoreSlim(1, 1);
        private List<HorizonCommunityItem> _memory;

        public HorizonCommunityCatalogService(string storageRoot, string gameDir)
        {
            _storageRoot = storageRoot;
            _gameDir = gameDir;
            _catalogDir = Path.Combine(storageRoot, "catalog");
            Directory.CreateDirectory(_catalogDir);
            Directory.CreateDirectory(gameDir);
        }

        public string GameDirectory { get { return _gameDir; } }

        public static bool MatchesCategory(string category, HorizonCommunityItem item)
        {
            if (item == null) return false;
            switch (category)
            {
                case "mods": return string.Equals(item.Kind, "mod", StringComparison.Ordinal);
                case "shaders": return string.Equals(item.Kind, "shader", StringComparison.Ordinal) || string.Equals(item.Kind, "shaderpack", StringComparison.Ordinal);
                case "resourcepacks": return string.Equals(item.Kind, "resourcepack", StringComparison.Ordinal);
                default: return false;
            }
        }

        internal static List<HorizonCommunityItem> ParseIndex(string json)
        {
            var result = new List<HorizonCommunityItem>();
            using (var doc = JsonDocument.Parse(json))
            {
                JsonElement root = doc.RootElement;
                var revokedIds = new HashSet<string>(StringComparer.Ordinal);
                var revokedShas = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (root.TryGetProperty("revoked", out JsonElement rev) && rev.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement r in rev.EnumerateArray())
                    {
                        string rid = GetStr(r, "id");
                        string rsha = GetStr(r, "sha256");
                        if (!string.IsNullOrEmpty(rid)) revokedIds.Add(rid);
                        if (!string.IsNullOrEmpty(rsha)) revokedShas.Add(rsha);
                    }
                }
                if (!root.TryGetProperty("projects", out JsonElement projects) || projects.ValueKind != JsonValueKind.Array)
                    return result;
                foreach (JsonElement p in projects.EnumerateArray())
                {
                    string id = GetStr(p, "id");
                    string kind = GetStr(p, "kind");
                    if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(kind) || revokedIds.Contains(id)) continue;
                    if (!p.TryGetProperty("versions", out JsonElement versions) || versions.ValueKind != JsonValueKind.Array || versions.GetArrayLength() == 0) continue;
                    JsonElement latest = versions[0];
                    if (!latest.TryGetProperty("file", out JsonElement file) || file.ValueKind != JsonValueKind.Object) continue;
                    string fileName = GetStr(file, "name");
                    string fileUrl = GetStr(file, "url");
                    string sha = GetStr(file, "sha256") ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(fileName) || string.IsNullOrWhiteSpace(fileUrl)) continue;
                    if (sha.Length > 0 && revokedShas.Contains(sha)) continue;
                    var authors = new List<string>();
                    if (p.TryGetProperty("authors", out JsonElement au) && au.ValueKind == JsonValueKind.Array)
                        foreach (JsonElement a in au.EnumerateArray()) if (a.ValueKind == JsonValueKind.String) authors.Add(a.GetString());
                    if (authors.Count == 0 && p.TryGetProperty("owners", out JsonElement ow) && ow.ValueKind == JsonValueKind.Array)
                        foreach (JsonElement a in ow.EnumerateArray()) if (a.ValueKind == JsonValueKind.String) authors.Add(a.GetString());
                    string game = GetStr(latest, "game") ?? string.Empty;
                    result.Add(new HorizonCommunityItem
                    {
                        Id = id,
                        Kind = kind,
                        Name = GetStr(p, "name") ?? id,
                        Summary = GetStr(p, "summary") ?? string.Empty,
                        Description = GetStr(p, "description") ?? string.Empty,
                        Authors = authors,
                        IconUrl = GetStr(p, "icon") ?? string.Empty,
                        Version = GetStr(latest, "version") ?? string.Empty,
                        Game = game,
                        FileName = fileName,
                        DownloadUrl = fileUrl,
                        Size = file.TryGetProperty("size", out JsonElement sz) && sz.ValueKind == JsonValueKind.Number ? sz.GetInt64() : 0,
                        Sha256 = sha
                    });
                }
            }
            return result;
        }

        public async Task<List<HorizonCommunityItem>> GetAllAsync(CancellationToken ct, bool forceRefresh = false)
        {
            await _loadGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (_memory != null && !forceRefresh) return _memory;
                string cachePath = Path.Combine(_catalogDir, "horizon-mods-index.json");
                string json = null;
                foreach (string url in new[] { PrimaryIndexUrl, MirrorIndexUrl })
                {
                    for (int attempt = 0; attempt < 2 && json == null; attempt++)
                    {
                        try
                        {
                            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                            {
                                cts.CancelAfter(TimeSpan.FromSeconds(30));
                                using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                                {
                                    req.Headers.TryAddWithoutValidation("User-Agent", "MoonLauncher");
                                    req.Headers.TryAddWithoutValidation("Accept", "application/json");
                                    using (var resp = await Http.SendAsync(req, cts.Token).ConfigureAwait(false))
                                    {
                                        if (!resp.IsSuccessStatusCode) continue;
                                        string text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                                        var probe = ParseIndex(text);
                                        if (probe.Count == 0) continue;
                                        json = text;
                                    }
                                }
                            }
                        }
                        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                        catch (Exception) { }
                    }
                    if (json != null) break;
                }
                if (json != null) File.WriteAllText(cachePath, json, new UTF8Encoding(false));
                else if (File.Exists(cachePath)) json = File.ReadAllText(cachePath);
                else throw new InvalidOperationException("Community catalog unavailable");

                _memory = ParseIndex(json);
                return _memory;
            }
            finally { _loadGate.Release(); }
        }

        public string GetTargetDirectory(string kind)
        {
            if (string.Equals(kind, "mod", StringComparison.Ordinal)) return Path.Combine(_gameDir, "horizon-mods");
            if (string.Equals(kind, "resourcepack", StringComparison.Ordinal)) return Path.Combine(_gameDir, "resourcepacks");
            return Path.Combine(_gameDir, "shaderpacks");
        }

        public bool IsInstalled(HorizonCommunityItem item)
        {
            string path = GetTargetFilePath(item);
            if (!File.Exists(path)) return false;
            if (item.Size > 0 && new FileInfo(path).Length != item.Size) return false;
            return string.IsNullOrWhiteSpace(item.Sha256) || string.Equals(HashFile(path), item.Sha256, StringComparison.OrdinalIgnoreCase);
        }

        public string GetTargetFilePath(HorizonCommunityItem item)
        {
            string safeName = Path.GetFileName(item.FileName ?? string.Empty);
            return Path.Combine(GetTargetDirectory(item.Kind), safeName);
        }

        internal string InstallDownloadedFile(string sourceFile, HorizonCommunityItem item)
        {
            if (sourceFile == null || !File.Exists(sourceFile)) throw new FileNotFoundException("Downloaded file missing", sourceFile);
            var fi = new FileInfo(sourceFile);
            if (fi.Length <= 0 || (item.Size > 0 && fi.Length != item.Size)) throw new InvalidDataException("Downloaded file size mismatch");
            if (!string.IsNullOrWhiteSpace(item.Sha256) && !string.Equals(HashFile(sourceFile), item.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(L.Plugin.CommunityHashMismatchText);

            string targetDir = GetTargetDirectory(item.Kind);
            Directory.CreateDirectory(targetDir);
            string targetPath = GetTargetFilePath(item);
            if (string.IsNullOrEmpty(targetPath) || Path.GetFileName(targetPath) != targetPath.Substring(targetDir.Length + 1))
                throw new InvalidDataException("Unsafe file name");
            File.Copy(sourceFile, targetPath, true);

            if (string.Equals(item.Kind, "mod", StringComparison.Ordinal))
            {
                string listPath = Path.Combine(_gameDir, "horizon-mods.txt");
                var lines = new List<string>();
                if (File.Exists(listPath)) lines.AddRange(File.ReadAllLines(listPath, Encoding.UTF8).Where(l => !string.IsNullOrWhiteSpace(l)));
                string prefix = "mod." + item.Id + ":";
                lines = lines.Where(l => !l.TrimStart().StartsWith(prefix, StringComparison.Ordinal)).ToList();
                lines.Add(prefix + "true");
                File.WriteAllLines(listPath, lines, new UTF8Encoding(false));
            }
            return targetPath;
        }

        public async Task<string> DownloadAndInstallAsync(HorizonCommunityItem item, IProgress<double> progress, CancellationToken ct)
        {
            if (item == null) throw new ArgumentNullException(nameof(item));
            string targetDir = GetTargetDirectory(item.Kind);
            Directory.CreateDirectory(targetDir);
            string part = Path.Combine(_catalogDir, "dl-" + Sanitize(item.Id) + "-" + Guid.NewGuid().ToString("N") + ".part");
            var urls = new List<string> { item.DownloadUrl };
            if (item.DownloadUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) urls.Add("https://gh-proxy.com/" + item.DownloadUrl);
            try
            {
                foreach (string url in urls)
                {
                    try
                    {
                        using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                        {
                            cts.CancelAfter(TimeSpan.FromSeconds(90));
                            using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                            {
                                req.Headers.TryAddWithoutValidation("User-Agent", "MoonLauncher");
                                using (var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false))
                                {
                                    resp.EnsureSuccessStatusCode();
                                    using (Stream input = await resp.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false))
                                    using (var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
                                        await input.CopyToAsync(output, cts.Token).ConfigureAwait(false);
                                }
                            }
                            progress?.Report(90);
                            string target = InstallDownloadedFile(part, item);
                            progress?.Report(100);
                            return target;
                        }
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch (Exception) { }
                }
                throw new InvalidOperationException(L.Plugin.CommunityHashMismatchText);
            }
            finally { if (File.Exists(part)) { try { File.Delete(part); } catch (Exception) { } } }
        }

        public async Task<string> GetCachedIconPathAsync(HorizonCommunityItem item, CancellationToken ct)
        {
            if (item == null || string.IsNullOrWhiteSpace(item.IconUrl)) return null;
            string ext = Path.GetExtension(item.IconUrl.Split('?')[0]);
            if (string.IsNullOrEmpty(ext) || ext.Length > 5) ext = ".png";
            string dir = Path.Combine(_catalogDir, "icons");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, Sanitize(item.Id) + ext.ToLowerInvariant());
            if (File.Exists(path) && new FileInfo(path).Length > 32) return path;
            try
            {
                using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    cts.CancelAfter(TimeSpan.FromSeconds(15));
                    byte[] bytes = await Http.GetByteArrayAsync(item.IconUrl, cts.Token).ConfigureAwait(false);
                    if (bytes == null || bytes.Length < 32 || bytes.Length > 5 * 1024 * 1024) return null;
                    if (bytes[0] == '<' || bytes[0] == ' ' && bytes.Length > 1 && bytes[1] == '<') return null;
                    File.WriteAllBytes(path, bytes);
                    return path;
                }
            }
            catch (Exception) { return null; }
        }

        private static string Sanitize(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in s ?? "x") if (char.IsLetterOrDigit(c) || c == '-' || c == '_') sb.Append(c); else sb.Append('_');
            return sb.Length == 0 ? "x" : sb.ToString();
        }

        private static string HashFile(string path)
        {
            using (var sha = SHA256.Create())
            using (var s = File.OpenRead(path)) return BitConverter.ToString(sha.ComputeHash(s)).Replace("-", string.Empty).ToLowerInvariant();
        }

        private static string GetStr(JsonElement el, string name)
        {
            return el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        }
    }
}
