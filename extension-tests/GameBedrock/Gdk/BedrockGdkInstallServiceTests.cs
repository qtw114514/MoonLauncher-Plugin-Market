using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MoonLauncher.Core.Game.Bedrock;
using Xunit;

namespace MoonLauncher.Tests.Game.Bedrock.Gdk
{
    public sealed class BedrockGdkInstallServiceTests
    {
        [Fact]
        public async Task EnsureBLoaderAsync_RejectsInvalidDllAndDoesNotWriteTarget()
        {
            string root = NewTempRoot();
            try
            {
                byte[] zip = CreateZipWithFakeBLoader(Encoding.UTF8.GetBytes("fake dll content"));
                var githubHandler = new ZipHandler(zip);
                var service = new BedrockGdkInstallService(root, new CountingHandler(), githubHandler);

                await Assert.ThrowsAsync<InvalidDataException>(() =>
                    service.EnsureBLoaderAsync(null, CancellationToken.None));

                string target = Path.Combine(root, "loaders", "BLoader", "0.2.80", "BLoader.dll");
                Assert.False(File.Exists(target));
                Assert.Equal(1, githubHandler.Calls);
            }
            finally
            {
                TryDelete(root);
            }
        }

        [Fact]
        public async Task DownloadAndExtractAsync_RejectsNonWhitelistedHostWithoutRequest()
        {
            string root = NewTempRoot();
            try
            {
                var packageHandler = new CountingHandler();
                var service = new BedrockGdkInstallService(root, packageHandler, new CountingHandler());
                var item = new UnifiedBedrockCatalogItem
                {
                    Version = "26.71",
                    Channel = "release",
                    PackageKind = "GDK",
                    DownloadUrl = "http://evil.example/a.msixvc"
                };

                await Assert.ThrowsAnyAsync<Exception>(() =>
                    service.DownloadAndExtractAsync(item, null, CancellationToken.None));
                Assert.Equal(0, packageHandler.Calls);
            }
            finally
            {
                TryDelete(root);
            }
        }

        [Fact]
        public void CdnWhitelistAndXvcMagicBehaveAsExpected()
        {
            string root = NewTempRoot();
            try
            {
                Directory.CreateDirectory(root);
                var service = new BedrockGdkInstallService(root, new CountingHandler(), new CountingHandler());
                Assert.True(service.IsWhitelistedCdnUrl("http://assets1.xboxlive.cn/a.msixvc"));
                Assert.True(service.IsWhitelistedCdnUrl("https://assets2.xboxlive.com/b.msixvc"));
                Assert.False(service.IsWhitelistedCdnUrl("http://evil.xboxlive.cn.evil.com/a.msixvc"));
                Assert.False(service.IsWhitelistedCdnUrl("http://evil.example/a.msixvc"));

                string goodFile = Path.Combine(root, "good.msixvc");
                WriteFileAt512(goodFile, Encoding.ASCII.GetBytes("msft-xvd"));
                Assert.True(service.ValidateXvcMagic(goodFile));

                string badFile = Path.Combine(root, "bad.msixvc");
                WriteFileAt512(badFile, Encoding.ASCII.GetBytes("<html>er"));
                Assert.False(service.ValidateXvcMagic(badFile));
            }
            finally
            {
                TryDelete(root);
            }
        }

        private static byte[] CreateZipWithFakeBLoader(byte[] content)
        {
            using (var memory = new MemoryStream())
            {
                using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, true))
                {
                    ZipArchiveEntry entry = archive.CreateEntry("payload/BLoader.dll");
                    using (Stream stream = entry.Open())
                    {
                        stream.Write(content, 0, content.Length);
                    }
                }

                return memory.ToArray();
            }
        }

        private static void WriteFileAt512(string path, byte[] payload)
        {
            using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write))
            {
                stream.SetLength(1024);
                stream.Seek(512, SeekOrigin.Begin);
                stream.Write(payload, 0, payload.Length);
            }
        }

        private static string NewTempRoot()
        {
            return Path.Combine(Path.GetTempPath(), "ml-gdk-install-" + Guid.NewGuid().ToString("N"));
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

        private sealed class CountingHandler : HttpMessageHandler
        {
            public int Calls { get; private set; }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Calls++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(new byte[1024])
                });
            }
        }

        private sealed class ZipHandler : HttpMessageHandler
        {
            private readonly byte[] _zip;

            public int Calls { get; private set; }

            public ZipHandler(byte[] zip)
            {
                _zip = zip;
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Calls++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(_zip)
                });
            }
        }
    }
}
