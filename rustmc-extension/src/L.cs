using System;
using System.IO;
using System.Reflection;
using MoonLauncher.Core.Json;

namespace MoonLauncher.RustMcExtension
{
    public static class L
    {
        private static readonly object Gate = new object();
        private static JNode _zh;
        private static JNode _en;

        private static JNode Load(string culture)
        {
            Assembly assembly = typeof(L).GetTypeInfo().Assembly;
            using (Stream stream = assembly.GetManifestResourceStream("MoonLauncher.RustMcExtension.Localization.Strings." + culture + ".json"))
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

        public static class Plugin
        {
            public static string SectionLabel { get { return Get("section.label"); } }
            public static string SectionTitle { get { return Get("section.title"); } }
            public static string SectionSubtitle { get { return Get("section.subtitle"); } }
            public static string AccountHint { get { return Get("account.hint"); } }
            public static string FilterRelease { get { return Get("filter.release"); } }
            public static string FilterPreview { get { return Get("filter.preview"); } }
            public static string FilterAll { get { return Get("filter.all"); } }
            public static string SearchWatermark { get { return Get("search.watermark"); } }
            public static string EmptyTitle { get { return Get("empty.title"); } }
            public static string EmptyHint { get { return Get("empty.hint"); } }
            public static string Download { get { return Get("action.download"); } }
            public static string Launch { get { return Get("action.launch"); } }
            public static string QuickLaunch { get { return Get("action.quickLaunch"); } }
            public static string Downloading { get { return Get("status.downloading"); } }
            public static string Installing { get { return Get("status.installing"); } }
            public static string LocalBadge { get { return Get("status.localBadge"); } }
            public static string DownloadingFormat { get { return Get("status.downloadingFormat"); } }
            public static string StatusReady { get { return Get("status.ready"); } }
            public static string StatusRefreshing { get { return Get("status.refreshing"); } }
            public static string StatusRefreshFailedFormat { get { return Get("status.refreshFailedFormat"); } }
            public static string CountFormat { get { return Get("count.format"); } }
            public static string OpenFolder { get { return Get("open.folder"); } }
            public static string Refresh { get { return Get("refresh"); } }
            public static string OfficialSite { get { return Get("officialSite"); } }
            public static string ModsCatalog { get { return Get("modsCatalog"); } }
            public static string OfficialDocs { get { return Get("officialDocs"); } }
            public static string Repo { get { return Get("repo"); } }
            public static string CommunityLabel { get { return Get("community.label"); } }
            public static string CommunitySubtitle { get { return Get("community.subtitle"); } }
            public static string CommunityModsHint { get { return Get("community.modsHint"); } }
            public static string CommunitySearchWatermark { get { return Get("community.searchWatermark"); } }
            public static string CommunityLoadingFormat { get { return Get("community.loadingFormat"); } }
            public static string CommunityCountFormat { get { return Get("community.countFormat"); } }
            public static string CommunityCacheLoadedFormat { get { return Get("community.cacheLoadedFormat"); } }
            public static string CommunityLoadFailedFormat { get { return Get("community.loadFailedFormat"); } }
            public static string CommunityNeedClientText { get { return Get("community.needClientText"); } }
            public static string CommunityInstalledText { get { return Get("community.installedText"); } }
            public static string CommunitySavedFormat { get { return Get("community.savedFormat"); } }
            public static string CommunityDownloadFailedFormat { get { return Get("community.downloadFailedFormat"); } }
            public static string CommunityHashMismatchText { get { return Get("community.hashMismatchText"); } }
            public static string CommunityNativeBadge { get { return Get("community.nativeBadge"); } }
            public static string CommunityModBadge { get { return Get("community.modBadge"); } }
            public static string DownloadingShortFormat { get { return Get("status.downloadingShortFormat"); } }
            public static string HomeJavaTab { get { return Get("home.javaTab"); } }
            public static string HomeCurrentLabel { get { return Get("home.currentLabel"); } }
            public static string HomeListTitle { get { return Get("home.listTitle"); } }
            public static string HomeEmpty { get { return Get("home.empty"); } }
            public static string HomeToolTip { get { return Get("home.toolTip"); } }
            public static string HomeLaunchLabel { get { return Get("home.launchLabel"); } }
            public static string SettingsTitle { get { return Get("settings.title"); } }
            public static string SettingsDirectoryTitle { get { return Get("settings.directoryTitle"); } }
            public static string SettingsHint { get { return Get("settings.hint"); } }
            public static string ErrorHash { get { return Get("error.hash"); } }
            public static string ErrorDownloadFormat { get { return Get("error.downloadFormat"); } }
            public static string ErrorLaunchFormat { get { return Get("error.launchFormat"); } }
            public static string ErrorNotWindows { get { return Get("error.notWindows"); } }
            public static string ErrorGenericFormat { get { return Get("error.genericFormat"); } }
            public static string NoLocalToLaunch { get { return Get("toast.noLocalToLaunch"); } }
            public static string DownloadDoneFormat { get { return Get("toast.downloadDoneFormat"); } }
            public static string OfficialTagFormat { get { return Get("subtitle.officialTagFormat"); } }
            public static string ErrorNoJavaAccount { get { return Get("error.noJavaAccount"); } }
            public static string ErrorSessionRejected { get { return Get("error.sessionRejected"); } }
            public static string ErrorPrepareFormat { get { return Get("error.prepareFormat"); } }
            public static string StageSession { get { return Get("stage.session"); } }
            public static string StageEngine { get { return Get("stage.engine"); } }
            public static string StagePrepareFormat { get { return Get("stage.prepareFormat"); } }
            public static string StageVanillaFormat { get { return Get("stage.vanillaFormat"); } }
            public static string StagePrepareProgressFormat { get { return Get("stage.prepareProgressFormat"); } }
            public static string StageLaunchingFormat { get { return Get("stage.launchingFormat"); } }
            public static string StageLaunchBusy { get { return Get("stage.launchBusy"); } }
            public static string LaunchingShort { get { return Get("status.launchingShort"); } }
            public static string LaunchedAutoFormat { get { return Get("launched.autoFormat"); } }
            public static string RowTitleFormat { get { return Get("row.titleFormat"); } }
            public static string DownloadedLabel { get { return Get("action.downloaded"); } }
            public static string CatMods { get { return Get("cat.mods"); } }
            public static string CatShaders { get { return Get("cat.shaders"); } }
            public static string CatPacks { get { return Get("cat.packs"); } }
            public static string CatModsHint { get { return Get("cat.modsHint"); } }
            public static string CatShadersHint { get { return Get("cat.shadersHint"); } }
            public static string CatPacksHint { get { return Get("cat.packsHint"); } }
            public static string ToastModDoneFormat { get { return Get("toast.modInstalledFormat"); } }
            public static string ToastPackDoneFormat { get { return Get("toast.packSavedFormat"); } }
        }
    }
}
