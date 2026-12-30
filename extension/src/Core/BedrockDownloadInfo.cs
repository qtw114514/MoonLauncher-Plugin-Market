using MoonLauncher.Core.Platform;

namespace MoonLauncher.Core.Game
{
    public static class BedrockDownloadInfo
    {
        public const string StoreProductId = "9NBLGGH2JHXJ";
        public const string OfficialStoreUrl = "https://www.xbox.com/games/store/minecraft-for-windows/9NBLGGH2JHXJ";
        public const string OfficialPreviewStoreUrl = "https://apps.microsoft.com/detail/9P5X4QVLC2XR";

        public static bool IsWindowsSupported
        {
            get { return PlatformInfo.IsWindows; }
        }
    }
}
