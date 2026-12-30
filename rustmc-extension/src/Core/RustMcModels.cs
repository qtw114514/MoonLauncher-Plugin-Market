using System;
using System.Collections.Generic;

namespace MoonLauncher.RustMcExtension.Core
{
    public sealed class RustMcReleaseItem
    {
        public string Tag { get; set; } = string.Empty;
        public string Version { get; set; } = string.Empty;
        public string McVersion { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Channel { get; set; } = "release";
        public string TargetMc { get; set; } = string.Empty;
        public long AssetId { get; set; }
        public string DownloadUrl { get; set; } = string.Empty;
        public string BrowserUrl { get; set; } = string.Empty;
        public List<string> DownloadUrls { get; set; } = new List<string>();
        public string Sha256SumsUrl { get; set; } = string.Empty;
        public string Sha256SumsBrowserUrl { get; set; } = string.Empty;
        public string SumsSha256 { get; set; } = string.Empty;
        public long Size { get; set; }
        public string Sha256 { get; set; } = string.Empty;
        public DateTimeOffset PublishedAt { get; set; }
    }

    public sealed class RustMcLocalPackage
    {
        public string Version { get; set; } = string.Empty;
        public string McVersion { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Tag { get; set; } = string.Empty;
        public string TargetMc { get; set; } = string.Empty;
        public string DirectoryPath { get; set; } = string.Empty;
        public string ExecutablePath { get; set; } = string.Empty;
    }
}
