namespace MoonLauncher.Core.Game.Bedrock
{
    public sealed class BedrockDeploymentStatus
    {
        public bool DeveloperModeEnabled { get; set; }
        public bool HasConflictingPackage { get; set; }
        public string CurrentPackageFullName { get; set; }
        public string CurrentInstallLocation { get; set; }
        public string CurrentPackageFamilyName { get; set; }
        public bool IsManagedRegistration { get; set; }
    }
}
