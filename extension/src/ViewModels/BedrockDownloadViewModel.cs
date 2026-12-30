using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MoonLauncher.Abstractions.Ui;
using MoonLauncher.Core.Game.Bedrock;
using MoonLauncher.Core.Game.Bedrock.Auth;
using MoonLauncher.Core.Localization;
using MoonLauncher.Core.Ui.Tasks;
using MoonLauncher.ViewModels;
using System.IO;

namespace MoonLauncher.BedrockExtension.ViewModels
{
    public sealed class BedrockDownloadViewModel : LocalizedViewModelBase
    {
        private readonly ITaskService _tasks;
        private IShellService _bedrockShell;
        private IFilePickerService _bedrockFilePicker;
        private IBedrockRuntimeService _bedrockService;
        private CancellationTokenSource _bedrockOperationCts;
        private CancellationTokenSource _bedrockLoginCts;
        private readonly HashSet<string> _bedrockActiveKeys = new HashSet<string>(StringComparer.Ordinal);
        private List<UnifiedBedrockCatalogItem> _unifiedCatalog = new List<UnifiedBedrockCatalogItem>();
        private IList<BedrockPackageInfo> _localUwp = new List<BedrockPackageInfo>();
        private IList<BedrockGdkPackageInfo> _localGdk = new List<BedrockGdkPackageInfo>();
        private List<BedrockFilterOption> _bedrockFilters = new List<BedrockFilterOption>();
        private List<BedrockFilterOption> _bedrockLoaderFilters = new List<BedrockFilterOption>();
        private BedrockFilterOption _selectedBedrockLoaderFilter;
        private BedrockFilterOption _selectedBedrockFilter;
        private string _bedrockSearch = string.Empty;
        private BedrockUnifiedRowViewModel _selectedBedrockRow;
        private bool _isBedrockBusy;
        private bool _isBedrockLoginBusy;
        private McpProfileInfo _selectedMcpProfile;
        private double _bedrockProgressValue;
        private string _bedrockStatusText = string.Empty;
        private string _bedrockDeviceCodeText = string.Empty;
        private bool _isBedrockDeviceCodeVisible;
        private OfficialBedrockStatus _officialBedrockStatus;
        private bool _officialBedrockStatusLoaded;
        private int _officialPollGeneration;
        private AsyncRelayCommand _openNativeOfficialStoreCommand;
        private AsyncRelayCommand _openGamingServicesStoreCommand;

        public event Action<string> ToastRequested;
        public bool IsBedrockDownload { get { return true; } }
        public string NoSearchResultsText { get { return L.Versions.NoSearchResults; } }
        public string NoSearchResultsHint { get { return L.Versions.NoSearchResultsHint; } }
        public string BedrockPlatformHint { get { return L.Versions.BedrockPlatformHint; } }
        public string BedrockSearchHint { get { return L.Plugin.BedrockSearchHint; } }
        public string DownloadSearchHint { get { return MoonLauncher.Core.Localization.L.Versions.SearchHint; } }
        public string BedrockTitle { get { return L.Versions.BedrockTitle; } }
        public ObservableCollection<BedrockUnifiedRowViewModel> BedrockRows { get; } = new ObservableCollection<BedrockUnifiedRowViewModel>();

        public AsyncRelayCommand DownloadBedrockRowCommand { get; private set; }
        public AsyncRelayCommand ImportBedrockPackageCommand { get; private set; }
        public AsyncRelayCommand BedrockLoginCommand { get; private set; }
        public RelayCommand CancelBedrockOperationCommand { get; private set; }
        public AsyncRelayCommand QuickLaunchBedrockCommand { get; private set; }

        public bool IsBedrockWindowsPanel { get { return _bedrockService != null && _bedrockService.PlatformKind == BedrockPlatformKind.Windows; } }
        public bool IsBedrockMcpPanel { get { return _bedrockService != null && _bedrockService.PlatformKind == BedrockPlatformKind.Mcpelauncher; } }
        public bool IsBedrockUnsupportedPanel { get { return !IsBedrockWindowsPanel && !IsBedrockMcpPanel; } }
        public bool HasBedrockRows { get { return BedrockRows.Count > 0; } }
        public bool IsBedrockEmpty { get { return IsBedrockWindowsPanel && BedrockRows.Count == 0; } }
        public string BedrockCountText { get { return string.Format(CultureInfo.CurrentCulture, L.Versions.CountFormat, BedrockRows.Count); } }
        public IList<BedrockFilterOption> BedrockTypeFilters { get { return _bedrockFilters; } }
        public IList<BedrockFilterOption> BedrockLoaderFilters { get { return _bedrockLoaderFilters; } }

        public BedrockFilterOption SelectedBedrockLoaderFilter
        {
            get { return _selectedBedrockLoaderFilter; }
            set
            {
                if (_selectedBedrockLoaderFilter == value) return;
                foreach (BedrockFilterOption f in _bedrockLoaderFilters) f.IsSelected = ReferenceEquals(f, value);
                _selectedBedrockLoaderFilter = value;
                RaisePropertyChanged("SelectedBedrockLoaderFilter");
                RebuildUnifiedRows();
            }
        }

        public BedrockFilterOption SelectedBedrockTypeFilter
        {
            get { return _selectedBedrockFilter; }
            set
            {
                if (_selectedBedrockFilter == value) return;
                foreach (BedrockFilterOption f in _bedrockFilters) f.IsSelected = ReferenceEquals(f, value);
                _selectedBedrockFilter = value;
                RaisePropertyChanged("SelectedBedrockTypeFilter");
                RebuildUnifiedRows();
            }
        }

        public string BedrockSearchText
        {
            get { return _bedrockSearch; }
            set
            {
                value = value ?? string.Empty;
                if (_bedrockSearch == value) return;
                _bedrockSearch = value;
                RaisePropertyChanged("BedrockSearchText");
                RaisePropertyChanged("HeaderSearchText");
                RebuildUnifiedRows();
            }
        }

        public string HeaderSearchText
        {
            get { return BedrockSearchText; }
            set { BedrockSearchText = value; }
        }

