using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using MoonLauncher.BedrockExtension.Platform;
using PlatformInfo = MoonLauncher.Core.Platform.PlatformInfo;

namespace MoonLauncher.Core.Game.Bedrock
{
    public class BedrockPackageManager
    {
        private const string UwpIdentity = "Microsoft.MinecraftUWP";
        private const string BetaIdentity = "Microsoft.MinecraftWindowsBeta";
        private const string PublisherPrefix = "CN=Microsoft Corporation";
        private const long MaxExtractedBytes = 6L * 1024L * 1024L * 1024L;
        private const int CopyBufferSize = 65536;

        private readonly string _storageRoot;
        private readonly string _packagesDir;
        private readonly string _downloadsDir;
        private readonly HttpClient _httpClient;
        private readonly BedrockFe3Client _fe3Client;

        public BedrockPackageManager(string storageRoot, HttpClient httpClient = null, BedrockFe3Client fe3Client = null)
        {
            if (string.IsNullOrWhiteSpace(storageRoot))
            {
                throw new ArgumentException("Storage root is required.", nameof(storageRoot));
            }

            _storageRoot = Path.GetFullPath(storageRoot);
            _packagesDir = Path.Combine(_storageRoot, "packages");
            _downloadsDir = Path.Combine(_storageRoot, "downloads");
            Directory.CreateDirectory(_storageRoot);
            Directory.CreateDirectory(_packagesDir);
            Directory.CreateDirectory(_downloadsDir);
            _httpClient = httpClient ?? new HttpClient();
            _fe3Client = fe3Client ?? new BedrockFe3Client();
        }

        public IList<BedrockCatalogEntry> GetCatalog()
        {
            return BedrockCatalog.Load();
        }

        public IList<BedrockPackageInfo> ListInstalledPackages()
        {
            List<BedrockPackageInfo> result = new List<BedrockPackageInfo>();
            if (!Directory.Exists(_packagesDir))
            {
                return result;
            }

            foreach (string dir in Directory.GetDirectories(_packagesDir))
            {
                string dirName = Path.GetFileName(dir);
                if (dirName.StartsWith(".", StringComparison.Ordinal) || dirName.IndexOf(".bak-", StringComparison.Ordinal) >= 0)
                {
                    continue;
                }

                string manifestPath = Path.Combine(dir, "AppxManifest.xml");
                if (!File.Exists(manifestPath))
                {
                    continue;
                }

                try
                {
                    BedrockManifestInfo manifest = ReadManifestInfo(manifestPath);
                    if (string.IsNullOrEmpty(manifest.IdentityName))
                    {
                        continue;
                    }

                    result.Add(new BedrockPackageInfo
                    {
                        Version = manifest.PackageVersion,
                        Channel = string.Equals(manifest.IdentityName, BetaIdentity, StringComparison.Ordinal) ? "preview" : "release",
                        DirectoryPath = dir,
                        IdentityName = manifest.IdentityName,
                        PackageFamilyName = GetFamilyNameForIdentity(manifest.IdentityName),
                        ManifestPath = manifestPath,
                        Architecture = manifest.Architecture,
                        IsLocalImport = true,
                        InstalledAtUtc = Directory.GetLastWriteTimeUtc(dir),
                    });
                }
                catch
                {
                }
            }

            result.Sort((a, b) => CompareVersionsDescending(a.Version, b.Version));
            return result;
        }

