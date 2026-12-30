using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MoonLauncher.RustMcExtension.Core;
using Xunit;

namespace MoonLauncher.RustMcExtension.Tests
{
    public class CoreRuntimeTests
    {
        private const string Sha = "b485bfb5b8cc60ed08fb0fea25b73107ba441b1c8bd22e7240d26ca2b8a713ea";

        private static string BuildDistPayloadJson()
        {
            var payload = new
            {
                bases = new[] { "https://dl.playhorizon.dev/r2/{tag}/{file}", "https://dl.playhorizon.dev/{tag}/{file}" },
                tags = new object[]
                {
                    new { tag = "launcher@0.2.165", title = "Launcher 0.2.165", minecraft = "26.4.1", sums = "", files = new[] { new { name = "horizon-windows-x64.zip", sha256 = Sha, size = 31373476L } } },
                    new { tag = "sdk-0.5.0", title = "SDK", minecraft = "26.4.1", sums = "", files = new[] { new { name = "horizon-windows-x64.zip", sha256 = Sha, size = 100L } } },
                    new { tag = "nightly-2026-12-20-c666da0", title = "Nightly 2026-12-20 · c666da0", minecraft = "26.3", sums = "", files = new[] { new { name = "horizon-windows-x64.zip", sha256 = Sha, size = 110000000L } } },
                    new { tag = "nightly-2026-12-29-fbf1ec3", title = "Nightly 2026-12-29 · fbf1ec3", minecraft = "26.4.1", sums = "abcd", files = new[] { new { name = "horizon-windows-x64.zip", sha256 = Sha, size = 110956030L } } }
                }
            };
            string inner = JsonSerializer.Serialize(payload);
            return JsonSerializer.Serialize(new { payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(inner)), signatures = Array.Empty<string>() });
        }

        [Fact]
        public void ParseDist_EnvelopeBase64_OnlyGameBuildsSortedWithMcAndUrls()
        {
            List<RustMcReleaseItem> items = RustMcRuntimeService.ParseReleasesJson(BuildDistPayloadJson());
            Assert.Equal(2, items.Count);
            Assert.Equal("nightly-2026-12-29-fbf1ec3", items[0].Tag);
            Assert.Equal("nightly-2026-12-20-c666da0", items[1].Tag);
            Assert.Equal("26.4.1", items[0].McVersion);
            Assert.Equal("26.3", items[1].McVersion);
            Assert.Equal("preview", items[0].Channel);
            Assert.Equal("https://dl.playhorizon.dev/r2/nightly-2026-12-29-fbf1ec3/horizon-windows-x64.zip", items[0].DownloadUrl);
            Assert.Equal("https://dl.playhorizon.dev/nightly-2026-12-29-fbf1ec3/horizon-windows-x64.zip", items[0].BrowserUrl);
            Assert.Equal(2, items[0].DownloadUrls.Count);
        }

        [Fact]
        public void ParseDist_VTagIsReleaseAndLegacyMinecraftKeySupported()
        {
            string payload = "{\"bases\":[\"https://dl.playhorizon.dev/r2/{tag}/{file}\"],\"tags\":[{\"tag\":\"v2026.10.13\",\"title\":\"Release\",\"minecraft_version\":\"26.0\",\"files\":[{\"name\":\"horizon-windows-x64.zip\",\"sha256\":\"" + Sha + "\",\"size\":100}]}]}";
            string envelope = "{\"payload\":\"" + Convert.ToBase64String(Encoding.UTF8.GetBytes(payload)) + "\"}";
            List<RustMcReleaseItem> items = RustMcRuntimeService.ParseReleasesJson(envelope);
            Assert.Single(items);
            Assert.Equal("release", items[0].Channel);
            Assert.Equal("26.0", items[0].McVersion);
        }

        [Fact]
        public void ParseDist_BadRootThrowsJsonException()
        {
            Assert.Throws<JsonException>(() => RustMcRuntimeService.ParseReleasesJson("[1,2]"));
            Assert.Throws<JsonException>(() => RustMcRuntimeService.ParseReleasesJson("{\"hello\":1}"));
        }

