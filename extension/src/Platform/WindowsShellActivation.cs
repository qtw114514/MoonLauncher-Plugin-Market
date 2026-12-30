using System;
using MoonLauncher.Core.Platform;
using System.Runtime.InteropServices;

namespace MoonLauncher.BedrockExtension.Platform
{
    public static class WindowsShellActivation
    {
        public static string BuildAppsFolderPath(string packageFamilyName, string applicationId)
        {
            return "shell:AppsFolder\\" + packageFamilyName + "!" + applicationId;
        }

        public static long OpenAppsFolder(string packageFamilyName, string applicationId)
        {
            return OpenPath(BuildAppsFolderPath(packageFamilyName, applicationId));
        }

        public static long OpenStoreProductPage(string productId)
        {
            if (string.IsNullOrWhiteSpace(productId) || productId.Length != 12) return 0;
            foreach (char c in productId) if (!char.IsLetterOrDigit(c)) return 0;
            return OpenPath("ms-windows-store://pdp/?ProductId=" + productId);
        }

        private static long OpenPath(string target)
        {
            if (!PlatformInfo.IsWindows) return 0;
            IntPtr handle = ShellExecute(IntPtr.Zero, "open", target, null, null, 1);
            return handle.ToInt64();
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr ShellExecute(IntPtr hwnd, string operation, string file, string parameters, string directory, int showCommand);
    }
}
