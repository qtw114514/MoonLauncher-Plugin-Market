namespace MoonLauncher.Core.Game.Bedrock
{
    public sealed class BedrockPackageDownloadInfo
    {
        public BedrockPackageDownloadInfo(string url, byte[] digest)
        {
            Url = url;
            Digest = digest;
        }

        public string Url { get; private set; }
        public byte[] Digest { get; private set; }
    }
}
