using System;
using System.Collections.Generic;
using System.IO;
using MoonLauncher.ViewModels;
using MoonLauncher.ViewModels.Ui.Plugins;
using MoonLauncher.RustMcExtension.Core;
using MoonLauncher.RustMcExtension.ViewModels;
using MoonLauncher.RustMcExtension.Views;

namespace MoonLauncher.RustMcExtension
{
    public sealed class RustMcExtensionEntry : IInProcessL1Extension
    {
        public const string ExtensionPluginId = "ml-official-rustmc";
        private string _initializedToken;
        private Action _localeHandler;

        public RustMcExtensionEntry()
        {
            DownloadSections = new List<IInProcessL1DownloadSection>();
        }

        public string PluginId { get { return ExtensionPluginId; } }
        public IList<IInProcessL1DownloadSection> DownloadSections { get; private set; }
        public IInProcessL1LaunchMode LaunchMode { get; private set; }

        public void Initialize(IInProcessL1Context context)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            string token = Guid.NewGuid().ToString("N");
            _initializedToken = token;
            string storageRoot = Path.Combine(context.GameRepo.GameDir, "horizon-rustmc");
            var service = new RustMcRuntimeService(storageRoot,
                sessionProvider: RustMcRuntimeService.CreateSessionProvider(context.Accounts, context.Settings),
                downloadSettings: context.Settings);
            var downloadVm = new RustMcDownloadViewModel(context, service);
            var downloadView = new RustMcDownloadView { DataContext = downloadVm };
            var headerSearch = new RustMcHeaderSearchView { DataContext = downloadVm };
            var launchVm = new RustMcLaunchModeViewModel(context, service);
            var homeList = new HomeRustMcListView { DataContext = launchVm };
            launchVm.ListView = homeList;
            LaunchMode = launchVm;

            var sections = new List<IInProcessL1DownloadSection>
            {
                new DownloadSection("rustmc", () => L.Plugin.SectionLabel, () => L.Plugin.SectionTitle, () => L.Plugin.SectionSubtitle, downloadView, headerSearch, () =>
                {
                    if (_initializedToken == token) downloadVm.OnSectionEntered();
                })
            };
            string communityStorage = storageRoot;
            var sharedCatalog = new HorizonCommunityCatalogService(communityStorage, service.GameInstanceDirectory);
            var communityVms = new List<RustMcCommunityViewModel>();
            var communitySections = new List<IInProcessL1DownloadSection>();
            string[] catKeys = { "rustmc-mods", "rustmc-shaders", "rustmc-resourcepacks" };
            string[] catIds = { "mods", "shaders", "resourcepacks" };
            Func<string>[] catLabels = { () => L.Plugin.CatMods, () => L.Plugin.CatShaders, () => L.Plugin.CatPacks };
            Func<string>[] catHints = { () => L.Plugin.CatModsHint, () => L.Plugin.CatShadersHint, () => L.Plugin.CatPacksHint };
            for (int i = 0; i < catKeys.Length; i++)
            {
                var vm = new RustMcCommunityViewModel(context, sharedCatalog, catIds[i], communityStorage);
                communityVms.Add(vm);
                var view = new RustMcCommunityView { DataContext = vm };
                Func<string> label = catLabels[i];
                Func<string> subtitle = catHints[i];
                communitySections.Add(new DownloadSection(catKeys[i], label, label, subtitle, view, null, () =>
                {
                    if (_initializedToken == token) vm.Activate();
                }));
            }
            ((DownloadSection)sections[0]).ResourceSections = communitySections;
            DownloadSections = sections;
            if (_localeHandler != null) MoonLauncher.Core.Localization.L.Changed -= _localeHandler;
            _localeHandler = () =>
            {
                launchVm.RefreshLocalizedState();
                foreach (var cvm in communityVms) cvm.RefreshLocalized();
                foreach (var section in sections) ((DownloadSection)section).RefreshLabels();
                foreach (var section in ((DownloadSection)sections[0]).ResourceSections) ((DownloadSection)section).RefreshLabels();
            };
            MoonLauncher.Core.Localization.L.Changed += _localeHandler;
        }

        private sealed class DownloadSection : ViewModelBase, IInProcessL1DownloadSection
        {
            private readonly Func<string> _label;
            private readonly Func<string> _title;
            private readonly Func<string> _subtitle;
            private readonly object _view;
            private readonly object _headerView;

            public DownloadSection(string key, Func<string> label, Func<string> title, Func<string> subtitle, object view, object headerView, Action activated)
            {
                Key = key;
                _label = label;
                _title = title;
                _subtitle = subtitle;
                _view = view;
                _headerView = headerView;
                ResourceSections = new List<IInProcessL1DownloadSection>();
                Activated = activated;
            }

            public string Key { get; }
            public string Label { get { return _label(); } }
            public string Title { get { return _title(); } }
            public string Subtitle { get { return _subtitle(); } }
            public object View { get { return _view; } }
            public object HeaderView { get { return _headerView; } }
            public IList<IInProcessL1DownloadSection> ResourceSections { get; set; }
            public Action Activated { get; }

            public void RefreshLabels()
            {
                RaisePropertyChanged("Label");
                RaisePropertyChanged("Title");
                RaisePropertyChanged("Subtitle");
            }
        }
    }
}
