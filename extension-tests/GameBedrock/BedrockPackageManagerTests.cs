using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MoonLauncher.Core.Game.Bedrock;
using Xunit;

namespace MoonLauncher.Tests.Game.Bedrock
{
    public class BedrockPackageManagerTests
    {
        private const string UpdateId = "3738c248-0603-4560-abf4-fdd66e7cd852";
        private const string DownloadUrl = "https://tlu.dl.delivery.mp.microsoft.com/main?P1=test";

        [Fact]
        public async Task DownloadVerifiesHashExtractsWithoutSignatureAndListsPackages()
        {
            string root = CreateTempRoot();
            try
            {
                byte[] appx = BuildAppx("Microsoft.MinecraftUWP");
                Fe3StubHandler fe3Handler = new Fe3StubHandler(Sha256Base64(appx));
                ByteArrayHandler downloadHandler = new ByteArrayHandler(appx);
                using (HttpClient httpClient = new HttpClient(downloadHandler))
                {
                    BedrockPackageManager manager = new BedrockPackageManager(root, httpClient, new BedrockFe3Client(fe3Handler));
                    List<double> progressValues = new List<double>();
                    Progress<double> progress = new Progress<double>(p => progressValues.Add(p));

                    BedrockPackageInfo installed = await manager.DownloadPackageAsync(
                        new BedrockCatalogEntry("1.21.114.1", "release", UpdateId, 1), progress, CancellationToken.None);

                    Assert.Equal("1.21.114.1", installed.Version);
                    Assert.Equal("release", installed.Channel);
                    Assert.False(installed.IsLocalImport);
                    Assert.True(File.Exists(installed.ManifestPath));
                    Assert.False(File.Exists(Path.Combine(installed.DirectoryPath, "AppxSignature.p7x")));
                    Assert.True(File.Exists(Path.Combine(installed.DirectoryPath, "data.bin")));
                    Assert.Equal("Microsoft.MinecraftUWP_8wekyb3d8bbwe", installed.PackageFamilyName);

                    BedrockManifestInfo manifest = BedrockPackageManager.ReadManifestInfo(installed.ManifestPath);
                    Assert.Equal("x64", manifest.Architecture);
                    Assert.Equal("Minecraft.Windows.exe", manifest.Executable);
                    Assert.Equal("App", manifest.ApplicationId);
                    Assert.Single(manifest.Dependencies);
                    Assert.Equal("Microsoft.VCLibs.140.00", manifest.Dependencies[0].Name);
                    Assert.Equal("14.0.0.0", manifest.Dependencies[0].MinVersion);

                    IList<BedrockPackageInfo> listed = manager.ListInstalledPackages();
                    Assert.Single(listed);
                    Assert.Equal("1.21.114.1", listed[0].Version);
                    Assert.Empty(Directory.GetFiles(Path.Combine(root, "downloads"), "*.part"));
                    Assert.True(fe3Handler.CallCount >= 1);
                }
            }
            finally
            {
                DeleteDirectorySafe(root);
            }
        }

        [Fact]
        public async Task DownloadHashMismatchRetriesThreeTimesThenThrows()
        {
            string root = CreateTempRoot();
            try
            {
                byte[] appx = BuildAppx("Microsoft.MinecraftUWP");
                byte[] wrongContent = Encoding.UTF8.GetBytes("corrupted-package-bytes");
                Fe3StubHandler fe3Handler = new Fe3StubHandler(Sha256Base64(appx));
                ByteArrayHandler downloadHandler = new ByteArrayHandler(wrongContent);
                using (HttpClient httpClient = new HttpClient(downloadHandler))
                {
                    BedrockPackageManager manager = new BedrockPackageManager(root, httpClient, new BedrockFe3Client(fe3Handler));
                    BedrockException error = await Assert.ThrowsAsync<BedrockException>(
                        () => manager.DownloadPackageAsync(new BedrockCatalogEntry("1.21.114.1", "release", UpdateId, 1), null, CancellationToken.None));

                    Assert.Equal(BedrockErrorCode.HashMismatch, error.Code);
                    Assert.Equal(3, fe3Handler.CallCount);
                    Assert.Equal(3, downloadHandler.CallCount);
                    Assert.Empty(manager.ListInstalledPackages());
                    Assert.Empty(Directory.GetFiles(Path.Combine(root, "downloads"), "*.part"));
                }
            }
            finally
            {
                DeleteDirectorySafe(root);
            }
        }

        [Fact]
        public async Task ImportAppxBundleSelectsMainPackageAndRejectsBadIdentity()
        {
            string root = CreateTempRoot();
            try
            {
                byte[] mainAppx = BuildAppx("Microsoft.MinecraftUWP");
                byte[] resourceAppx = BuildAppx("Microsoft.MinecraftUWP");
                string bundlePath = Path.Combine(root, "test.appxbundle");
                using (FileStream fs = File.Create(bundlePath))
                using (ZipArchive zip = new ZipArchive(fs, ZipArchiveMode.Create))
                {
                    WriteZipBytes(zip, "Microsoft.MinecraftUWP.Resources_1.21.114.1.appx", resourceAppx);
                    WriteZipBytes(zip, "Microsoft.MinecraftUWP_1.21.114.1_x64.appx", mainAppx);
                }

                BedrockPackageManager manager = new BedrockPackageManager(root);
                BedrockPackageInfo imported = await manager.ImportPackageAsync(bundlePath, null, CancellationToken.None);
                Assert.True(imported.IsLocalImport);
                Assert.Equal("1.21.114.1", imported.Version);
                Assert.True(File.Exists(imported.ManifestPath));

                string badPath = Path.Combine(root, "bad.appx");
                File.WriteAllBytes(badPath, BuildAppx("Contoso.OtherApp"));
                BedrockException error = await Assert.ThrowsAsync<BedrockException>(
                    () => manager.ImportPackageAsync(badPath, null, CancellationToken.None));
                Assert.Equal(BedrockErrorCode.UnsupportedIdentity, error.Code);
            }
            finally
            {
                DeleteDirectorySafe(root);
            }
        }