        public string HeaderSearchWatermark { get { return DownloadSearchHint; } }

        public BedrockUnifiedRowViewModel SelectedBedrockRow
        {
            get { return _selectedBedrockRow; }
            set { if (!ReferenceEquals(_selectedBedrockRow, value)) { _selectedBedrockRow = value; RaisePropertyChanged("SelectedBedrockRow"); } }
        }

        public bool IsBedrockBusy
        {
            get { return _isBedrockBusy; }
            private set
            {
                if (_isBedrockBusy == value) return;
                _isBedrockBusy = value;
                RaisePropertyChanged("IsBedrockBusy");
                RaisePropertyChanged("IsBedrockTaskBusy");
                RaiseBedrockCommands();
            }
        }

        public bool IsBedrockTaskBusy { get { return IsBedrockBusy || _bedrockActiveKeys.Count > 0; } }

        public double BedrockProgressValue
        {
            get { return _bedrockProgressValue; }
            private set
            {
                if (Math.Abs(_bedrockProgressValue - value) < 0.05) return;
                _bedrockProgressValue = value;
                RaisePropertyChanged("BedrockProgressValue");
            }
        }

        public string BedrockStatusText
        {
            get { return string.IsNullOrEmpty(_bedrockStatusText) ? L.Versions.BedrockLoginHint : _bedrockStatusText; }
            private set { _bedrockStatusText = value ?? string.Empty; RaisePropertyChanged("BedrockStatusText"); }
        }

        public string BedrockDeviceCodeText
        {
            get { return _bedrockDeviceCodeText; }
            private set { _bedrockDeviceCodeText = value ?? string.Empty; RaisePropertyChanged("BedrockDeviceCodeText"); }
        }

        public bool IsBedrockDeviceCodeVisible
        {
            get { return _isBedrockDeviceCodeVisible; }
            private set { _isBedrockDeviceCodeVisible = value; RaisePropertyChanged("IsBedrockDeviceCodeVisible"); }
        }

        public bool IsBedrockLoginBusy
        {
            get { return _isBedrockLoginBusy; }
            private set { _isBedrockLoginBusy = value; RaisePropertyChanged("IsBedrockLoginBusy"); BedrockLoginCommand?.RaiseCanExecuteChanged(); CancelBedrockOperationCommand?.RaiseCanExecuteChanged(); }
        }

        public string BedrockAccountStatusText
        {
            get
            {
                var status = GetSessionStatus();
                return status != null && status.HasSession
                    ? string.Format(CultureInfo.CurrentCulture, L.Versions.BedrockLoggedInFormat, status.Gamertag)
                    : L.Versions.BedrockLoginHint;
            }
        }

        public string BedrockLoginButtonText { get { return IsBedrockLoginBusy ? L.Versions.BedrockStatusDownloading : L.Versions.BedrockLoginButton; } }
        public string BedrockDownloadActionText { get { return L.Versions.BedrockDownloadAction; } }
        public string BedrockImportShortText { get { return L.Versions.BedrockImportShort; } }
        public string QuickLaunchBedrockText { get { return L.Versions.BedrockQuickLaunch; } }

        public string OfficialStoreBannerText
        {
            get
            {
                if (_officialBedrockStatus != null && _officialBedrockStatus.HasOfficialStoreVersion)
                {
                    return string.Format(CultureInfo.CurrentCulture, L.Versions.OfficialBedrockInstalledFormat, _officialBedrockStatus.Version);
                }
                return L.Versions.OfficialBedrockNotInstalled;
            }
        }

        public bool IsGamingServicesMissing { get { return _officialBedrockStatusLoaded && _officialBedrockStatus != null && !_officialBedrockStatus.GamingServicesInstalled; } }
        public string InstallGamingServicesText { get { return L.Versions.BedrockInstallGamingServices; } }
        public string DetectOfficialShortText { get { return L.Versions.BedrockDetectShort; } }
        public string InstallLatestOfficialText { get { return L.Versions.BedrockInstallLatestOfficial; } }
        public string ImportBedrockLocalText { get { return L.Versions.BedrockImportLocal; } }
        public string CancelBedrockText { get { return L.Versions.Cancel; } }

        public McpProfileInfo SelectedMcpProfile
        {
            get { return _selectedMcpProfile; }
            set { if (ReferenceEquals(_selectedMcpProfile, value)) return; _selectedMcpProfile = value; RaisePropertyChanged("SelectedMcpProfile"); }
        }
        public ObservableCollection<McpProfileInfo> McpLauncherProfiles { get; } = new ObservableCollection<McpProfileInfo>();
        public string McpLauncherStatusText { get { return string.Format(CultureInfo.CurrentCulture, L.Versions.BedrockMcpLauncherAvailable, McpLauncherProfiles.Count > 0 ? L.Versions.BedrockMcpAvailableYes : L.Versions.BedrockMcpAvailableNo); } }
        public string McpBedrockHintText { get { return L.Versions.BedrockMcpHint; } }
        public string OpenMcpInstallGuideText { get { return L.Versions.BedrockOpenInstallGuide; } }
        public string OpenMcpLauncherText { get { return L.Versions.BedrockOpenUpstream; } }
        public string RefreshMcpProfilesText { get { return L.Versions.BedrockRefreshProfiles; } }
        public string LaunchMcpProfileText { get { return L.Versions.BedrockLaunchProfile; } }
        public RelayCommand OpenMcpInstallGuideCommand { get; private set; }
        public AsyncRelayCommand OpenMcpLauncherCommand { get; private set; }
        public RelayCommand RefreshMcpProfilesCommand { get; private set; }
        public AsyncRelayCommand LaunchMcpProfileItemCommand { get; private set; }

        public AsyncRelayCommand OpenNativeOfficialStoreCommand
        {
            get
            {
                if (_openNativeOfficialStoreCommand == null) _openNativeOfficialStoreCommand = new AsyncRelayCommand(() => OpenNativeStoreAndWatchAsync(false), () => _bedrockService != null);
                return _openNativeOfficialStoreCommand;
            }
        }

