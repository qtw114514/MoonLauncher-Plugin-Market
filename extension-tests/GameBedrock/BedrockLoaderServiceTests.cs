using System;
using System.IO;
using System.Net;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using MoonLauncher.Core.Game.Bedrock;
using Xunit;

namespace MoonLauncher.Tests.Game.Bedrock
{
    public sealed class BedrockLoaderServiceTests
    {
        [Fact]
        public void ExtractSeries_ParsesFourPartAndShortVersions()
        {
            Assert.Equal("26.60", BedrockLoaderService.ExtractSeries("1.26.6005.0"));
            Assert.Equal("26.60", BedrockLoaderService.ExtractSeries("26.60"));
            Assert.Equal("26.60", BedrockLoaderService.ExtractSeries("26.60.14"));
            Assert.Equal("26.51", BedrockLoaderService.ExtractSeries("26.51"));
            Assert.Equal("", BedrockLoaderService.ExtractSeries(null));
        }

        [Fact]
        public void Marker_RoundTripsAllLoadersInUnicodeAndSpacePaths()
        {
            string root = NewTempRoot();
            try
            {
                string gameDir = Path.Combine(root, "中文 游戏目录", "pack 1");
                Directory.CreateDirectory(gameDir);
                string[][] cases =
                {
                    new[] { "vanilla", "26.60" },
                    new[] { "bloader", "0.2.80" },
                    new[] { "levilamina", "26.60.14" }
                };

                foreach (string[] pair in cases)
                {
                    BedrockLoaderService.WriteMarker(gameDir, pair[0], pair[1]);
                    string version;
                    string loader = BedrockLoaderService.ReadMarker(gameDir, out version);
                    Assert.Equal(pair[0], loader);
                    Assert.Equal(pair[1], version);
                }
            }
            finally
            {
                TryDelete(root);
            }
        }

        [Fact]
        public void ListInstalled_PrefersMarkerThenLeviDllThenBLoader()
        {
            string root = NewTempRoot();
            try
            {
                string packagesRoot = Path.Combine(root, "gdk-packages");
                string markerDir = Path.Combine(packagesRoot, "26.60.0-marker");
                string fallbackLeviDir = Path.Combine(packagesRoot, "26.60.0-levi");
                string fallbackBloaderDir = Path.Combine(packagesRoot, "26.60.0-bloader");
                foreach (string dir in new[] { markerDir, fallbackLeviDir, fallbackBloaderDir })
                {
                    Directory.CreateDirectory(dir);
                    File.WriteAllText(Path.Combine(dir, "AppxManifest.xml"), "<Package />");
                }

                BedrockLoaderService.WriteMarker(markerDir, "levilamina", "26.60.14");
                string modsDll = Path.Combine("mods", "LeviLamina", "LeviLamina.dll");
                string fallbackDll = Path.Combine(fallbackLeviDir, modsDll);
                Directory.CreateDirectory(Path.GetDirectoryName(fallbackDll));
                File.WriteAllText(fallbackDll, "stub");

                var service = new BedrockGdkInstallService(root);
                var list = service.ListInstalled();
                Assert.Equal(3, list.Count);

                BedrockGdkPackageInfo markerInfo = list.First(p => string.Equals(p.DirectoryPath, markerDir, StringComparison.OrdinalIgnoreCase));
                BedrockGdkPackageInfo leviInfo = list.First(p => string.Equals(p.DirectoryPath, fallbackLeviDir, StringComparison.OrdinalIgnoreCase));
                BedrockGdkPackageInfo bloaderInfo = list.First(p => string.Equals(p.DirectoryPath, fallbackBloaderDir, StringComparison.OrdinalIgnoreCase));
                Assert.Equal("levilamina", markerInfo.LoaderKind);
                Assert.Equal("26.60.14", markerInfo.LoaderVersion);
                Assert.Equal("levilamina", leviInfo.LoaderKind);
                Assert.Equal("bloader", bloaderInfo.LoaderKind);
            }
            finally
            {
                TryDelete(root);
            }
        }

