using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MoonLauncher.Core.Game.Bedrock;
using Xunit;

namespace MoonLauncher.Tests.Game.Bedrock.Gdk
{
    public sealed class BedrockUnifiedCatalogServiceTests
    {
        private const string SyntheticJson = """
        {
          "From_mcappx.com": {
            "0.13.1": {
              "Type": "Release",
              "BuildType": "UWP",
              "ID": "1.0.13.1",
              "Date": "2016-01-01",
              "Variations": [
                { "Arch": "x64", "ArchivalStatus": 0, "MetaData": ["aaaaaaaa-1111-2222-3333-444444444444"] }
              ]
            },
            "1.21.50": {
              "Type": "Release",
              "BuildType": "UWP",
              "ID": "1.21.50",
              "Date": "2024-11-01",
              "Variations": [
                { "Arch": "x86", "MetaData": ["bbbbbbbb-1111-2222-3333-444444444444"] },
                { "Arch": "x64", "MetaData": ["cccccccc-1111-2222-3333-444444444444"] }
              ]
            },
            "26.71": {
              "Type": "Release",
              "BuildType": "GDK",
              "ID": "1.26.7101",
              "Date": "2026-05-01",
              "Variations": [
                { "Arch": "x64", "MetaData": ["http://assets1.xboxlive.cn/package/26.71.msixvc"], "MD5": "0123456789abcdef0123456789abcdef" }
              ]
            },
            "26.70.22": {
              "Type": "Preview",
              "BuildType": "GDK",
              "ID": "1.26.7022",
              "Date": "2026-04-20",
              "Variations": [
                { "Arch": "arm", "MetaData": ["https://assets2.xboxlive.com/package/26.70.22-arm.msixvc"], "MD5": "" },
                { "Arch": "x64", "MetaData": ["https://assets2.xboxlive.com/package/26.70.22.msixvc"], "MD5": "fedcba9876543210fedcba9876543210" }
              ]
            }
          }
        }
        """;

        [Fact]
        public async Task FetchAsync_ParsesVariationsAndSortsByDisplayVersion()
        {
            string root = NewTempRoot();
            try
            {
                var service = new BedrockUnifiedCatalogService(root, new HttpClient(new StaticHandler(SyntheticJson)));
                IList<UnifiedBedrockCatalogItem> items = await service.FetchAsync(CancellationToken.None);

                Assert.Equal(4, items.Count);
                UnifiedBedrockCatalogItem ancient = items.Single(i => i.Version == "0.13.1");
                Assert.Equal("UWP", ancient.PackageKind);
                Assert.Equal("release", ancient.Channel);
                Assert.Equal("aaaaaaaa-1111-2222-3333-444444444444", ancient.UpdateId);
                Assert.Equal("", ancient.DownloadUrl);

                UnifiedBedrockCatalogItem modernUwp = items.Single(i => i.Version == "1.21.50");
                Assert.Equal("x64", modernUwp.Architecture);
                Assert.Equal("cccccccc-1111-2222-3333-444444444444", modernUwp.UpdateId);

                UnifiedBedrockCatalogItem gdk = items.Single(i => i.Version == "26.71");
                Assert.Equal("GDK", gdk.PackageKind);
                Assert.Equal("release", gdk.Channel);
                Assert.Equal("", gdk.UpdateId);
                Assert.Equal("http://assets1.xboxlive.cn/package/26.71.msixvc", gdk.DownloadUrl);
                Assert.Equal("0123456789abcdef0123456789abcdef", gdk.Md5);
                Assert.Equal(1, gdk.RevisionNumber);
                Assert.Equal("GDK:release:26.71:x64", gdk.UniqueKey);

                UnifiedBedrockCatalogItem preview = items.Single(i => i.Version == "26.70.22");
                Assert.Equal("preview", preview.Channel);
                Assert.Equal("GDK", preview.PackageKind);
                Assert.Equal("x64", preview.Architecture);

                Assert.Equal("26.71", items[0].Version);
                Assert.True(items.ToList().FindIndex(i => i.Version == "26.71") < items.ToList().FindIndex(i => i.Version == "26.70.22"));
                Assert.True(items.ToList().FindIndex(i => i.Version == "26.70.22") < items.ToList().FindIndex(i => i.Version == "1.21.50"));
                Assert.True(items.ToList().FindIndex(i => i.Version == "1.21.50") < items.ToList().FindIndex(i => i.Version == "0.13.1"));
            }
            finally
            {
                TryDelete(root);
            }
        }

        [Fact]
        public async Task FetchAsync_UsesCacheWhenNetworkFails()
        {
            string root = NewTempRoot();
            try
            {
                var online = new BedrockUnifiedCatalogService(root, new HttpClient(new StaticHandler(SyntheticJson)));
                IList<UnifiedBedrockCatalogItem> first = await online.FetchAsync(CancellationToken.None);
                Assert.Equal(4, first.Count);
                Assert.True(File.Exists(Path.Combine(root, "catalog", "unified-bedrock.json")));

                var offline = new BedrockUnifiedCatalogService(root, new HttpClient(new ThrowingHandler()));
                IList<UnifiedBedrockCatalogItem> cached = await offline.FetchAsync(CancellationToken.None);
                Assert.Equal(4, cached.Count);
                Assert.Contains(cached, i => i.Version == "26.71" && i.PackageKind == "GDK");
            }
            finally
            {
                TryDelete(root);
            }
        }

        private static string NewTempRoot()
        {
            return Path.Combine(Path.GetTempPath(), "ml-unified-bedrock-" + Guid.NewGuid().ToString("N"));
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, true);
                }
            }
            catch
            {
            }
        }

        private sealed class StaticHandler : HttpMessageHandler
        {
            private readonly string _json;

            public StaticHandler(string json)
            {
                _json = json;
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(_json, Encoding.UTF8, "application/json")
                });
            }
        }

        private sealed class ThrowingHandler : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                throw new HttpRequestException("Simulated offline");
            }
        }
    }
}