        public AsyncRelayCommand OpenGamingServicesStoreCommand
        {
            get
            {
                if (_openGamingServicesStoreCommand == null) _openGamingServicesStoreCommand = new AsyncRelayCommand(() => OpenNativeStoreAndWatchAsync(true), () => _bedrockService != null);
                return _openGamingServicesStoreCommand;
            }
        }

        public RelayCommand RefreshOfficialStoreCommand { get; private set; }

        public sealed class BedrockUnifiedRowViewModel
        {
            public BedrockUnifiedRowViewModel(UnifiedBedrockCatalogItem item)
            {
                Item = item;
                Version = item.Version;
                Channel = string.IsNullOrEmpty(item.Channel) ? "release" : item.Channel;
                PackageKind = item.PackageKind == "GDK" ? "GDK" : "UWP";
                IconAsset = Channel == "preview" ? "command_block.png" : Channel == "beta" ? "cobblestone.png" : "grass.png";
            }

            public UnifiedBedrockCatalogItem Item { get; private set; }
            public string Version { get; private set; }
            public string Channel { get; private set; }
            public string PackageKind { get; private set; }
            public string IconAsset { get; private set; }
            public BedrockPackageInfo LocalUwp { get; set; }
            public BedrockGdkPackageInfo LocalGdk { get; set; }
            public string SelectedLoaderMode { get; set; } = "bloader";
            public bool IsLocal => LocalUwp != null || LocalGdk != null;
            public bool ActionEnabled => IsLocal || SelectedLoaderMode == "vanilla" || PackageKind == "GDK";
            public string ActionText => IsLocal ? L.Versions.BedrockLaunchLocalAction : (ActionEnabled ? L.Versions.BedrockDownloadAction : L.Versions.BedrockLoaderGdkOnlyShort);
            private static string LoaderLabel(string kind) { return kind == "levilamina" ? "LeviLamina" : kind == "bloader" ? "BLoader" : L.Versions.BedrockLoaderVanilla; }
            public string SubtitleText
            {
                get
                {
                    string channel = Channel == "beta" ? L.Versions.BedrockChannelBeta : Channel == "preview" ? L.Versions.BedrockChannelPreview : L.Versions.TypeRelease;
                    string kind = PackageKind == "GDK" ? L.Versions.BedrockKindGdkLabel : "UWP";
                    string date = string.IsNullOrEmpty(Item.Date) ? string.Empty : " · " + Item.Date;
                    string loaderKind = IsLocal ? (LocalGdk != null ? (string.IsNullOrWhiteSpace(LocalGdk.LoaderKind) ? "bloader" : LocalGdk.LoaderKind) : "vanilla") : SelectedLoaderMode;
                    return channel + " · " + kind + date + " · " + LoaderLabel(loaderKind) + (IsLocal ? " · " + L.Versions.BedrockLocalBadge : string.Empty);
                }
            }
            public string Key => PackageKind + ":" + Channel + ":" + Version + ":" + Item.Architecture;
        }

        public BedrockDownloadViewModel(MoonLauncher.ViewModels.Ui.Plugins.IInProcessL1Context context, IBedrockRuntimeService service = null)
            : base(context.Dispatcher)
        {
            _tasks = context.Tasks;
            _bedrockShell = context.Shell;
            _bedrockFilePicker = context.FilePicker;
            _bedrockService = service ?? new BedrockRuntimeService(Path.Combine(context.GameRepo.GameDir, "bedrock"));
            InitializeBedrockRuntime(_bedrockShell, _bedrockFilePicker, _bedrockService);
        }

        protected override void RefreshLocalized() { RefreshBedrockLocalized(); }

        private void InitializeBedrockRuntime(IShellService shell, IFilePickerService filePicker, IBedrockRuntimeService service)
        {
            _bedrockShell = shell;
            _bedrockFilePicker = filePicker;
            _bedrockService = service;
            BuildBedrockFilters("release");
            BuildBedrockLoaderFilters("bloader");

            DownloadBedrockRowCommand = new AsyncRelayCommand(p => StartUnifiedRowTaskAsync(p as BedrockUnifiedRowViewModel), p => p is BedrockUnifiedRowViewModel r && IsBedrockWindowsPanel && r.ActionEnabled);
            QuickLaunchBedrockCommand = new AsyncRelayCommand(LaunchQuickBedrockUnifiedAsync, () => IsBedrockWindowsPanel);
            ImportBedrockPackageCommand = new AsyncRelayCommand(ImportLocalUwpAsync, () => !IsBedrockBusy && IsBedrockWindowsPanel && _bedrockFilePicker != null);
            BedrockLoginCommand = new AsyncRelayCommand(LoginUnifiedBedrockAsync, () => !IsBedrockLoginBusy && IsBedrockWindowsPanel && _bedrockService != null && _bedrockService.Sessions != null);
            CancelBedrockOperationCommand = new RelayCommand(() => { _bedrockLoginCts?.Cancel(); _bedrockOperationCts?.Cancel(); }, () => IsBedrockLoginBusy || IsBedrockBusy);
            OpenMcpInstallGuideCommand = new RelayCommand(() => { if (_bedrockShell != null && _bedrockService != null) _bedrockShell.OpenUrl(_bedrockService.McpInstallGuideUrl); }, null);
            OpenMcpLauncherCommand = new AsyncRelayCommand(async () => { if (_bedrockService != null) await _bedrockService.OpenMcpLauncherAsync(CancellationToken.None); }, () => _bedrockService != null);
            RefreshMcpProfilesCommand = new RelayCommand(() => RefreshMcpProfilesUnified(), null);
            LaunchMcpProfileItemCommand = new AsyncRelayCommand(p =>
            {
                if (_bedrockService == null || !(p is McpProfileInfo)) return Task.CompletedTask;
                return _bedrockService.LaunchMcpProfileAsync(((McpProfileInfo)p).Name, CancellationToken.None);
            }, p => p is McpProfileInfo && _bedrockService != null);
            RefreshOfficialStoreCommand = new RelayCommand(() => { var ignored = RefreshOfficialStatusSafeAsync(); }, () => _bedrockService != null);

            SeedInitialCatalog();
            RebuildUnifiedRows();
            RefreshAccountProperties();
            RaisePropertyChanged("IsBedrockWindowsPanel");
            RaisePropertyChanged("IsBedrockMcpPanel");
            RaisePropertyChanged("IsBedrockUnsupportedPanel");
        }