        [Fact]
        public void ResolveLeviVersionFromReleasesJson_PicksHighestMatchingTag()
        {
            const string json = "[{\"tag_name\":\"v26.60.3\"},{\"tag_name\":\"v26.60.14\"},{\"tag_name\":\"v26.51.0\"},{\"tag_name\":\"v26.71.0-beta\"}]";
            Assert.Equal("26.60.14", BedrockLoaderService.ResolveLeviVersionFromReleasesJson(json, "26.60"));
            Assert.Equal("26.51.0", BedrockLoaderService.ResolveLeviVersionFromReleasesJson(json, "26.51"));
            Assert.Null(BedrockLoaderService.ResolveLeviVersionFromReleasesJson(json, "26.71"));
        }

        [Fact]
        public async Task ResolveLeviVersionAsync_UsesInjectedHttpClientAndCachesBySeries()
        {
            const string json = "[{\"tag_name\":\"v26.60.3\"},{\"tag_name\":\"v26.60.14\"},{\"tag_name\":\"v26.51.0\"},{\"tag_name\":\"v26.71.0-beta\"}]";
            var handler = new StubHandler(json);
            string root = NewTempRoot();
            try
            {
                using (var client = new HttpClient(handler))
                using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
                {
                    var service = new BedrockLoaderService(root, httpClient: client);
                    Assert.Equal("26.60.14", await service.ResolveLeviVersionAsync("26.60", cts.Token));
                    Assert.Equal("26.60.14", await service.ResolveLeviVersionAsync("1.26.6005.0", cts.Token));
                    Assert.Null(await service.ResolveLeviVersionAsync("26.71", cts.Token));
                    Assert.Equal(2, handler.CallCount);
                }
            }
            finally
            {
                TryDelete(root);
            }
        }

        [Fact]
        public void MapLeviZipEntry_MapsTargetsAndRejectsUnsafeOrPdbEntries()
        {
            Assert.Equal("mods/LeviLamina/LeviLamina.dll", BedrockLoaderService.MapLeviZipEntry("levilamina", "LeviLamina/LeviLamina.dll"));
            Assert.Equal("mods/LeviLamina/lang/zh_CN.json", BedrockLoaderService.MapLeviZipEntry("levilamina", "LeviLamina/lang/zh_CN.json"));
            Assert.Null(BedrockLoaderService.MapLeviZipEntry("levilamina", "LeviLamina/LeviLamina.pdb"));
            Assert.Null(BedrockLoaderService.MapLeviZipEntry("levilamina", "LeviLamina/sub/FILE.PDB"));
            Assert.Null(BedrockLoaderService.MapLeviZipEntry("levilamina", "other/LeviLamina.dll"));

            Assert.Equal("PreLoader.dll", BedrockLoaderService.MapLeviZipEntry("preloader", "bin/PreLoader.dll"));
            Assert.Null(BedrockLoaderService.MapLeviZipEntry("preloader", "bin/other.dll"));

            Assert.Equal("bedrock_runtime_data/a/b.json", BedrockLoaderService.MapLeviZipEntry("runtime-data", "bedrock_runtime_data/a/b.json"));
            Assert.Equal("bedrock_runtime_data", BedrockLoaderService.MapLeviZipEntry("runtime-data", "bedrock_runtime_data"));
            Assert.Null(BedrockLoaderService.MapLeviZipEntry("runtime-data", "symbols/a.json"));
            Assert.Null(BedrockLoaderService.MapLeviZipEntry("runtime-data", "../evil"));
            Assert.Null(BedrockLoaderService.MapLeviZipEntry("runtime-data", "bedrock_runtime_data/../../evil"));
            Assert.Null(BedrockLoaderService.MapLeviZipEntry("runtime-data", "bedrock_runtime_data/"));

            Assert.Equal("mods/LeviLamina/CrashLogger.exe", BedrockLoaderService.MapLeviZipEntry("crashlogger", "CrashLogger.exe"));
            Assert.Equal("mods/LeviLamina/CrashLogger.exe", BedrockLoaderService.MapLeviZipEntry("crashlogger", "bin/CrashLogger.exe"));
        }

        private static string NewTempRoot()
        {
            string path = Path.Combine(Path.GetTempPath(), "ml-loader-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            return path;
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (Directory.Exists(path)) Directory.Delete(path, true);
            }
            catch
            {
            }
        }

        private sealed class StubHandler : HttpMessageHandler
        {
            private readonly string _json;
            public int CallCount { get; private set; }

            public StubHandler(string json)
            {
                _json = json;
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                CallCount++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(_json, System.Text.Encoding.UTF8, "application/json")
                });
            }
        }
    }
}