        [Fact]
        public void ExtractClientZip_StripsPrefixSkipsSourceFoldersAndTraversal()
        {
            string root = TempRoot();
            string dest = Path.Combine(root, "out");
            try
            {
                using var ms = new MemoryStream();
                using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
                {
                    string[] names = { "horizon-windows-x64/crates/lib.rs", "horizon-windows-x64/tools/t.py", "horizon-windows-x64/horizon-client.exe", "horizon-windows-x64/dxcompiler.dll", "horizon-windows-x64/research-lock.json", "horizon-windows-x64/exporters/a.json", "../evil.txt" };
                    foreach (string n in names) { var e = zip.CreateEntry(n); using var s = e.Open(); s.WriteByte(65); }
                }
                ms.Position = 0;
                RustMcRuntimeService.ExtractClientZip(ms, dest);
                Assert.True(File.Exists(Path.Combine(dest, "horizon-client.exe")));
                Assert.True(File.Exists(Path.Combine(dest, "dxcompiler.dll")));
                Assert.True(File.Exists(Path.Combine(dest, "research-lock.json")));
                Assert.True(File.Exists(Path.Combine(dest, "exporters", "a.json")));
                Assert.False(Directory.Exists(Path.Combine(dest, "crates")));
                Assert.False(Directory.Exists(Path.Combine(dest, "tools")));
                Assert.False(File.Exists(Path.Combine(root, "evil.txt")));
            }
            finally { Directory.Delete(root, true); }
        }

        [Fact]
        public void ListInstalled_ScanOfficialVersionsOnlyDirectClientExe()
        {
            string root = TempRoot();
            try
            {
                var service = new RustMcRuntimeService(root);
                string clientDir = Path.Combine(service.VersionsDirectory, "nightly-2026-12-29-fbf1ec3");
                string launcherDir = Path.Combine(service.VersionsDirectory, "launcher@0.2.163-abc");
                Directory.CreateDirectory(clientDir);
                Directory.CreateDirectory(launcherDir);
                File.WriteAllText(Path.Combine(clientDir, "horizon-client.exe"), "x");
                File.WriteAllText(Path.Combine(clientDir, "research-lock.json"), "{\"minecraft\":{\"version\":\"26.4.1\"}}");
                File.WriteAllText(Path.Combine(launcherDir, "horizon-launcher.exe"), "x");
                List<RustMcLocalPackage> list = service.ListInstalled();
                Assert.Single(list);
                Assert.Equal("nightly-2026-12-29-fbf1ec3", list[0].Tag);
                Assert.Equal("26.4.1", list[0].McVersion);
            }
            finally { Directory.Delete(root, true); }
        }

        [Fact]
        public async Task DownloadAndInstall_CacheHitExtractsClientZip()
        {
            string root = TempRoot();
            try
            {
                var service = new RustMcRuntimeService(root, new HttpClient(new AlwaysNotFoundHandler()));
                byte[] zipBytes;
                using (var ms = new MemoryStream())
                {
                    using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
                    {
                        zip.CreateEntry("horizon-windows-x64/crates/ignore.rs");
                        var e = zip.CreateEntry("horizon-windows-x64/horizon-client.exe");
                        using (var s = e.Open()) { s.Write(new byte[2048], 0, 2048); }
                        var r = zip.CreateEntry("horizon-windows-x64/research-lock.json");
                        using (var w = new StreamWriter(r.Open())) { w.Write("{\"minecraft\":{\"version\":\"26.4.1\"}}"); }
                    }
                    zipBytes = ms.ToArray();
                }
                string tag = "nightly-test-cache";
                File.WriteAllBytes(service.GetArchivePathForTag(tag), zipBytes);
                string sha;
                using (var h = SHA256.Create()) sha = BitConverter.ToString(h.ComputeHash(zipBytes)).Replace("-", "").ToLowerInvariant();
                var item = new RustMcReleaseItem { Tag = tag, McVersion = "26.4.1", Sha256 = sha, Size = zipBytes.Length, DownloadUrls = new List<string>() };
                RustMcLocalPackage pkg = await service.DownloadAndInstallAsync(item, null, CancellationToken.None);
                Assert.True(File.Exists(pkg.ExecutablePath));
                Assert.False(Directory.Exists(Path.Combine(pkg.DirectoryPath, "crates")));
                Assert.Contains(service.ListInstalled(), p => p.Tag == tag && p.McVersion == "26.4.1");
            }
            finally { Directory.Delete(root, true); }
        }

        [Fact]
        public void SanitizeDirectoryName_StripsIllegalCharactersAndLimitsLength()
        {
            string clean = RustMcRuntimeService.SanitizeDirectoryName("nightly/a\\b:c*d?" + new string('x', 120) + ".");
            Assert.True(clean.Length <= 80);
            Assert.DoesNotContain(clean, c => new[] { '<', '>', ':', '"', '/', '\\', '|', '?', '*' }.Contains(c));
        }

        internal static string TempRoot()
        {
            string root = Path.Combine(Path.GetTempPath(), "rustmc-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            return root;
        }

        private sealed class AlwaysNotFoundHandler : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