        private void SeedInitialCatalog()
        {
            _unifiedCatalog.Clear();
            if (_bedrockService == null) return;
            var cached = _bedrockService.GetCachedUnifiedCatalog();
            if (cached != null && cached.Count > 0) { _unifiedCatalog.AddRange(cached); return; }
            foreach (BedrockCatalogEntry e in _bedrockService.GetCatalog()) _unifiedCatalog.Add(new UnifiedBedrockCatalogItem { Version = e.Version, Channel = e.Channel, PackageKind = "UWP", UpdateId = e.UpdateId, RevisionNumber = e.RevisionNumber });
        }

        private void BuildBedrockFilters(string preserveValue)
        {
            string value = preserveValue ?? _selectedBedrockFilter?.Value ?? "release";
            _bedrockFilters = new List<BedrockFilterOption>
            {
                new BedrockFilterOption("release", () => L.Versions.TypeRelease),
                new BedrockFilterOption("preview", () => L.Versions.BedrockChannelPreview),
                new BedrockFilterOption("beta", () => L.Versions.BedrockChannelBeta),
                new BedrockFilterOption("all", () => L.Versions.FilterAllLabel),
            };
            _selectedBedrockFilter = _bedrockFilters.FirstOrDefault(f => f.Value == value) ?? _bedrockFilters[0];
            foreach (BedrockFilterOption f in _bedrockFilters) f.IsSelected = ReferenceEquals(f, _selectedBedrockFilter);
            RaisePropertyChanged("BedrockTypeFilters");
            RaisePropertyChanged("SelectedBedrockTypeFilter");
        }

        private void BuildBedrockLoaderFilters(string preserveValue)
        {
            string value = preserveValue ?? _selectedBedrockLoaderFilter?.Value ?? "bloader";
            _bedrockLoaderFilters = new List<BedrockFilterOption>
            {
                new BedrockFilterOption("vanilla", () => L.Versions.BedrockLoaderVanilla),
                new BedrockFilterOption("bloader", () => "BLoader"),
                new BedrockFilterOption("levilamina", () => "LeviLamina"),
            };
            _selectedBedrockLoaderFilter = _bedrockLoaderFilters.FirstOrDefault(f => f.Value == value) ?? _bedrockLoaderFilters[1];
            foreach (BedrockFilterOption f in _bedrockLoaderFilters) f.IsSelected = ReferenceEquals(f, _selectedBedrockLoaderFilter);
            RaisePropertyChanged("BedrockLoaderFilters");
            RaisePropertyChanged("SelectedBedrockLoaderFilter");
        }

        private void RefreshUnifiedLocalLists()
        {
            if (_bedrockService == null) return;
            try { _localUwp = _bedrockService.GetInstalledPackages() ?? new List<BedrockPackageInfo>(); } catch (Exception) { _localUwp = new List<BedrockPackageInfo>(); }
            try { _localGdk = _bedrockService.GetInstalledGdkPackages() ?? new List<BedrockGdkPackageInfo>(); } catch (Exception) { _localGdk = new List<BedrockGdkPackageInfo>(); }
        }

        private void RebuildUnifiedRows()
        {
            RefreshUnifiedLocalLists();
            string filter = _selectedBedrockFilter?.Value ?? "release";
            string query = (_bedrockSearch ?? string.Empty).Trim();
            string selectedKey = _selectedBedrockRow?.Key;
            BedrockRows.Clear();
            var usedLocalUwp = new HashSet<BedrockPackageInfo>();
            var usedLocalGdk = new HashSet<BedrockGdkPackageInfo>();

            foreach (UnifiedBedrockCatalogItem item in _unifiedCatalog)
            {
                string kind = item.PackageKind == "GDK" ? "GDK" : "UWP";
                string channel = string.IsNullOrEmpty(item.Channel) ? "release" : item.Channel;
                if (filter != "all" && channel != filter) continue;
                if (kind == "GDK" && string.IsNullOrWhiteSpace(item.DownloadUrl)) continue;
                if (kind == "UWP" && (channel != "release" || string.IsNullOrWhiteSpace(item.UpdateId))) continue;
                if (!MatchesUnifiedQuery(item, query)) continue;

                BedrockPackageInfo localUwp = null;
                BedrockGdkPackageInfo localGdk = null;
                if (kind == "GDK")
                {
                    localGdk = _localGdk.FirstOrDefault(g => string.Equals(g.Version, item.Version, StringComparison.OrdinalIgnoreCase) && string.Equals(string.IsNullOrEmpty(g.Channel) ? "release" : g.Channel, channel, StringComparison.OrdinalIgnoreCase));
                    if (localGdk != null) usedLocalGdk.Add(localGdk);
                }
                else
                {
                    localUwp = FindLocalUwpFor(item.Version, item.UpdateId);
                    if (localUwp != null) usedLocalUwp.Add(localUwp);
                }

                BedrockRows.Add(new BedrockUnifiedRowViewModel(item) { LocalUwp = localUwp, LocalGdk = localGdk });
            }

            foreach (BedrockGdkPackageInfo g in _localGdk)
            {
                if (usedLocalGdk.Contains(g)) continue;
                string channel = string.IsNullOrEmpty(g.Channel) ? "release" : g.Channel;
                if (filter != "all" && channel != filter) continue;
                if (!MatchesUnifiedQueryText(g.Version, g.Version, query)) continue;
                var item = new UnifiedBedrockCatalogItem { Version = g.Version, Channel = channel, PackageKind = "GDK" };
                BedrockRows.Add(new BedrockUnifiedRowViewModel(item) { LocalGdk = g });
            }

            foreach (BedrockPackageInfo p in _localUwp)
            {
                if (usedLocalUwp.Contains(p)) continue;
                if (filter != "all" && filter != "release") continue;
                if (!MatchesUnifiedQueryText(p.Version, p.Version, query)) continue;
                var item = new UnifiedBedrockCatalogItem { Version = p.Version, Channel = "release", PackageKind = "UWP" };
                BedrockRows.Add(new BedrockUnifiedRowViewModel(item) { LocalUwp = p });
            }

            foreach (BedrockUnifiedRowViewModel r in BedrockRows) r.SelectedLoaderMode = _selectedBedrockLoaderFilter?.Value ?? "bloader";
            SelectedBedrockRow = selectedKey != null ? BedrockRows.FirstOrDefault(r => r.Key == selectedKey) : null;
            RaisePropertyChanged("HasBedrockRows");
            RaisePropertyChanged("IsBedrockEmpty");
            RaisePropertyChanged("BedrockCountText");
        }

