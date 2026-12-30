namespace MoonLauncher.Core.Game.Bedrock
{
    public sealed class UnifiedBedrockCatalogItem
    {
        public UnifiedBedrockCatalogItem()
        {
            RevisionNumber = 1;
        }

        public string Version { get; set; }
        public string Channel { get; set; }
        public string PackageKind { get; set; }
        public string PackageVersion { get; set; }
        public string Date { get; set; }
        public string Architecture { get; set; }
        public string UpdateId { get; set; }
        public string DownloadUrl { get; set; }
        public string Md5 { get; set; }
        public int RevisionNumber { get; set; }

        public string UniqueKey
        {
            get { return PackageKind + ":" + Channel + ":" + Version + ":" + Architecture; }
        }
    }
}
