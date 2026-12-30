using System;

namespace MoonLauncher.Core.Game.Bedrock
{
    public sealed class BedrockPackageInfo
    {
        public string Version { get; set; }
        public string Channel { get; set; }
        public string DirectoryPath { get; set; }
        public string IdentityName { get; set; }
        public string PackageFamilyName { get; set; }
        public string ApplicationId { get; set; }
        public string ManifestPath { get; set; }
        public string Architecture { get; set; }
        public bool IsLocalImport { get; set; }
        public bool IsOfficialStorePackage { get; set; }
        public bool IsGdkPackage { get; set; }
        public string ExecutablePath { get; set; }
        public string LoaderKind { get; set; }
        public string LoaderVersion { get; set; }
        public DateTime InstalledAtUtc { get; set; }
    }
}