        private static bool MatchesUnifiedQuery(UnifiedBedrockCatalogItem item, string query)
        {
            return MatchesUnifiedQueryText(item.Version, item.PackageVersion, query);
        }

        private static bool MatchesUnifiedQueryText(string version, string alt, string query)
        {
            return string.IsNullOrEmpty(query) || ((version ?? string.Empty).IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0) || ((alt ?? string.Empty).IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private BedrockPackageInfo FindLocalUwpFor(string version, string updateId)
        {
            string suffix = !string.IsNullOrWhiteSpace(updateId) && updateId.Length >= 8 ? "-" + updateId.Substring(0, 8) : null;
            return _localUwp.FirstOrDefault(p =>
            {
                if (suffix != null && !string.IsNullOrEmpty(p.DirectoryPath) && System.IO.Path.GetFileName(p.DirectoryPath.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar)).EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return true;
                return string.Equals(p.Version, version, StringComparison.OrdinalIgnoreCase);
            });
        }

        public void OnBedrockSectionEntered()
        {
            RebuildUnifiedRows();
            RefreshMcpProfilesUnified();
            RefreshAccountProperties();
            var ignoredCatalog = LoadLiveCatalogAsync();
            var ignoredOfficial = RefreshOfficialStatusSafeAsync();
            var ignoredJavaSync = AutoSyncJavaToBedrockAsync();
        }

        private async Task AutoSyncJavaToBedrockAsync()
        {
            if (_bedrockService == null || _bedrockService.Sessions == null) return;
            try
            {
                bool synced = await _bedrockService.Sessions.TrySyncFromJavaAccountAsync(CancellationToken.None).ConfigureAwait(false);
                if (synced) RunOnUi(() => RefreshAccountProperties());
            }
            catch (Exception ex) { MoonLauncher.Core.Logging.Log.Warn("bedrock silent sync from Java failed: " + ex.Message); }
        }

        private async Task LoadLiveCatalogAsync()
        {
            if (_bedrockService == null || !IsBedrockWindowsPanel) return;
            try
            {
                IList<UnifiedBedrockCatalogItem> fresh = await _bedrockService.RefreshUnifiedCatalogAsync(CancellationToken.None).ConfigureAwait(true);
                if (fresh != null && fresh.Count > 0) { _unifiedCatalog = fresh.ToList(); RebuildUnifiedRows(); }
            }
            catch (Exception ex) { MoonLauncher.Core.Logging.Log.Warn("bedrock catalog refresh failed: " + ex.Message); }
        }

        private Task StartUnifiedRowTaskAsync(BedrockUnifiedRowViewModel row)
        {
            if (row == null || _bedrockService == null) return Task.CompletedTask;
            string key = row.Key;
            if (!_bedrockActiveKeys.Add(key)) return Task.CompletedTask;
            RaisePropertyChanged("IsBedrockTaskBusy");
            return RunUnifiedRowPipelineAsync(row);
        }

        private async Task RunUnifiedRowPipelineAsync(BedrockUnifiedRowViewModel row)
        {
            string versionLabel = row.Version;
            string key = row.Key;
            bool launchOnly = row.IsLocal;
            string title = launchOnly ? string.Format(CultureInfo.CurrentCulture, L.Versions.BedrockLaunchTaskFormat, versionLabel) : string.Format(CultureInfo.CurrentCulture, L.Versions.BedrockInstallTaskFormat, versionLabel);
            string initial = launchOnly ? string.Format(CultureInfo.CurrentCulture, L.Versions.BedrockStatusActivating, versionLabel) : string.Format(CultureInfo.CurrentCulture, L.Versions.BedrockDownloadStartedToast, versionLabel);
            RunOnUi(() => { BedrockProgressValue = 0; BedrockStatusText = initial; ToastRequested?.Invoke(initial); });

            Func<CancellationToken, Action<double, string>, Task> work = (ct, report) => ExecuteUnifiedRowWorkAsync(row, ct, report);
            if (_tasks != null)
            {
                try
                {
                    _tasks.Start(title, async context =>
                    {
                        try { await work(context.CancellationToken, (p, s) => { context.ReportProgress(p, 0, s); RunOnUi(() => BedrockProgressValue = p); }).ConfigureAwait(false); }
                        catch (OperationCanceledException)
                        {
                            RunOnUi(() => { BedrockStatusText = L.Versions.BedrockStatusCancelled; });
                            throw;
                        }
                        catch (Exception ex)
                        {
                            string message = FormatBedrockError(ex);
                            RunOnUi(() => { BedrockStatusText = message; ToastRequested?.Invoke(message); });
                            throw new InvalidOperationException(message, ex);
                        }
                        finally
                        {
                            RunOnUi(() => { _bedrockActiveKeys.Remove(key); RaisePropertyChanged("IsBedrockTaskBusy"); RaiseBedrockCommands(); RebuildUnifiedRows(); });
                        }
                    }, L.Versions.BedrockStatusDownloading, false);
                    return;
                }
                catch (Exception ex) { RunOnUi(() => { BedrockStatusText = FormatBedrockError(ex); ToastRequested?.Invoke(BedrockStatusText); }); }
            }

            var cts = new CancellationTokenSource();
            _bedrockOperationCts = cts;
            IsBedrockBusy = true;
            try
            {
                await work(cts.Token, (p, s) => RunOnUi(() => { BedrockProgressValue = p; if (!string.IsNullOrWhiteSpace(s)) BedrockStatusText = s; })).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                RunOnUi(() => { BedrockStatusText = L.Versions.BedrockStatusCancelled; ToastRequested?.Invoke(BedrockStatusText); });
            }
            catch (Exception ex)
            {
                string message = FormatBedrockError(ex);
                RunOnUi(() => { BedrockStatusText = message; ToastRequested?.Invoke(message); });
            }
            finally
            {
                RunOnUi(() =>
                {
                    IsBedrockBusy = false;
                    _bedrockActiveKeys.Remove(key);
                    RaisePropertyChanged("IsBedrockTaskBusy");
                    RebuildUnifiedRows();
                    if (ReferenceEquals(_bedrockOperationCts, cts)) _bedrockOperationCts = null;
                    cts.Dispose();
                });
            }
        }

        private async Task ExecuteUnifiedRowWorkAsync(BedrockUnifiedRowViewModel row, CancellationToken ct, Action<double, string> report)
        {
            if (row.IsLocal)
            {
                BedrockPackageInfo localTarget = row.LocalUwp ?? new BedrockPackageInfo
                {
                    IsGdkPackage = true,
                    Version = row.LocalGdk.Version,
                    Channel = row.LocalGdk.Channel,
                    DirectoryPath = row.LocalGdk.DirectoryPath,
                    ExecutablePath = row.LocalGdk.ExecutablePath,
                };
                IProgress<string> localStages = new InlineProgress<string>(s => report(MapUnifiedStage(s, 5, 93), FormatUnifiedStage(s)));
                bool ok = await _bedrockService.LaunchLocalPackageWithSessionAsync(localTarget, false, ct, localStages).ConfigureAwait(false);
                if (!ok) throw new BedrockException(BedrockErrorCode.LaunchFailed, "Launch failed");

                RunOnUi(() =>
                {
                    BedrockProgressValue = 100;
                    string msg = string.Format(CultureInfo.CurrentCulture, L.Versions.HomeBedrockStarted, row.Version);
                    BedrockStatusText = msg;
                    ToastRequested?.Invoke(msg);
                });
                return;
            }

            if (row.PackageKind == "GDK")
            {
                string loaderMode = _selectedBedrockLoaderFilter?.Value ?? "bloader";
                if (loaderMode == "levilamina")
                {
                    string supportedLevi = await _bedrockService.ResolveLeviVersionAsync(row.Version, ct).ConfigureAwait(false);
                    if (string.IsNullOrWhiteSpace(supportedLevi)) throw new InvalidOperationException(string.Format(CultureInfo.CurrentCulture, L.Versions.BedrockLoaderUnsupportedLeviFormat, row.Version, "26.40 / 26.51 / 26.60"));
                }

                report(0, L.Versions.BedrockStatusDownloading);
                double startPct = loaderMode == "levilamina" ? 55.0 : 96.0;
                IProgress<double> gdkProgress = new InlineProgress<double>(p => report(p * (startPct / 100.0), p < 35 ? L.Versions.BedrockStatusDownloading : L.Versions.BedrockStageRegister));
                BedrockGdkPackageInfo info = await _bedrockService.DownloadAndExtractGdkAsync(row.Item, gdkProgress, ct).ConfigureAwait(false);
                var localPkg = new BedrockPackageInfo { IsGdkPackage = true, Version = row.Version, Channel = row.Channel, DirectoryPath = info.DirectoryPath, ExecutablePath = info.ExecutablePath };
                string loaderText = loaderMode == "levilamina" ? L.Versions.BedrockLoaderInstallingLevi : L.Versions.BedrockStageRegister;
                IProgress<double> loaderProgress = new InlineProgress<double>(p => report(startPct + p * (100.0 - startPct) / 100.0, loaderText));
                await _bedrockService.InstallLocalGdkLoaderAsync(localPkg, loaderMode, loaderProgress, ct).ConfigureAwait(false);
            }
            else
            {
                await EnsureDeveloperModeAsync(ct).ConfigureAwait(false);
                IProgress<double> uwpProgress = new InlineProgress<double>(p => report(p * 0.65, L.Versions.BedrockStatusDownloading));
                BedrockPackageInfo downloaded = await _bedrockService.DownloadPackageAsync(new BedrockCatalogEntry(row.Item.Version, "release", row.Item.UpdateId, Math.Max(1, row.Item.RevisionNumber)), uwpProgress, ct).ConfigureAwait(false);
                IProgress<string> stages = new InlineProgress<string>(s => report(65 + MapUnifiedStage(s, 0, 32), FormatUnifiedStage(s)));
                await _bedrockService.ActivatePackageAsync(downloaded, false, Array.Empty<string>(), stages, ct, false).ConfigureAwait(false);
            }

            RunOnUi(() =>
            {
                BedrockProgressValue = 100;
                string msg = string.Format(CultureInfo.CurrentCulture, L.Versions.BedrockInstallOnlyDoneToast, row.Version);
                BedrockStatusText = msg;
                ToastRequested?.Invoke(msg);
                RefreshUnifiedLocalLists();
                RebuildUnifiedRows();
            });
        }

        private async Task EnsureDeveloperModeAsync(CancellationToken ct)
        {
            bool enabled = await _bedrockService.IsDeveloperModeEnabledAsync(ct).ConfigureAwait(false);
            if (!enabled) await _bedrockService.EnableDeveloperModeAsync(ct).ConfigureAwait(false);
            enabled = await _bedrockService.IsDeveloperModeEnabledAsync(ct).ConfigureAwait(false);
            RunOnUi(() => RaisePropertyChanged("IsBedrockWindowsPanel"));
            if (!enabled) throw new BedrockException(BedrockErrorCode.DeveloperModeRequired);
        }

        private async Task LaunchQuickBedrockUnifiedAsync()
        {
            if (_bedrockService == null) return;
            BedrockUnifiedRowViewModel row = SelectedBedrockRow != null && SelectedBedrockRow.IsLocal ? SelectedBedrockRow : BedrockRows.FirstOrDefault(r => r.IsLocal);
            if (row != null) { await StartUnifiedRowTaskAsync(row).ConfigureAwait(true); return; }
            BedrockStatusText = L.Versions.BedrockNoLocalToLaunch;
            ToastRequested?.Invoke(BedrockStatusText);
        }

        private async Task LoginUnifiedBedrockAsync()
        {
            if (_bedrockService == null || _bedrockService.Sessions == null) return;
            IsBedrockLoginBusy = true;
            RaisePropertyChanged("BedrockLoginButtonText");
            _bedrockLoginCts = new CancellationTokenSource();
            try
            {
                bool javaSynced = await _bedrockService.Sessions.TrySyncFromJavaAccountAsync(_bedrockLoginCts.Token).ConfigureAwait(true);
                if (javaSynced)
                {
                    string syncedTag = GetSessionStatus()?.Gamertag ?? string.Empty;
                    RunOnUi(() =>
                    {
                        RefreshAccountProperties();
                        BedrockStatusText = string.Format(CultureInfo.CurrentCulture, L.Versions.BedrockUnifiedLoginSuccess, syncedTag);
                        ToastRequested?.Invoke(BedrockStatusText);
                    });
                    return;
                }

                IProgress<double> progress = new InlineProgress<double>(p => RunOnUi(() => BedrockProgressValue = p));
                BedrockUnifiedLoginOutcome outcome = await _bedrockService.Sessions.LoginAsync(prompt =>
                {
                    RunOnUi(() =>
                    {
                        BedrockDeviceCodeText = prompt.UserCode;
                        IsBedrockDeviceCodeVisible = true;
                        BedrockStatusText = string.Format(CultureInfo.CurrentCulture, L.Versions.BedrockWaitingLoginFormat, prompt.UserCode);
                    });
                    if (_bedrockShell != null) RunOnUi(() => _bedrockShell.OpenUrl(prompt.VerificationUri));
                    return Task.CompletedTask;
                }, progress, _bedrockLoginCts.Token).ConfigureAwait(true);

                RunOnUi(() =>
                {
                    IsBedrockDeviceCodeVisible = false;
                    RefreshAccountProperties();
                    if (outcome.JavaTokenAcquired)
                    {
                        string msg = string.Format(CultureInfo.CurrentCulture, L.Versions.BedrockUnifiedLoginSuccess, outcome.Status.Gamertag);
                        BedrockStatusText = msg;
                        ToastRequested?.Invoke(msg);
                    }
                    else
                    {
                        string msg = string.Format(CultureInfo.CurrentCulture, L.Versions.BedrockLoginPartialFormat, ShortText(outcome.JavaSyncError));
                        BedrockStatusText = msg;
                        ToastRequested?.Invoke(msg);
                    }
                });
            }
            catch (OperationCanceledException)
            {
                RunOnUi(() => { IsBedrockDeviceCodeVisible = false; BedrockStatusText = L.Versions.BedrockStatusCancelled; });
            }
            catch (Exception ex)
            {
                RunOnUi(() => { IsBedrockDeviceCodeVisible = false; BedrockStatusText = FormatBedrockError(ex); ToastRequested?.Invoke(BedrockStatusText); });
            }
            finally
            {
                IsBedrockLoginBusy = false;
                RaisePropertyChanged("BedrockLoginButtonText");
                if (_bedrockLoginCts != null) { _bedrockLoginCts.Dispose(); _bedrockLoginCts = null; }
            }
        }

        private BedrockSessionStatus GetSessionStatus()
        {
            try { return _bedrockService?.Sessions?.GetStatus(); } catch (Exception) { return null; }
        }

        private void RefreshAccountProperties()
        {
            RaisePropertyChanged("BedrockAccountStatusText");
            RaisePropertyChanged("BedrockLoginButtonText");
        }

        private async Task ImportLocalUwpAsync()
        {
            if (_bedrockFilePicker == null || _bedrockService == null) return;
            string path = await _bedrockFilePicker.PickFileAsync(L.Versions.BedrockPackageFilter).ConfigureAwait(true);
            if (string.IsNullOrEmpty(path)) return;
            IsBedrockBusy = true;
            try { await _bedrockService.ImportPackageAsync(path, new InlineProgress<double>(p => BedrockProgressValue = p), CancellationToken.None); RefreshUnifiedLocalLists(); RebuildUnifiedRows(); ToastRequested?.Invoke(L.Versions.BedrockLocalBadge); }
            catch (Exception ex) { ToastRequested?.Invoke(FormatBedrockError(ex)); }
            finally { IsBedrockBusy = false; }
        }

        private async Task OpenNativeStoreAndWatchAsync(bool gs)
        {
            if (_bedrockService == null) return;
            bool opened = await _bedrockService.OpenOfficialStorePageAsync(gs, CancellationToken.None);
            if (opened) { var ignored = WatchOfficialInstallAsync(); }
        }

        private async Task WatchOfficialInstallAsync()
        {
            int generation = ++_officialPollGeneration;
            string beforeVersion = _officialBedrockStatus != null && _officialBedrockStatus.HasOfficialStoreVersion ? _officialBedrockStatus.Version : null;
            for (int i = 0; i < 120; i++)
            {
                await Task.Delay(TimeSpan.FromSeconds(5)).ConfigureAwait(true);
                if (generation != _officialPollGeneration) return;
                try
                {
                    OfficialBedrockStatus current = await _bedrockService.GetOfficialBedrockStatusAsync(CancellationToken.None).ConfigureAwait(true);
                    bool isNew = current != null && current.HasOfficialStoreVersion && !string.Equals(current.Version, beforeVersion, StringComparison.OrdinalIgnoreCase);
                    ApplyOfficial(current);
                    if (isNew) { ToastRequested?.Invoke(OfficialStoreBannerText); return; }
                }
                catch (Exception) { }
            }
        }

        private async Task RefreshOfficialStatusSafeAsync()
        {
            if (_bedrockService == null || !IsBedrockWindowsPanel) return;
            try { ApplyOfficial(await _bedrockService.GetOfficialBedrockStatusAsync(CancellationToken.None).ConfigureAwait(true)); } catch (Exception) { }
        }

        private void ApplyOfficial(OfficialBedrockStatus status)
        {
            _officialBedrockStatus = status;
            _officialBedrockStatusLoaded = true;
            RaisePropertyChanged("OfficialStoreBannerText");
            RaisePropertyChanged("IsGamingServicesMissing");
        }

        private void RefreshMcpProfilesUnified()
        {
            McpLauncherProfiles.Clear();
            if (_bedrockService != null && IsBedrockMcpPanel) foreach (McpProfileInfo p in _bedrockService.GetMcpProfiles()) McpLauncherProfiles.Add(p);
            SelectedMcpProfile = McpLauncherProfiles.FirstOrDefault();
            RaisePropertyChanged("McpLauncherStatusText");
        }

        private void RefreshBedrockLocalized()
        {
            BuildBedrockFilters(_selectedBedrockFilter?.Value ?? "release");
            BuildBedrockLoaderFilters(_selectedBedrockLoaderFilter?.Value ?? "bloader");
            RebuildUnifiedRows();
            RefreshAccountProperties();
            RaisePropertyChanged("BedrockStatusText");
            RaisePropertyChanged("BedrockDownloadActionText");
            RaisePropertyChanged("BedrockImportShortText");
            RaisePropertyChanged("QuickLaunchBedrockText");
            RaisePropertyChanged("OfficialStoreBannerText");
            RaisePropertyChanged("InstallLatestOfficialText");
            RaisePropertyChanged("InstallGamingServicesText");
            RaisePropertyChanged("DetectOfficialShortText");
            RaisePropertyChanged("McpLauncherStatusText");
        }

        private void RaiseBedrockCommands()
        {
            DownloadBedrockRowCommand?.RaiseCanExecuteChanged();
            QuickLaunchBedrockCommand?.RaiseCanExecuteChanged();
            ImportBedrockPackageCommand?.RaiseCanExecuteChanged();
            CancelBedrockOperationCommand?.RaiseCanExecuteChanged();
        }

        private static double MapUnifiedStage(string stage, double min, double span)
        {
            double p = stage == "dependencies" ? 0.15 : stage == "register" ? 0.4 : stage == "saves" ? 0.7 : stage == "launch" ? 0.9 : 0.85;
            return min + span * p;
        }

        private static string FormatUnifiedStage(string stage)
        {
            switch (stage) { case "dependencies": return L.Versions.BedrockStageDependencies; case "register": return L.Versions.BedrockStageRegister; case "saves": return L.Versions.BedrockStageSaves; case "launch": return L.Versions.BedrockStageLaunch; default: return string.Empty; }
        }

        private sealed class InlineProgress<T> : IProgress<T>
        {
            private readonly Action<T> _action;
            public InlineProgress(Action<T> action) { _action = action; }
            public void Report(T value) { if (_action != null) _action(value); }
        }

        private static string ShortText(string text) { if (string.IsNullOrWhiteSpace(text)) return string.Empty; return text.Length <= 120 ? text : text.Substring(0, 120); }

        private static string FormatBedrockError(Exception exception)
        {
            BedrockException be = exception as BedrockException;
            if (be == null) return string.Format(CultureInfo.CurrentCulture, L.Versions.BedrockGenericErrorFormat, ShortText(exception.Message));
            string detail = ShortText(be.Detail);
            switch (be.Code)
            {
                case BedrockErrorCode.InvalidUpdateId: return L.Versions.BedrockErrInvalidUpdateId;
                case BedrockErrorCode.Fe3Failed: return string.Format(CultureInfo.CurrentCulture, L.Versions.BedrockErrFe3, detail);
                case BedrockErrorCode.NoPackageUrl: return L.Versions.BedrockErrNoUrl;
                case BedrockErrorCode.HashMismatch: return L.Versions.BedrockErrHash;
                case BedrockErrorCode.InvalidPackage: return string.Format(CultureInfo.CurrentCulture, L.Versions.BedrockErrPackage, detail);
                case BedrockErrorCode.UnsupportedIdentity: return L.Versions.BedrockErrIdentity;
                case BedrockErrorCode.NotWindows: return L.Versions.BedrockErrNotWindows;
                case BedrockErrorCode.DeveloperModeRequired: return L.Versions.BedrockErrDevMode;
                case BedrockErrorCode.OfficialPackageConflict: return L.Versions.BedrockStatusConflict;
                case BedrockErrorCode.DeploymentFailed: return string.Format(CultureInfo.CurrentCulture, L.Versions.BedrockErrDeploy, detail);
                case BedrockErrorCode.DependencyMissing: return string.Format(CultureInfo.CurrentCulture, L.Versions.BedrockErrDependency, detail);
                case BedrockErrorCode.LaunchFailed: return string.Format(CultureInfo.CurrentCulture, L.Versions.BedrockErrLaunch, detail);
                case BedrockErrorCode.BedrockLoginRequired: return L.Versions.BedrockErrLoginRequired;
                default: return string.Format(CultureInfo.CurrentCulture, L.Versions.BedrockGenericErrorFormat, detail);
            }
        }
    }
}

namespace MoonLauncher.BedrockExtension.ViewModels
{
    public sealed class BedrockFilterOption : MoonLauncher.ViewModels.ViewModelBase
    {
        private readonly System.Func<string> _label;
        private bool _isSelected;
        public BedrockFilterOption(string value, System.Func<string> label) { Value = value; _label = label; }
        public string Value { get; private set; }
        public string Label { get { return _label(); } }
        public bool IsSelected { get { return _isSelected; } set { if (_isSelected == value) return; _isSelected = value; RaisePropertyChanged("IsSelected"); } }
    }
}
