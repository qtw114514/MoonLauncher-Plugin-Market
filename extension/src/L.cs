using System;
using System.IO;
using System.Reflection;
using MoonLauncher.Core.Json;

namespace MoonLauncher.BedrockExtension
{
    public static class L
    {
        private static readonly object Gate = new object();
        private static JNode _zh;
        private static JNode _en;

        private static JNode Load(string culture)
        {
            Assembly assembly = typeof(L).GetTypeInfo().Assembly;
            using (Stream stream = assembly.GetManifestResourceStream("MoonLauncher.BedrockExtension.Localization.Strings." + culture + ".json"))
            using (StreamReader reader = new StreamReader(stream))
                return JNode.Parse(reader.ReadToEnd());
        }

        public static string Get(string key)
        {
            lock (Gate)
            {
                if (_zh == null) _zh = Load("zh-CN");
                if (_en == null) _en = Load("en-US");
                string culture = MoonLauncher.Core.Localization.L.Culture ?? "zh-CN";
                JNode root = culture.StartsWith("en", StringComparison.OrdinalIgnoreCase) ? _en : _zh;
                JNode node = Find(root, key) ?? Find(_zh, key);
                return node == null ? key : node.AsString();
            }
        }

        private static JNode Find(JNode root, string key)
        {
            if (root == null) return null;
            JNode direct = root[key];
            if (direct != null) return direct;
            JNode current = root;
            foreach (string part in key.Split('.'))
            {
                if (current == null || current.Type != JNodeType.Object) return null;
                current = current[part];
            }
            return current;
        }

