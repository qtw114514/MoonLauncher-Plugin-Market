namespace MoonLauncher.Core.Game.Bedrock
{
    public sealed class OfficialBedrockStatus
    {
        public bool GamingServicesInstalled { get; set; }
        public bool HasOfficialStoreVersion { get; set; }
        public string Version { get; set; } = string.Empty;
        public string PackageFullName { get; set; } = string.Empty;
        public string PackageFamilyName { get; set; } = string.Empty;
        public string InstallLocation { get; set; } = string.Empty;
        public string ApplicationId { get; set; } = "App";
    }
}