        [Fact]
        public async Task ImportRejectsPathTraversalEntries()
        {
            string root = CreateTempRoot();
            try
            {
                string evilAppx = Path.Combine(root, "evil.appx");
                using (FileStream fs = File.Create(evilAppx))
                using (ZipArchive zip = new ZipArchive(fs, ZipArchiveMode.Create))
                {
                    using (StreamWriter writer = new StreamWriter(zip.CreateEntry("AppxManifest.xml").Open()))
                    {
                        writer.Write(ManifestXml("Microsoft.MinecraftUWP"));
                    }

                    using (StreamWriter writer = new StreamWriter(zip.CreateEntry("../evil.txt").Open()))
                    {
                        writer.Write("escape");
                    }
                }

                BedrockPackageManager manager = new BedrockPackageManager(root);
                BedrockException error = await Assert.ThrowsAsync<BedrockException>(
                    () => manager.ImportPackageAsync(evilAppx, null, CancellationToken.None));

                Assert.Equal(BedrockErrorCode.InvalidPackage, error.Code);
                Assert.False(File.Exists(Path.Combine(root, "packages", "evil.txt")));
                Assert.False(File.Exists(Path.Combine(root, "evil.txt")));
                Assert.Empty(manager.ListInstalledPackages());
            }
            finally
            {
                DeleteDirectorySafe(root);
            }
        }

        [Fact]
        public void CatalogLoadsEmbeddedEntriesWithExpectedChannels()
        {
            string root = CreateTempRoot();
            try
            {
                BedrockPackageManager manager = new BedrockPackageManager(root);
                IList<BedrockCatalogEntry> catalog = manager.GetCatalog();
                Assert.True(catalog.Count >= 48);
                Assert.True(catalog.Count(e => e.Channel == "release") >= 32);
                Assert.Equal(8, catalog.Count(e => e.Channel == "preview"));
                Assert.Equal(8, catalog.Count(e => e.Channel == "beta"));
                Assert.All(catalog, e => Assert.True(Guid.TryParse(e.UpdateId, out _)));
            }
            finally
            {
                DeleteDirectorySafe(root);
            }
        }

        private static byte[] BuildAppx(string identityName)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                using (ZipArchive zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
                {
                    using (StreamWriter writer = new StreamWriter(zip.CreateEntry("AppxManifest.xml").Open()))
                    {
                        writer.Write(ManifestXml(identityName));
                    }

                    using (StreamWriter writer = new StreamWriter(zip.CreateEntry("data.bin").Open()))
                    {
                        writer.Write("payload");
                    }

                    using (StreamWriter writer = new StreamWriter(zip.CreateEntry("AppxSignature.p7x").Open()))
                    {
                        writer.Write("signature");
                    }
                }

                return ms.ToArray();
            }
        }

        private static string ManifestXml(string identityName)
        {
            return "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
                "<Package xmlns=\"http://schemas.microsoft.com/appx/manifest/foundation/windows10\">" +
                "<Identity Name=\"" + identityName + "\" Publisher=\"CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US\" Version=\"1.21.114.1\" ProcessorArchitecture=\"x64\" />" +
                "<Applications><Application Id=\"App\" Executable=\"Minecraft.Windows.exe\" /></Applications>" +
                "<Dependencies><PackageDependency Name=\"Microsoft.VCLibs.140.00\" Publisher=\"CN=Microsoft Corporation\" MinVersion=\"14.0.0.0\" ProcessorArchitecture=\"x64\" /></Dependencies>" +
                "</Package>";
        }

        private static void WriteZipBytes(ZipArchive zip, string name, byte[] content)
        {
            ZipArchiveEntry entry = zip.CreateEntry(name);
            using (Stream stream = entry.Open())
            {
                stream.Write(content, 0, content.Length);
            }
        }

        private static string Sha256Base64(byte[] bytes)
        {
            using (SHA256 sha = SHA256.Create())
            {
                return Convert.ToBase64String(sha.ComputeHash(bytes));
            }
        }

        private static string CreateTempRoot()
        {
            string path = Path.Combine(Path.GetTempPath(), "ml-bedrock-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            return path;
        }

        private static void DeleteDirectorySafe(string path)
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

        private sealed class Fe3StubHandler : HttpMessageHandler
        {
            private readonly string _digest;

            public Fe3StubHandler(string digest)
            {
                _digest = digest;
            }

            public int CallCount { get; private set; }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                CallCount++;
                string xml = "<Envelope><Body><FileLocation><Url>" + DownloadUrl + "</Url><FileDigest>" + _digest + "</FileDigest></FileLocation></Body></Envelope>";
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(xml, Encoding.UTF8, "application/soap+xml"),
                });
            }
        }

        private sealed class ByteArrayHandler : HttpMessageHandler
        {
            private readonly byte[] _payload;

            public ByteArrayHandler(byte[] payload)
            {
                _payload = payload;
            }

            public int CallCount { get; private set; }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                CallCount++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(_payload),
                });
            }
        }
    }
}