        public static class Versions
        {
            public static string BedrockChannelBeta { get { return Get("versions.bedrockChannelBeta"); } }
            public static string BedrockChannelPreview { get { return Get("versions.bedrockChannelPreview"); } }
            public static string BedrockDetectShort { get { return Get("versions.bedrockDetectShort"); } }
            public static string BedrockDirectoryGroupTitle { get { return Get("versions.bedrockDirectoryGroupTitle"); } }
            public static string BedrockDownloadAction { get { return Get("versions.bedrockDownloadAction"); } }
            public static string BedrockDownloadStartedToast { get { return Get("versions.bedrockDownloadStartedToast"); } }
            public static string BedrockErrDependency { get { return Get("versions.bedrockErrDependency"); } }
            public static string BedrockErrDeploy { get { return Get("versions.bedrockErrDeploy"); } }
            public static string BedrockErrDevMode { get { return Get("versions.bedrockErrDevMode"); } }
            public static string BedrockErrFe3 { get { return Get("versions.bedrockErrFe3"); } }
            public static string BedrockErrHash { get { return Get("versions.bedrockErrHash"); } }
            public static string BedrockErrIdentity { get { return Get("versions.bedrockErrIdentity"); } }
            public static string BedrockErrInvalidUpdateId { get { return Get("versions.bedrockErrInvalidUpdateId"); } }
            public static string BedrockErrLaunch { get { return Get("versions.bedrockErrLaunch"); } }
            public static string BedrockErrLoginRequired { get { return Get("versions.bedrockErrLoginRequired"); } }
            public static string BedrockErrNoUrl { get { return Get("versions.bedrockErrNoUrl"); } }
            public static string BedrockErrNotWindows { get { return Get("versions.bedrockErrNotWindows"); } }
            public static string BedrockErrPackage { get { return Get("versions.bedrockErrPackage"); } }
            public static string BedrockGenericErrorFormat { get { return Get("versions.bedrockGenericErrorFormat"); } }
            public static string BedrockImportLocal { get { return Get("versions.bedrockImportLocal"); } }
            public static string BedrockImportShort { get { return Get("versions.bedrockImportShort"); } }
            public static string BedrockInstallGamingServices { get { return Get("versions.bedrockInstallGamingServices"); } }
            public static string BedrockInstallLatestOfficial { get { return Get("versions.bedrockInstallLatestOfficial"); } }
            public static string BedrockInstallOnlyDoneToast { get { return Get("versions.bedrockInstallOnlyDoneToast"); } }
            public static string BedrockInstallTaskFormat { get { return Get("versions.bedrockInstallTaskFormat"); } }
            public static string BedrockKindGdkLabel { get { return Get("versions.bedrockKindGdkLabel"); } }
            public static string BedrockLabel { get { return Get("versions.bedrockLabel"); } }
            public static string BedrockLaunchLocalAction { get { return Get("versions.bedrockLaunchLocalAction"); } }
            public static string BedrockLaunchProfile { get { return Get("versions.bedrockLaunchProfile"); } }
            public static string BedrockLaunchTaskFormat { get { return Get("versions.bedrockLaunchTaskFormat"); } }
            public static string BedrockLoaderGdkOnlyShort { get { return Get("versions.bedrockLoaderGdkOnlyShort"); } }
            public static string BedrockLoaderGroupTitle { get { return Get("versions.bedrockLoaderGroupTitle"); } }
            public static string BedrockLoaderInstallingLevi { get { return Get("versions.bedrockLoaderInstallingLevi"); } }
            public static string BedrockLoaderUnsupportedLeviFormat { get { return Get("versions.bedrockLoaderUnsupportedLeviFormat"); } }
            public static string BedrockLoaderVanilla { get { return Get("versions.bedrockLoaderVanilla"); } }
            public static string BedrockLocalBadge { get { return Get("versions.bedrockLocalBadge"); } }
            public static string BedrockLoggedInFormat { get { return Get("versions.bedrockLoggedInFormat"); } }
            public static string BedrockLoginButton { get { return Get("versions.bedrockLoginButton"); } }
            public static string BedrockLoginHint { get { return Get("versions.bedrockLoginHint"); } }
            public static string BedrockLoginPartialFormat { get { return Get("versions.bedrockLoginPartialFormat"); } }
            public static string BedrockMcpAvailableNo { get { return Get("versions.bedrockMcpAvailableNo"); } }
            public static string BedrockMcpAvailableYes { get { return Get("versions.bedrockMcpAvailableYes"); } }
            public static string BedrockMcpHint { get { return Get("versions.bedrockMcpHint"); } }
            public static string BedrockMcpLauncherAvailable { get { return Get("versions.bedrockMcpLauncherAvailable"); } }
            public static string BedrockNoLocalToLaunch { get { return Get("versions.bedrockNoLocalToLaunch"); } }
            public static string BedrockOpenInstallGuide { get { return Get("versions.bedrockOpenInstallGuide"); } }
            public static string BedrockOpenUpstream { get { return Get("versions.bedrockOpenUpstream"); } }
            public static string BedrockPackageFilter { get { return Get("versions.bedrockPackageFilter"); } }
            public static string BedrockPlatformHint { get { return Get("versions.bedrockPlatformHint"); } }
            public static string BedrockQuickLaunch { get { return Get("versions.bedrockQuickLaunch"); } }
            public static string BedrockRefreshProfiles { get { return Get("versions.bedrockRefreshProfiles"); } }
            public static string BedrockStageDependencies { get { return Get("versions.bedrockStageDependencies"); } }
            public static string BedrockStageLaunch { get { return Get("versions.bedrockStageLaunch"); } }
            public static string BedrockStageRegister { get { return Get("versions.bedrockStageRegister"); } }
            public static string BedrockStageSaves { get { return Get("versions.bedrockStageSaves"); } }
            public static string BedrockStatusActivating { get { return Get("versions.bedrockStatusActivating"); } }
            public static string BedrockStatusCancelled { get { return Get("versions.bedrockStatusCancelled"); } }
            public static string BedrockStatusConflict { get { return Get("versions.bedrockStatusConflict"); } }
            public static string BedrockStatusDownloading { get { return Get("versions.bedrockStatusDownloading"); } }
            public static string BedrockSubtitle { get { return Get("versions.bedrockSubtitle"); } }
            public static string BedrockTitle { get { return Get("versions.bedrockTitle"); } }
            public static string BedrockUnifiedLoginSuccess { get { return Get("versions.bedrockUnifiedLoginSuccess"); } }
            public static string BedrockWaitingLoginFormat { get { return Get("versions.bedrockWaitingLoginFormat"); } }
            public static string Cancel { get { return MoonLauncher.Core.Localization.L.Versions.Cancel; } }
            public static string CountFormat { get { return MoonLauncher.Core.Localization.L.Versions.CountFormat; } }
            public static string FilterAllLabel { get { return MoonLauncher.Core.Localization.L.Versions.FilterAllLabel; } }
            public static string HomeBedrockCurrentLabel { get { return Get("versions.homeBedrockCurrentLabel"); } }
            public static string HomeBedrockEmpty { get { return Get("versions.homeBedrockEmpty"); } }
            public static string HomeBedrockOfficialBadge { get { return Get("versions.homeBedrockOfficialBadge"); } }
            public static string HomeBedrockRefresh { get { return Get("versions.homeBedrockRefresh"); } }
            public static string HomeBedrockStarted { get { return Get("versions.homeBedrockStarted"); } }
            public static string HomeBedrockTab { get { return Get("versions.homeBedrockTab"); } }
            public static string HomeJavaTab { get { return Get("versions.homeJavaTab"); } }
            public static string HomeSwitchListToolTip { get { return Get("versions.homeSwitchListToolTip"); } }
            public static string NoSearchResults { get { return MoonLauncher.Core.Localization.L.Versions.NoSearchResults; } }
            public static string NoSearchResultsHint { get { return MoonLauncher.Core.Localization.L.Versions.NoSearchResultsHint; } }
            public static string OfficialBedrockInstalledFormat { get { return Get("versions.officialBedrockInstalledFormat"); } }
            public static string OfficialBedrockNotInstalled { get { return Get("versions.officialBedrockNotInstalled"); } }
            public static string TypeRelease { get { return MoonLauncher.Core.Localization.L.Versions.TypeRelease; } }
        }

