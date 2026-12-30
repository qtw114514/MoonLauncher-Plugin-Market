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
using MoonLauncher.Core.Game.Bedrock.Gdk;
using MoonLauncher.Core.Json;

namespace MoonLauncher.Core.Game.Bedrock
{
    public sealed class BedrockGdkInstallService
    {
        private const string BLoaderZipUrl = "https://github.com/Chlna6666/BLoader/releases/download/v0.2.80/BLoader-0.2.80-windows-x64.zip";
        private const string BLoaderSha256 = "fc99379bc3ba3338c4e74850ccc178edf37aea285867840453af4aa2ac78ca9b";
        private const long BLoaderSize = 1495552;
        private const long MaxZipDownloadBytes = 20L * 1024L * 1024L;
        private const int BufferSize = 81920;
        private const long ProgressStepBytes = 4L * 1024L * 1024L;

        private readonly string _storageRoot;
        private readonly HttpClient _packageHttp;
        private readonly HttpClient _githubHttp;

        public BedrockGdkInstallService(string storageRoot)
            : this(storageRoot, null, null)
        {
        }

        internal BedrockGdkInstallService(string root, HttpMessageHandler packageHandler, HttpMessageHandler githubHandler)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                throw new ArgumentException("Storage root is required", nameof(root));
            }

