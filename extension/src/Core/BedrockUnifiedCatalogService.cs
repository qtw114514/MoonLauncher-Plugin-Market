using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using MoonLauncher.Core.Json;

namespace MoonLauncher.Core.Game.Bedrock
{
    public sealed class BedrockUnifiedCatalogService
    {
        private const string CatalogUrl = "https://data.mcappx.com/v2/bedrock.json";
        private const string BrowserUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64)";
        private readonly string _cachePath;
        private readonly HttpClient _catalogHttpClient;

        public BedrockUnifiedCatalogService(string storageRoot, HttpClient catalogHttpClient = null)
        {
            if (string.IsNullOrWhiteSpace(storageRoot))
            {
                throw new ArgumentException("Storage root is required", nameof(storageRoot));
            }

            _cachePath = Path.Combine(storageRoot, "catalog", "unified-bedrock.json");
            _catalogHttpClient = catalogHttpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        }

        public IList<UnifiedBedrockCatalogItem> LoadCachedOnly()
        {
            try
            {
                if (File.Exists(_cachePath)) return SortForDisplay(ParseCatalog(File.ReadAllText(_cachePath)));
            }
            catch (Exception) { }

            return SortForDisplay(LoadBuiltInFallback());
        }

        public async Task<IList<UnifiedBedrockCatalogItem>> FetchAsync(CancellationToken cancellationToken)
        {
            try
            {
                HttpClient client = _catalogHttpClient;
                using (var request = new HttpRequestMessage(HttpMethod.Get, CatalogUrl))
                {
                    request.Headers.TryAddWithoutValidation("User-Agent", BrowserUserAgent);
                    using (HttpResponseMessage response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false))
                    {
                        response.EnsureSuccessStatusCode();
                        string json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        if (!string.IsNullOrWhiteSpace(json))
                        {
                            IList<UnifiedBedrockCatalogItem> parsed = ParseCatalog(json);
                            SaveCache(json);
                            return parsed;
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
            }

            try
            {
                if (File.Exists(_cachePath))
                {
                    return ParseCatalog(File.ReadAllText(_cachePath));
                }
            }
            catch
            {
            }

            return SortForDisplay(LoadBuiltInFallback());
        }

        public IList<UnifiedBedrockCatalogItem> SortForDisplay(IEnumerable<UnifiedBedrockCatalogItem> items)
        {
            return items.OrderBy(item => item, Comparer<UnifiedBedrockCatalogItem>.Create(CompareItems)).ToList();
        }

        private static int CompareItems(UnifiedBedrockCatalogItem a, UnifiedBedrockCatalogItem b)
        {
            int versionCompare = CompareVersionStrings(b.Version, a.Version);
            if (versionCompare != 0)
            {
                return versionCompare;
            }

            int dateCompare = string.CompareOrdinal(b.Date ?? "", a.Date ?? "");
            if (dateCompare != 0)
            {
                return dateCompare;
            }

            return string.CompareOrdinal(b.PackageVersion ?? "", a.PackageVersion ?? "");
        }

        private static int CompareVersionStrings(string a, string b)
        {
            long[] pa = ParseVersionParts(a);
            long[] pb = ParseVersionParts(b);
            bool anyNumber = pa.Any(v => v > 0) || pb.Any(v => v > 0);
            if (anyNumber)
            {
                for (int i = 0; i < 4; i++)
                {
                    int cmp = pa[i].CompareTo(pb[i]);
                    if (cmp != 0)
                    {
                        return cmp;
                    }
                }
            }

            return string.CompareOrdinal(a ?? "", b ?? "");
        }

        private static long[] ParseVersionParts(string version)
        {
            long[] parts = new long[4];
            if (string.IsNullOrEmpty(version))
            {
                return parts;
            }

            string[] segments = version.Split('.');
            for (int i = 0; i < 4 && i < segments.Length; i++)
            {
                string segment = segments[i];
                int digits = 0;
                while (digits < segment.Length && char.IsDigit(segment[digits]))
                {
                    digits++;
                }

                long value;
                if (digits > 0 && long.TryParse(segment.Substring(0, digits), NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                {
                    parts[i] = value;
                }
            }

            return parts;
        }

        private void SaveCache(string json)
        {
            string directory = Path.GetDirectoryName(_cachePath);
            Directory.CreateDirectory(directory);
            string tempPath = _cachePath + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(tempPath, json);
                File.Copy(tempPath, _cachePath, true);
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
        }

        private static IList<UnifiedBedrockCatalogItem> ParseCatalog(string json)
        {
            JNode root = JNode.Parse(json);
            JNode dictionary = root == null ? null : root["From_mcappx.com"];
            var result = new List<UnifiedBedrockCatalogItem>();
            if (dictionary == null || dictionary.Type != JNodeType.Object)
            {
                return result;
            }

            foreach (KeyValuePair<string, JNode> pair in dictionary.Properties())
            {
                JNode entry = pair.Value;
                if (entry == null || entry.Type != JNodeType.Object)
                {
                    continue;
                }

                string version = FirstNonEmpty(GetString(entry, "Version"), pair.Key);
                string type = (GetString(entry, "Type") ?? "release").ToLowerInvariant();
                string channel = type == "preview" || type == "beta" ? type : "release";
                string buildType = string.Equals(GetString(entry, "BuildType"), "GDK", StringComparison.OrdinalIgnoreCase)
                    ? "GDK"
                    : "UWP";

                JNode selectedVariation = SelectVariation(entry["Variations"], buildType);
                string architecture = selectedVariation == null ? "" : (GetString(selectedVariation, "Arch") ?? "");
                string metadataFirst = FirstNonEmptyStringFromMeta(selectedVariation == null ? null : selectedVariation["MetaData"], buildType == "GDK");
                string updateId = buildType == "UWP" ? (metadataFirst ?? "") : "";
                string downloadUrl = buildType == "GDK" ? (metadataFirst ?? "") : "";
                string md5 = selectedVariation == null ? "" : (GetString(selectedVariation, "MD5") ?? "");

                result.Add(new UnifiedBedrockCatalogItem
                {
                    Version = version,
                    Channel = channel,
                    PackageKind = buildType,
                    PackageVersion = GetString(entry, "ID") ?? "",
                    Date = GetString(entry, "Date") ?? "",
                    Architecture = architecture,
                    UpdateId = updateId,
                    DownloadUrl = downloadUrl,
                    Md5 = md5,
                    RevisionNumber = 1
                });
            }

            result.Sort(Comparer<UnifiedBedrockCatalogItem>.Create(CompareItems));
            return result;
        }

        private static JNode SelectVariation(JNode variations, string buildType)
        {
            if (variations == null || variations.Type != JNodeType.Array)
            {
                return null;
            }

            JNode x64Typed = null;
            var nonEmptyByRank = new List<KeyValuePair<int, JNode>>();
            for (int i = 0; i < variations.Count; i++)
            {
                JNode variation = variations.Get(i);
                if (variation == null || variation.Type != JNodeType.Object)
                {
                    continue;
                }

                JNode meta = variation["MetaData"];
                if (meta == null || meta.Type != JNodeType.Array || meta.Count == 0)
                {
                    continue;
                }

                string arch = GetString(variation, "Arch") ?? "";
                bool isX64 = string.Equals(arch, "x64", StringComparison.OrdinalIgnoreCase);
                string firstMeta = FirstNonEmptyStringFromMeta(meta, false);
                bool typeMatches = buildType == "GDK"
                    ? firstMeta != null && firstMeta.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                    : IsGuidString(firstMeta);

                if (isX64 && typeMatches && x64Typed == null)
                {
                    x64Typed = variation;
                }

                int rank = isX64 ? 0 : (string.Equals(arch, "x86", StringComparison.OrdinalIgnoreCase) ? 1
                    : (arch.StartsWith("arm", StringComparison.OrdinalIgnoreCase) ? 2 : 3));
                nonEmptyByRank.Add(new KeyValuePair<int, JNode>(rank, variation));
            }

            if (x64Typed != null)
            {
                return x64Typed;
            }

            KeyValuePair<int, JNode> best = default(KeyValuePair<int, JNode>);
            bool found = false;
            foreach (KeyValuePair<int, JNode> candidate in nonEmptyByRank)
            {
                if (!found || candidate.Key < best.Key)
                {
                    best = candidate;
                    found = true;
                }
            }

            return found ? best.Value : null;
        }

        private static string FirstNonEmptyStringFromMeta(JNode meta, bool requireHttp)
        {
            if (meta == null || meta.Type != JNodeType.Array)
            {
                return null;
            }

            for (int i = 0; i < meta.Count; i++)
            {
                JNode item = meta.Get(i);
                string value = item != null && item.Type == JNodeType.String ? item.AsString() : null;
                if (!string.IsNullOrWhiteSpace(value) && (!requireHttp || value.StartsWith("http", StringComparison.OrdinalIgnoreCase)))
                {
                    return value;
                }
            }

            return null;
        }

        private static bool IsGuidString(string value)
        {
            Guid parsed;
            return value != null && Guid.TryParse(value, out parsed);
        }

        private static string GetString(JNode node, string key)
        {
            JNode value = node == null ? null : node[key];
            return value != null && value.Type == JNodeType.String ? value.AsString() : null;
        }

        private static string FirstNonEmpty(string a, string b)
        {
            return !string.IsNullOrEmpty(a) ? a : b;
        }

        private static IEnumerable<UnifiedBedrockCatalogItem> LoadBuiltInFallback()
        {
            var list = new List<UnifiedBedrockCatalogItem>();
            foreach (BedrockCatalogEntry entry in BedrockCatalog.Load())
            {
                list.Add(new UnifiedBedrockCatalogItem
                {
                    Version = entry.Version,
                    Channel = string.IsNullOrEmpty(entry.Channel) ? "release" : entry.Channel,
                    PackageKind = "UWP",
                    PackageVersion = entry.Version,
                    Date = "",
                    Architecture = "x64",
                    UpdateId = entry.UpdateId,
                    DownloadUrl = "",
                    Md5 = "",
                    RevisionNumber = entry.RevisionNumber
                });
            }

            return list;
        }
    }
}
