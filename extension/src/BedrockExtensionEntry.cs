using System;
using System.Collections.Generic;
using System.IO;
using MoonLauncher.Core.Game.Bedrock;
using MoonLauncher.ViewModels;
using MoonLauncher.ViewModels.Ui.Plugins;
using MoonLauncher.BedrockExtension.ViewModels;
using MoonLauncher.BedrockExtension.Views;

namespace MoonLauncher.BedrockExtension
{
    public sealed class BedrockExtensionEntry : IInProcessL1Extension
    {
        public const string ExtensionPluginId = "ml-official-bedrock";
        private string _initializedToken;
        private Action _localeHandler;

        public BedrockExtensionEntry()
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
            var service = new BedrockRuntimeService(Path.Combine(context.GameRepo.GameDir, "bedrock"));
            var downloadVm = new BedrockDownloadViewModel(context, service);
            downloadVm.ToastRequested += message => context.Notifications.Show(L.Versions.BedrockTitle, message);
            var downloadView = new BedrockDownloadView { DataContext = downloadVm };
            var headerSearch = new BedrockHeaderSearchView { DataContext = downloadVm };
            var launchVm = new BedrockLaunchModeViewModel(context, service);
            var homeList = new HomeBedrockListView { DataContext = launchVm };
            launchVm.ListView = homeList;
            LaunchMode = launchVm;

            var sections = new List<IInProcessL1DownloadSection>
            {
                new DownloadSection("bedrock", () => L.Plugin.SectionLabel, () => L.Versions.BedrockTitle, () => L.Versions.BedrockSubtitle, downloadView, headerSearch, () =>
                {
                    if (_initializedToken == token) downloadVm.OnBedrockSectionEntered();
                })
            };
            string[] communityKeys = { "bedrock-mods", "bedrock-packs", "bedrock-worlds", "bedrock-shaders" };
            Func<string>[] communityLabels = new Func<string>[]
            {
                () => L.Plugin.CategoryAddons, () => L.Plugin.CategoryPacks, () => L.Plugin.CategoryWorlds, () => L.Plugin.CategoryShaders
            };
            var communitySections = new List<IInProcessL1DownloadSection>();
            for (int i = 0; i < communityKeys.Length; i++)
            {
                var communityVm = new BedrockCommunityViewModel(context, i);
                var communityView = new BedrockCommunityView { DataContext = communityVm };
                var communityHeader = new BedrockHeaderSearchView { DataContext = communityVm };
                Func<string> label = communityLabels[i];
                string sectionKey = communityKeys[i];
                communitySections.Add(new DownloadSection(sectionKey, label, label, () => L.Plugin.CommunitySubtitle, communityView, communityHeader, () =>
                {
                    if (_initializedToken == token) communityVm.Activate();
                }));
            }
            ((DownloadSection)sections[0]).ResourceSections = communitySections;
            DownloadSections = sections;
            if (_localeHandler != null) MoonLauncher.Core.Localization.L.Changed -= _localeHandler;
            _localeHandler = () =>
            {
                launchVm.RefreshLocalizedState();
                foreach (var section in sections) ((DownloadSection)section).RefreshLabels();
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