            _storageRoot = root;
            _packageHttp = packageHandler != null
                ? new HttpClient(packageHandler, false)
                : new HttpClient(new HttpClientHandler { AllowAutoRedirect = true });
            _githubHttp = githubHandler != null
                ? new HttpClient(githubHandler, false)
                : new HttpClient();
            _githubHttp.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "MoonLauncher");
        }

        public IList<BedrockGdkPackageInfo> ListInstalled()
        {
            var result = new List<BedrockGdkPackageInfo>();
            string root = PackagesRoot;
            if (!Directory.Exists(root))
            {
                return result;
            }

            foreach (string directory in Directory.GetDirectories(root))
            {
                string name = Path.GetFileName(directory);
                if (name.StartsWith(".tmp", StringComparison.Ordinal) || name.StartsWith(".old", StringComparison.Ordinal))
                {
                    continue;
                }

                string exePath = FindFileUpToDepth(directory, "Minecraft.Windows.exe", 3);
                bool hasManifest = File.Exists(Path.Combine(directory, "AppxManifest.xml"));
                if (exePath == null && !hasManifest)
                {
                    continue;
                }

                var info = new BedrockGdkPackageInfo
                {
                    Version = StripHashSuffix(name),
                    Channel = "release",
                    DirectoryPath = directory,
                    ExecutablePath = exePath,
                    PackageVersionId = "",
                    Date = "",
                    Md5 = "",
                    InstalledAtUtcIso = Directory.GetCreationTimeUtc(directory).ToString("o")
                };

                string infoPath = Path.Combine(directory, "ml-gdk-info.json");
                if (File.Exists(infoPath))
                {
                    try
                    {
                        JNode node = JNode.Parse(File.ReadAllText(infoPath));
                        info.Version = ReadString(node, "Version") ?? info.Version;
                        info.Channel = ReadString(node, "Channel") ?? info.Channel;
                        info.Md5 = ReadString(node, "Md5") ?? "";
                        info.PackageVersionId = ReadString(node, "PackageVersionId") ?? "";
                        info.Date = ReadString(node, "Date") ?? "";
                        string relative = ReadString(node, "ExecutableRelativePath");
                        if (!string.IsNullOrEmpty(relative))
                        {
                            string candidate = Path.Combine(directory, relative);
                            if (File.Exists(candidate))
                            {
                                info.ExecutablePath = candidate;
                            }
                        }
                    }
                    catch
                    {
                    }
                }

                info.LoaderKind = BedrockLoaderService.ReadMarker(directory, out string loaderVersion);
                info.LoaderVersion = loaderVersion;
                if (string.IsNullOrEmpty(info.LoaderKind))
                {
                    info.LoaderKind = File.Exists(Path.Combine(directory, "mods", "LeviLamina", "LeviLamina.dll"))
                        ? BedrockLoaderService.LeviLaminaLoader
                        : BedrockLoaderService.BLoaderKind;
                }

                result.Add(info);
            }

            return result;
        }

        public async Task<BedrockGdkPackageInfo> DownloadAndExtractAsync(UnifiedBedrockCatalogItem item, IProgress<double> progress, CancellationToken cancellationToken)
        {
            if (item == null || !string.Equals(item.PackageKind, "GDK", StringComparison.Ordinal))
            {
                throw new ArgumentException("Item must be a GDK package", nameof(item));
            }

            if (string.IsNullOrWhiteSpace(item.DownloadUrl) || !IsWhitelistedCdnUrl(item.DownloadUrl))
            {
                throw new ArgumentException("GDK download URL is not a trusted Xbox CDN URL", nameof(item));
            }

            List<string> candidates = BuildCandidateUrls(item.DownloadUrl);
            Directory.CreateDirectory(ArchivesRoot);
            string safeVersion = SanitizeName(item.Version);
            string hash8 = ComputeSha256Hex(Encoding.UTF8.GetBytes(item.DownloadUrl)).Substring(0, 8);
            string archivePath = Path.Combine(ArchivesRoot, safeVersion + "-" + hash8 + ".msixvc");
            string partPath = archivePath + ".part";

            bool reuseArchive = File.Exists(archivePath) && new FileInfo(archivePath).Length > 0
                && (IsValidMd5Hex(item.Md5) ? ComputeFileMd5Hex(archivePath).Equals(item.Md5, StringComparison.OrdinalIgnoreCase) : ValidateXvcMagic(archivePath));

            if (reuseArchive)
            {
                progress?.Report(35);
            }
            else
            {
                Exception lastError = null;
                bool completed = false;
                int maxAttempts = Math.Max(4, candidates.Count);
                for (int attempt = 0; attempt < maxAttempts && !completed; attempt++)
                {
                    string url = candidates[attempt % candidates.Count];
                    try
                    {
                        await DownloadPartAsync(url, partPath, progress, cancellationToken).ConfigureAwait(false);
                        if (IsValidMd5Hex(item.Md5))
                        {
                            string actualMd5 = ComputeFileMd5Hex(partPath);
                            if (!FixedTimeEqualsHex(actualMd5, item.Md5))
                            {
                                throw new InvalidDataException("GDK package MD5 mismatch");
                            }
                        }
                        else if (!ValidateXvcMagic(partPath))
                        {
                            throw new InvalidDataException("GDK package is not a valid msft-xvd archive");
                        }

                        completed = true;
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex) when (ex is HttpRequestException || ex is IOException || ex is InvalidDataException)
                    {
                        lastError = ex;
                        if (ex is InvalidDataException && File.Exists(partPath))
                        {
                            try { File.Delete(partPath); } catch { }
                        }
                    }
                }

                if (!completed)
                {
                    throw new IOException("GDK package download failed after retries", lastError);
                }

                if (File.Exists(archivePath))
                {
                    File.Delete(archivePath);
                }

                File.Move(partPath, archivePath);
                progress?.Report(35);
            }

            string staging = Path.Combine(PackagesRoot, ".tmp-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            try
            {
                var mappedProgress = new Progress<double>(value =>
                {
                    double normalized = value <= 1.0 ? value * 100.0 : value;
                    double mapped = 35.0 + Math.Max(0.0, Math.Min(100.0, normalized)) * 0.6;
                    progress?.Report(mapped);
                });
                XvcExtractor.Extract(archivePath, staging, BedrockGdkKeys.GetPublicCikHex96List(), mappedProgress, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                TryDeleteDirectory(staging);
                throw;
            }
            catch (Exception ex)
            {
                TryDeleteDirectory(staging);
                throw new InvalidDataException("GDK decrypt failed with available CIK keys", ex);
            }

            string stagedExe = FindFileUpToDepth(staging, "Minecraft.Windows.exe", 3);
            if (stagedExe == null)
            {
                TryDeleteDirectory(staging);
                throw new InvalidDataException("Minecraft.Windows.exe not found after GDK extraction");
            }

            string relativeExe = GetRelativePath(staging, stagedExe);
            WritePackageInfo(staging, new BedrockGdkPackageInfo
            {
                Version = item.Version,
                Channel = item.Channel,
                ExecutablePath = stagedExe,
                PackageVersionId = item.PackageVersion,
                Date = item.Date,
                Md5 = item.Md5,
                InstalledAtUtcIso = DateTime.UtcNow.ToString("o")
            }, relativeExe);

            string finalDirectory = Path.Combine(PackagesRoot, safeVersion + "-" + hash8);
            string backupDirectory = Path.Combine(PackagesRoot, ".old-" + Guid.NewGuid().ToString("N"));
            bool movedOld = false;
            try
            {
                if (Directory.Exists(finalDirectory))
                {
                    Directory.Move(finalDirectory, backupDirectory);
                    movedOld = true;
                }

                Directory.Move(staging, finalDirectory);
                if (movedOld)
                {
                    TryDeleteDirectory(backupDirectory);
                }
            }
            catch
            {
                if (movedOld && !Directory.Exists(finalDirectory) && Directory.Exists(backupDirectory))
                {
                    Directory.Move(backupDirectory, finalDirectory);
                }

                TryDeleteDirectory(staging);
                throw;
            }

            progress?.Report(100);
            return new BedrockGdkPackageInfo
            {
                Version = item.Version,
                Channel = item.Channel,
                DirectoryPath = finalDirectory,
                ExecutablePath = Path.Combine(finalDirectory, relativeExe),
                PackageVersionId = item.PackageVersion,
                Date = item.Date,
                Md5 = item.Md5,
                InstalledAtUtcIso = DateTime.UtcNow.ToString("o")
            };
        }

        public async Task<string> EnsureBLoaderAsync(IProgress<double> progress, CancellationToken cancellationToken)
        {
            string targetDirectory = Path.Combine(_storageRoot, "loaders", "BLoader", "0.2.80");
            string targetPath = Path.Combine(targetDirectory, "BLoader.dll");
            if (File.Exists(targetPath) && IsValidBLoaderFile(targetPath))
            {
                progress?.Report(100);
                return targetPath;
            }

            byte[] zipBytes;
            using (HttpResponseMessage response = await _githubHttp.GetAsync(BLoaderZipUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                using (Stream stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using (var memory = new MemoryStream())
                {
                    var buffer = new byte[BufferSize];
                    long total = 0;
                    while (true)
                    {
                        int read = await stream.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false);
                        if (read == 0)
                        {
                            break;
                        }

                        total += read;
                        if (total > MaxZipDownloadBytes)
                        {
                            throw new InvalidDataException("BLoader archive exceeds size limit");
                        }

                        memory.Write(buffer, 0, read);
                        progress?.Report(total * 80.0 / MaxZipDownloadBytes);
                    }

                    zipBytes = memory.ToArray();
                }
            }

            byte[] dllBytes;
            using (var zipStream = new MemoryStream(zipBytes, false))
            using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Read))
            {
                ZipArchiveEntry entry = archive.Entries
                    .Where(e => string.Equals(Path.GetFileName(e.FullName.Replace('/', Path.DirectorySeparatorChar)), "BLoader.dll", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(e => e.FullName.Length)
                    .FirstOrDefault();
                if (entry == null)
                {
                    throw new InvalidDataException("BLoader.dll not found in archive");
                }

                using (Stream entryStream = entry.Open())
                using (var memory = new MemoryStream())
                {
                    var buffer = new byte[BufferSize];
                    long total = 0;
                    while (true)
                    {
                        int read = await entryStream.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false);
                        if (read == 0)
                        {
                            break;
                        }

                        total += read;
                        if (total > MaxZipDownloadBytes)
                        {
                            throw new InvalidDataException("BLoader.dll exceeds size limit");
                        }

                        memory.Write(buffer, 0, read);
                    }

                    dllBytes = memory.ToArray();
                }
            }

            string hash = ComputeSha256Hex(dllBytes);
            if (dllBytes.LongLength != BLoaderSize || !hash.Equals(BLoaderSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("BLoader.dll SHA256 verification failed");
            }

            Directory.CreateDirectory(targetDirectory);
            string tempPath = targetPath + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllBytes(tempPath, dllBytes);
            try
            {
                if (File.Exists(targetPath))
                {
                    File.Delete(targetPath);
                }

                File.Move(tempPath, targetPath);
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }

            progress?.Report(100);
            return targetPath;
        }

        internal bool IsWhitelistedCdnUrl(string url)
        {
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri))
            {
                return false;
            }

            if (!string.Equals(uri.Scheme, "http", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            string host = uri.Host.ToLowerInvariant();
            return host == "xboxlive.cn" || host.EndsWith(".xboxlive.cn", StringComparison.Ordinal)
                || host == "xboxlive.com" || host.EndsWith(".xboxlive.com", StringComparison.Ordinal);
        }

        internal bool ValidateXvcMagic(string filePath)
        {
            try
            {
                using (var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (stream.Length < 520)
                    {
                        return false;
                    }

                    stream.Seek(512, SeekOrigin.Begin);
                    var magic = new byte[8];
                    int offset = 0;
                    while (offset < magic.Length)
                    {
                        int read = stream.Read(magic, offset, magic.Length - offset);
                        if (read == 0)
                        {
                            return false;
                        }

                        offset += read;
                    }

                    return Encoding.ASCII.GetString(magic) == "msft-xvd";
                }
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }

        private async Task DownloadPartAsync(string url, string partPath, IProgress<double> progress, CancellationToken cancellationToken)
        {
            long offset = File.Exists(partPath) ? new FileInfo(partPath).Length : 0;
            using (var request = new HttpRequestMessage(HttpMethod.Get, url))
            {
                if (offset > 0)
                {
                    request.Headers.TryAddWithoutValidation("Range", "bytes=" + offset.ToString(System.Globalization.CultureInfo.InvariantCulture) + "-");
                }

                using (HttpResponseMessage response = await _packageHttp.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
                {
                    bool isPartial = response.StatusCode == HttpStatusCode.PartialContent;
                    if (response.StatusCode != HttpStatusCode.OK && !isPartial)
                    {
                        throw new IOException("Unexpected HTTP status " + (int)response.StatusCode);
                    }

                    bool append = offset > 0 && isPartial;
                    long baseOffset = append ? offset : 0;
                    long contentLength = response.Content.Headers.ContentLength ?? 0;
                    long totalLength = response.Content.Headers.ContentRange != null && response.Content.Headers.ContentRange.Length.HasValue
                        ? response.Content.Headers.ContentRange.Length.Value
                        : baseOffset + contentLength;

                    using (Stream source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (var destination = new FileStream(partPath, append ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        var buffer = new byte[BufferSize];
                        long received = baseOffset;
                        long lastReportAt = -ProgressStepBytes;
                        progress?.Report(totalLength > 0 ? Math.Min(35.0, received * 35.0 / totalLength) : 0);
                        while (true)
                        {
                            int read = await source.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false);
                            if (read == 0)
                            {
                                break;
                            }

                            await destination.WriteAsync(buffer, 0, read, cancellationToken).ConfigureAwait(false);
                            received += read;
                            if (received - lastReportAt >= ProgressStepBytes)
                            {
                                lastReportAt = received;
                                if (totalLength > 0)
                                {
                                    progress?.Report(Math.Min(35.0, received * 35.0 / totalLength));
                                }
                            }
                        }
                    }
                }
            }
        }

        private List<string> BuildCandidateUrls(string originalUrl)
        {
            var list = new List<string> { originalUrl };
            Uri uri = new Uri(originalUrl);
            if (string.Equals(uri.Host, "assets1.xboxlive.cn", StringComparison.OrdinalIgnoreCase))
            {
                string[] fallbackHosts = { "assets2.xboxlive.cn", "assets2.xboxlive.com", "assets1.xboxlive.com" };
                foreach (string host in fallbackHosts)
                {
                    list.Add("http://" + host + uri.PathAndQuery);
                }
            }

            return list;
        }

        private string PackagesRoot
        {
            get { return Path.Combine(_storageRoot, "gdk-packages"); }
        }

        private string ArchivesRoot
        {
            get { return Path.Combine(_storageRoot, "gdk-archives"); }
        }

        private static void WritePackageInfo(string stagingRoot, BedrockGdkPackageInfo info, string relativeExe)
        {
            JNode node = JNode.CreateObject();
            node["Version"] = JNode.CreateString(info.Version ?? "");
            node["Channel"] = JNode.CreateString(info.Channel ?? "release");
            node["ExecutableRelativePath"] = JNode.CreateString(relativeExe ?? "");
            node["Md5"] = JNode.CreateString(info.Md5 ?? "");
            node["PackageVersionId"] = JNode.CreateString(info.PackageVersionId ?? "");
            node["Date"] = JNode.CreateString(info.Date ?? "");
            string target = Path.Combine(stagingRoot, "ml-gdk-info.json");
            string temp = target + ".tmp";
            File.WriteAllText(temp, node.Serialize(), Encoding.UTF8);
            File.Copy(temp, target, true);
            File.Delete(temp);
        }

        private static string FindFileUpToDepth(string root, string fileName, int maxDepth)
        {
            string direct = Path.Combine(root, fileName);
            if (File.Exists(direct))
            {
                return direct;
            }

            if (maxDepth <= 0 || !Directory.Exists(root))
            {
                return null;
            }

            foreach (string directory in Directory.GetDirectories(root))
            {
                string found = FindFileUpToDepth(directory, fileName, maxDepth - 1);
                if (found != null)
                {
                    return found;
                }
            }

            return null;
        }

        private static string GetRelativePath(string root, string fullPath)
        {
            string normalizedRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            string normalizedFile = Path.GetFullPath(fullPath);
            return normalizedFile.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase)
                ? normalizedFile.Substring(normalizedRoot.Length)
                : Path.GetFileName(normalizedFile);
        }

        private static bool IsValidBLoaderFile(string path)
        {
            try
            {
                if (new FileInfo(path).Length != BLoaderSize)
                {
                    return false;
                }

                return ComputeSha256Hex(File.ReadAllBytes(path)).Equals(BLoaderSha256, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static string ComputeFileMd5Hex(string path)
        {
            using (MD5 md5 = MD5.Create())
            using (Stream stream = File.OpenRead(path))
            {
                return BytesToHex(md5.ComputeHash(stream));
            }
        }

        private static string ComputeSha256Hex(byte[] data)
        {
            using (SHA256 sha = SHA256.Create())
            {
                return BytesToHex(sha.ComputeHash(data));
            }
        }

        private static string BytesToHex(byte[] bytes)
        {
            return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
        }

        private static bool IsValidMd5Hex(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length != 32)
            {
                return false;
            }

            foreach (char c in value)
            {
                bool hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!hex)
                {
                    return false;
                }
            }

            return true;
        }

        private static bool FixedTimeEqualsHex(string a, string b)
        {
            if (a == null || b == null || a.Length != b.Length)
            {
                return false;
            }

            int diff = 0;
            for (int i = 0; i < a.Length; i++)
            {
                diff |= char.ToLowerInvariant(a[i]) ^ char.ToLowerInvariant(b[i]);
            }

            return diff == 0;
        }

        private static string SanitizeName(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return "unknown";
            }

            var builder = new StringBuilder(value.Length);
            foreach (char c in value)
            {
                bool safe = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')
                    || c == '.' || c == '-' || c == '_';
                builder.Append(safe ? c : '_');
            }

            return builder.ToString();
        }

        private static string StripHashSuffix(string name)
        {
            int lastDash = name.LastIndexOf('-');
            if (lastDash > 0 && name.Length - lastDash - 1 == 8)
            {
                return name.Substring(0, lastDash);
            }

            return name;
        }

        private static string ReadString(JNode node, string key)
        {
            JNode value = node == null ? null : node[key];
            return value != null && value.Type == JNodeType.String ? value.AsString() : null;
        }

        private static void TryDeleteDirectory(string path)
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
    }
}
