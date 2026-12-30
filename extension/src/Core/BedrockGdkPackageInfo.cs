namespace MoonLauncher.Core.Game.Bedrock
{
    public sealed class BedrockGdkPackageInfo
    {
        public string Version { get; set; }
        public string Channel { get; set; }
        public string DirectoryPath { get; set; }
        public string ExecutablePath { get; set; }
        public string PackageVersionId { get; set; }
        public string Date { get; set; }
        public string Md5 { get; set; }
        public string InstalledAtUtcIso { get; set; }
        public string LoaderKind { get; set; }
        public string LoaderVersion { get; set; }

        public string DisplayVersion
        {
            get { return Version; }
        }
    }
}