        public async Task<BedrockPackageInfo> DownloadPackageAsync(BedrockCatalogEntry entry, IProgress<double> progress, CancellationToken cancellationToken)
        {
            if (entry == null)
            {
                throw new ArgumentNullException(nameof(entry));
            }

            progress?.Report(0);
            Exception lastError = null;
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string partPath = Path.Combine(_downloadsDir, Guid.NewGuid().ToString("N") + ".part");
                try
                {
                    BedrockPackageDownloadInfo download = await _fe3Client.ResolveAsync(entry.UpdateId, entry.RevisionNumber, cancellationToken).ConfigureAwait(false);
                    using (HttpResponseMessage response = await _httpClient.GetAsync(download.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
                    {
                        if (!response.IsSuccessStatusCode)
                        {
                            throw new HttpRequestException("Download HTTP " + ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture));
                        }

                        long? contentLength = response.Content.Headers.ContentLength;
                        using (Stream input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (FileStream output = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            byte[] buffer = new byte[CopyBufferSize];
                            long readTotal = 0;
                            int read;
                            while ((read = await input.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false)) > 0)
                            {
                                await output.WriteAsync(buffer, 0, read, cancellationToken).ConfigureAwait(false);
                                readTotal += read;
                                if (contentLength.HasValue && contentLength.Value > 0)
                                {
                                    double ratio = Math.Min(1.0, (double)readTotal / contentLength.Value);
                                    progress?.Report(ratio * 65.0);
                                }
                            }
                        }
                    }

                    byte[] actual = ComputeFileHash(partPath, download.Digest == null ? 0 : download.Digest.Length);
                    if (actual == null || !FixedTimeEquals(actual, download.Digest))
                    {
                        TryDeleteFile(partPath);
                        throw new BedrockException(BedrockErrorCode.HashMismatch);
                    }

                    progress?.Report(65);
                    BedrockPackageInfo installed = ExtractAndInstall(partPath, BuildSuffix(entry.UpdateId), entry.Channel, false, progress, 65, cancellationToken);
                    TryDeleteFile(partPath);
                    return installed;
                }
                catch (OperationCanceledException)
                {
                    TryDeleteFile(partPath);
                    throw;
                }
                catch (Exception ex)
                {
                    lastError = ex;
                    TryDeleteFile(partPath);
                    if (attempt >= 3)
                    {
                        throw;
                    }

                    await Task.Delay(800 * attempt, cancellationToken).ConfigureAwait(false);
                }
            }

            throw lastError ?? new BedrockException(BedrockErrorCode.InvalidPackage);
        }

        public Task<BedrockPackageInfo> ImportPackageAsync(string filePath, IProgress<double> progress, CancellationToken cancellationToken)
        {
            return Task.Run(() => ImportPackageCore(filePath, progress, cancellationToken), cancellationToken);
        }

        private BedrockPackageInfo ImportPackageCore(string filePath, IProgress<double> progress, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                throw new BedrockException(BedrockErrorCode.InvalidPackage, "Package file not found");
            }

            progress?.Report(0);
            string extension = Path.GetExtension(filePath) ?? string.Empty;
            if (extension.Equals(".appxbundle", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".msixbundle", StringComparison.OrdinalIgnoreCase))
            {
                string tempAppx = Path.Combine(_downloadsDir, Guid.NewGuid().ToString("N") + ".appx");
                try
                {
                    ExtractMainAppxFromBundle(filePath, tempAppx, cancellationToken);
                    progress?.Report(30);
                    return ExtractAndInstall(tempAppx, Guid.NewGuid().ToString("N").Substring(0, 8), null, true, progress, 30, cancellationToken);
                }
                finally
                {
                    TryDeleteFile(tempAppx);
                }
            }

            progress?.Report(10);
            return ExtractAndInstall(filePath, Guid.NewGuid().ToString("N").Substring(0, 8), null, true, progress, 10, cancellationToken);
        }

        public static BedrockManifestInfo ReadManifestInfo(string manifestPath)
        {
            XDocument doc = XDocument.Load(manifestPath);
            XElement identity = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Identity");
            XElement application = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Application");

            BedrockManifestInfo info = new BedrockManifestInfo
            {
                IdentityName = GetAttribute(identity, "Name"),
                Publisher = GetAttribute(identity, "Publisher"),
                PackageVersion = GetAttribute(identity, "Version"),
                Architecture = GetAttribute(identity, "ProcessorArchitecture"),
                Executable = GetAttribute(application, "Executable"),
                ApplicationId = GetAttribute(application, "Id"),
            };
            if (string.IsNullOrEmpty(info.Architecture))
            {
                info.Architecture = "neutral";
            }

            foreach (XElement dependency in doc.Descendants().Where(e => e.Name.LocalName == "PackageDependency"))
            {
                string arch = GetAttribute(dependency, "ProcessorArchitecture");
                if (string.IsNullOrEmpty(arch))
                {
                    arch = GetAttribute(dependency, "Architecture");
                }

                info.Dependencies.Add(new BedrockDependencyRequirement
                {
                    Name = GetAttribute(dependency, "Name"),
                    MinVersion = GetAttribute(dependency, "MinVersion"),
                    Architecture = arch,
                    Publisher = GetAttribute(dependency, "Publisher"),
                });
            }

            return info;
        }