        public static class Ui
        {
            public static string HomeLaunchCancelled { get { return MoonLauncher.Core.Localization.L.Ui.HomeLaunchCancelled; } }
        }

        public static class Plugin
        {
            public static string BedrockSearchHint { get { return Get("plugin.bedrock.searchHint"); } }
            public static string CategoryAddons { get { return Get("plugin.bedrock.categoryAddons"); } }
            public static string CategoryPacks { get { return Get("plugin.bedrock.categoryPacks"); } }
            public static string CategoryShaders { get { return Get("plugin.bedrock.categoryShaders"); } }
            public static string CategoryWorlds { get { return Get("plugin.bedrock.categoryWorlds"); } }
            public static string CommunityLabel { get { return Get("plugin.bedrock.communityLabel"); } }
            public static string CommunitySearchHint { get { return Get("plugin.bedrock.communitySearchHint"); } }
            public static string CommunitySubtitle { get { return Get("plugin.bedrock.communitySubtitle"); } }
            public static string CommunityTitle { get { return Get("plugin.bedrock.communityTitle"); } }
            public static string Download { get { return Get("plugin.bedrock.download"); } }
            public static string DownloadFailedFormat { get { return Get("plugin.bedrock.downloadFailedFormat"); } }
            public static string DownloadedFormat { get { return Get("plugin.bedrock.downloadedFormat"); } }
            public static string DownloadingFormat { get { return Get("plugin.bedrock.downloadingFormat"); } }
            public static string NoFiles { get { return Get("plugin.bedrock.noFiles"); } }
            public static string NoPackageSelected { get { return Get("plugin.bedrock.noPackageSelected"); } }
            public static string OpenFolder { get { return Get("plugin.bedrock.openFolder"); } }
            public static string OpenImports { get { return Get("plugin.bedrock.openImports"); } }
            public static string Refresh { get { return Get("plugin.bedrock.refresh"); } }
            public static string Search { get { return Get("plugin.bedrock.search"); } }
            public static string SectionLabel { get { return Get("plugin.bedrock.sectionLabel"); } }
            public static string SettingsTitle { get { return Get("plugin.bedrock.settingsTitle"); } }
        }
    }
}
