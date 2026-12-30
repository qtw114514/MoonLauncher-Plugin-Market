namespace MoonLauncher.Core.Game.Bedrock
{
    public sealed class BedrockCatalogEntry
    {
        public BedrockCatalogEntry(string version, string channel, string updateId, int revisionNumber)
        {
            Version = version;
            Channel = channel;
            UpdateId = updateId;
            RevisionNumber = revisionNumber <= 0 ? 1 : revisionNumber;
        }

        public string Version { get; private set; }
        public string Channel { get; private set; }
        public string UpdateId { get; private set; }
        public int RevisionNumber { get; private set; }
    }
}