        public static string GetFamilyNameForIdentity(string identityName)
        {
            return identityName + "_8wekyb3d8bbwe";
        }

        private BedrockPackageInfo ExtractAndInstall(string packageFile, string suffix, string channelHint, bool isLocalImport, IProgress<double> progress, double progressStart, CancellationToken cancellationToken)
        {
            string tempDir = Path.Combine(_packagesDir, ".tmp-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                BedrockManifestInfo manifest = ExtractToDirectory(packageFile, tempDir, progress, progressStart, cancellationToken);
                if (string.IsNullOrEmpty(manifest.IdentityName) || string.IsNullOrEmpty(manifest.Publisher))
                {
                    throw new BedrockException(BedrockErrorCode.InvalidPackage, "Manifest identity incomplete");
                }

                bool knownIdentity = manifest.IdentityName.Equals(UwpIdentity, StringComparison.Ordinal) ||
                    manifest.IdentityName.Equals(BetaIdentity, StringComparison.Ordinal);
                if (!knownIdentity || !manifest.Publisher.StartsWith(PublisherPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    throw new BedrockException(BedrockErrorCode.UnsupportedIdentity, manifest.IdentityName);
                }

                if (string.IsNullOrWhiteSpace(manifest.ApplicationId) || string.IsNullOrWhiteSpace(manifest.Executable))
                {
                    throw new BedrockException(BedrockErrorCode.InvalidPackage, "Application entry missing");
                }

                string versionSafe = SanitizeVersion(manifest.PackageVersion);
                string dirName = versionSafe + "-" + SanitizeSuffix(suffix);
                string finalDir = Path.Combine(_packagesDir, dirName);
                string backupDir = null;
                try
                {
                    if (Directory.Exists(finalDir))
                    {
                        backupDir = finalDir + ".bak-" + Guid.NewGuid().ToString("N");
                        Directory.Move(finalDir, backupDir);
                    }

                    Directory.Move(tempDir, finalDir);
                }
                catch
                {
                    if (backupDir != null && Directory.Exists(backupDir) && !Directory.Exists(finalDir))
                    {
                        Directory.Move(backupDir, finalDir);
                    }

                    throw;
                }

                if (backupDir != null && Directory.Exists(backupDir))
                {
                    try
                    {
                        Directory.Delete(backupDir, true);
                    }
                    catch
                    {
                    }
                }

                string channel = isLocalImport
                    ? (manifest.IdentityName.Equals(BetaIdentity, StringComparison.Ordinal) ? "preview" : "release")
                    : (!string.IsNullOrEmpty(channelHint) ? channelHint : (manifest.IdentityName.Equals(BetaIdentity, StringComparison.Ordinal) ? "preview" : "release"));

                progress?.Report(100);
                return new BedrockPackageInfo
                {
                    Version = manifest.PackageVersion,
                    Channel = channel,
                    DirectoryPath = finalDir,
                    IdentityName = manifest.IdentityName,
                    PackageFamilyName = GetFamilyNameForIdentity(manifest.IdentityName),
                    ManifestPath = Path.Combine(finalDir, "AppxManifest.xml"),
                    Architecture = manifest.Architecture,
                    IsLocalImport = isLocalImport,
                    InstalledAtUtc = DateTime.UtcNow,
                };
            }
            catch (BedrockException)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is InvalidDataException || ex is IOException || ex is UnauthorizedAccessException || ex is System.Xml.XmlException)
            {
                throw new BedrockException(BedrockErrorCode.InvalidPackage, ex.GetType().Name, ex);
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    try
                    {
                        Directory.Delete(tempDir, true);
                    }
                    catch
                    {
                    }
                }
            }
        }

        private static BedrockManifestInfo ExtractToDirectory(string packageFile, string tempDir, IProgress<double> progress, double progressStart, CancellationToken cancellationToken)
        {
            string rootFull = Path.GetFullPath(tempDir);
            if (!rootFull.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal))
            {
                rootFull += Path.DirectorySeparatorChar;
            }

            long totalWritten = 0;
            using (FileStream zipStream = File.OpenRead(packageFile))
            using (ZipArchive archive = new ZipArchive(zipStream, ZipArchiveMode.Read))
            {
                long declaredTotal = 0;
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    if (entry.Length > 0)
                    {
                        declaredTotal += entry.Length;
                    }
                }

                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (IsDirectoryEntry(entry) || string.Equals(entry.Name, "AppxSignature.p7x", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    string rawName = entry.FullName;
                    if (string.IsNullOrWhiteSpace(rawName) || Path.IsPathRooted(rawName))
                    {
                        throw new BedrockException(BedrockErrorCode.InvalidPackage, "Unsafe archive entry");
                    }

                    string normalized = rawName.Replace('\\', '/');
                    if (normalized.StartsWith("/", StringComparison.Ordinal) || normalized.IndexOf(':') >= 0 ||
                        normalized.Split('/').Any(segment => segment == ".."))
                    {
                        throw new BedrockException(BedrockErrorCode.InvalidPackage, "Unsafe archive entry");
                    }

                    string destination = Path.GetFullPath(Path.Combine(tempDir, normalized));
                    if (!destination.StartsWith(rootFull, PlatformInfo.PathComparison))
                    {
                        throw new BedrockException(BedrockErrorCode.InvalidPackage, "Archive path escape");
                    }

                    string parentDir = Path.GetDirectoryName(destination);
                    if (!string.IsNullOrEmpty(parentDir))
                    {
                        Directory.CreateDirectory(parentDir);
                    }

                    using (Stream input = entry.Open())
                    using (FileStream output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        byte[] buffer = new byte[CopyBufferSize];
                        int read;
                        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            output.Write(buffer, 0, read);
                            totalWritten += read;
                            if (totalWritten > MaxExtractedBytes)
                            {
                                throw new BedrockException(BedrockErrorCode.InvalidPackage, "Package size limit exceeded");
                            }
                        }
                    }

                    if (declaredTotal > 0)
                    {
                        double ratio = Math.Min(1.0, (double)totalWritten / declaredTotal);
                        progress?.Report(progressStart + (90.0 - progressStart) * ratio);
                    }
                }
            }

            string manifestPath = Path.Combine(tempDir, "AppxManifest.xml");
            if (!File.Exists(manifestPath))
            {
                throw new BedrockException(BedrockErrorCode.InvalidPackage, "AppxManifest.xml missing");
            }

            return ReadManifestInfo(manifestPath);
        }

        private static void ExtractMainAppxFromBundle(string bundlePath, string destinationFile, CancellationToken cancellationToken)
        {
            try
            {
                using (FileStream stream = File.OpenRead(bundlePath))
                using (ZipArchive outer = new ZipArchive(stream, ZipArchiveMode.Read))
                {
                    foreach (ZipArchiveEntry entry in outer.Entries)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        string name = entry.Name ?? string.Empty;
                        if (IsDirectoryEntry(entry) || name.IndexOf(".Resources", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            continue;
                        }

                        string ext = Path.GetExtension(name);
                        if (!ext.Equals(".appx", StringComparison.OrdinalIgnoreCase) && !ext.Equals(".msix", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        using (MemoryStream buffer = new MemoryStream())
                        {
                            using (Stream innerStream = entry.Open())
                            {
                                innerStream.CopyTo(buffer);
                            }

                            if (!IsWhitelistedMainPackage(buffer))
                            {
                                continue;
                            }

                            buffer.Position = 0;
                            using (FileStream output = new FileStream(destinationFile, FileMode.Create, FileAccess.Write, FileShare.None))
                            {
                                buffer.CopyTo(output);
                            }

                            return;
                        }
                    }
                }
            }
            catch (BedrockException)
            {
                throw;
            }
            catch (Exception ex) when (ex is InvalidDataException || ex is IOException || ex is System.Xml.XmlException)
            {
                throw new BedrockException(BedrockErrorCode.InvalidPackage, ex.GetType().Name, ex);
            }

            throw new BedrockException(BedrockErrorCode.InvalidPackage, "Main package not found in bundle");
        }

        private static bool IsWhitelistedMainPackage(MemoryStream zipBuffer)
        {
            try
            {
                zipBuffer.Position = 0;
                using (ZipArchive inner = new ZipArchive(zipBuffer, ZipArchiveMode.Read, true))
                {
                    ZipArchiveEntry manifestEntry = inner.Entries.FirstOrDefault(e =>
                        string.Equals(e.FullName, "AppxManifest.xml", StringComparison.OrdinalIgnoreCase));
                    if (manifestEntry == null)
                    {
                        return false;
                    }

                    XDocument doc;
                    using (Stream manifestStream = manifestEntry.Open())
                    {
                        doc = XDocument.Load(manifestStream);
                    }

                    XElement identity = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Identity");
                    string name = GetAttribute(identity, "Name");
                    XElement application = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Application");
                    bool hasApp = application != null && !string.IsNullOrEmpty(GetAttribute(application, "Executable"));
                    return hasApp && (string.Equals(name, UwpIdentity, StringComparison.Ordinal) ||
                        string.Equals(name, BetaIdentity, StringComparison.Ordinal));
                }
            }
            catch
            {
                return false;
            }
        }

        private static bool IsDirectoryEntry(ZipArchiveEntry entry)
        {
            return string.IsNullOrEmpty(entry.Name) ||
                entry.FullName.EndsWith("/", StringComparison.Ordinal) ||
                entry.FullName.EndsWith("\\", StringComparison.Ordinal);
        }

        private static byte[] ComputeFileHash(string filePath, int expectedLength)
        {
            using (HashAlgorithm algorithm = expectedLength == 20 ? (HashAlgorithm)SHA1.Create() : expectedLength == 32 ? SHA256.Create() : null)
            {
                if (algorithm == null)
                {
                    return null;
                }

                using (FileStream stream = File.OpenRead(filePath))
                {
                    return algorithm.ComputeHash(stream);
                }
            }
        }

        private static bool FixedTimeEquals(byte[] left, byte[] right)
        {
            if (left == null || right == null)
            {
                return false;
            }

            int diff = left.Length ^ right.Length;
            int length = Math.Min(left.Length, right.Length);
            for (int i = 0; i < length; i++)
            {
                diff |= left[i] ^ right[i];
            }

            return diff == 0;
        }

        private static string GetAttribute(XElement element, string localName)
        {
            if (element == null)
            {
                return null;
            }

            XAttribute attribute = element.Attributes().FirstOrDefault(a => a.Name.LocalName == localName);
            return attribute == null ? null : attribute.Value;
        }

        private static string SanitizeVersion(string version)
        {
            StringBuilder builder = new StringBuilder();
            if (!string.IsNullOrEmpty(version))
            {
                foreach (char c in version)
                {
                    if (char.IsLetterOrDigit(c) || c == '.' || c == '-' || c == '_')
                    {
                        builder.Append(c);
                    }
                }
            }

            return builder.Length == 0 ? "unknown" : builder.ToString();
        }

        private static string BuildSuffix(string updateId)
        {
            string clean = SanitizeSuffix(updateId);
            return clean.Length >= 8 ? clean.Substring(0, 8) : clean;
        }

        private static string SanitizeSuffix(string value)
        {
            StringBuilder builder = new StringBuilder();
            if (!string.IsNullOrEmpty(value))
            {
                foreach (char c in value)
                {
                    if (char.IsLetterOrDigit(c))
                    {
                        builder.Append(char.ToLowerInvariant(c));
                    }
                }
            }

            return builder.Length == 0 ? Guid.NewGuid().ToString("N").Substring(0, 8) : builder.ToString();
        }

        private static int CompareVersionsDescending(string a, string b)
        {
            Version va;
            Version vb;
            bool pa = Version.TryParse(a, out va);
            bool pb = Version.TryParse(b, out vb);
            if (pa && pb)
            {
                return vb.CompareTo(va);
            }

            return string.CompareOrdinal(b, a);
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
            }
        }
    }
}
