using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using MoonLauncher.ViewModels;
using MoonLauncher.ViewModels.Ui.Plugins;
using MoonLauncher.RustMcExtension.Core;

namespace MoonLauncher.RustMcExtension.ViewModels
{
    public sealed class RustMcFilterOption : ViewModelBase
    {
        private readonly Func<string> _label;
        private bool _isSelected;
        public RustMcFilterOption(string value, Func<string> label) { Value = value; _label = label; }
        public string Value { get; }
        public string Label { get { return _label(); } }
        public bool IsSelected { get { return _isSelected; } set { if (_isSelected == value) return; _isSelected = value; RaisePropertyChanged("IsSelected"); } }
    }

    public sealed class RustMcRowViewModel : ViewModelBase
    {
        private RustMcLocalPackage _localPackage;
        private bool _isBusy;
        private double _progress;
        private string _busyText;

        public RustMcRowViewModel(RustMcReleaseItem item)
        {
            Item = item;
        }

        public RustMcReleaseItem Item { get; }
        public RustMcLocalPackage LocalPackage
        {
            get { return _localPackage; }
            set { _localPackage = value; RefreshStateProperties(); }
        }
        public bool IsLocal { get { return _localPackage != null; } }
        public string Version
        {
            get
            {
                string mc = !string.IsNullOrEmpty(Item?.McVersion) ? Item.McVersion : (_localPackage?.McVersion ?? Item?.Version ?? string.Empty);
                string tag = Item?.Tag ?? _localPackage?.Tag ?? string.Empty;
                string build = RustMcRuntimeService.ExtractDate(tag) ?? (tag.Length >= 8 ? tag.Substring(tag.Length - 8) : tag);
                return string.Format(CultureInfo.CurrentCulture, L.Plugin.RowTitleFormat, mc, build);
            }
        }
        public string SubtitleText
        {
            get
            {
                string title = !string.IsNullOrWhiteSpace(Item?.Title) ? Item.Title : (_localPackage?.Title ?? Item?.Tag ?? "");
                string mc = !string.IsNullOrEmpty(Item?.McVersion) ? Item.McVersion : _localPackage?.McVersion;
                string text = string.IsNullOrWhiteSpace(mc) ? title : title + " · MC " + mc;
                if (IsLocal) text = L.Plugin.LocalBadge + " · " + text;
                return text;
            }
        }
        public string ActionText
        {
            get
            {
                if (IsBusy) return string.IsNullOrEmpty(_busyText) ? L.Plugin.Downloading : _busyText;
                return IsLocal ? L.Plugin.Launch : L.Plugin.Download;
            }
        }
        public bool ActionEnabled { get { return !IsBusy; } }
        public bool IsBusy
        {
            get { return _isBusy; }
            set { _isBusy = value; RefreshStateProperties(); }
        }
        public double Progress { get { return _progress; } set { _progress = value; RaisePropertyChanged("Progress"); } }

        public void SetBusyStatus(string text)
        {
            _busyText = text;
            RaisePropertyChanged("ActionText");
        }

        public void NotifyLocalized()
        {
            RefreshStateProperties();
        }

        private void RefreshStateProperties()
        {
            RaisePropertyChanged("LocalPackage");
            RaisePropertyChanged("IsLocal");
            RaisePropertyChanged("Version");
            RaisePropertyChanged("SubtitleText");
            RaisePropertyChanged("ActionText");
            RaisePropertyChanged("ActionEnabled");
        }
    }

    public sealed class RustMcDownloadViewModel : LocalizedViewModelBase
    {
        private readonly IInProcessL1Context _context;
        private readonly IRustMcRuntimeService _service;
        private List<RustMcReleaseItem> _remoteItems = new List<RustMcReleaseItem>();
        private List<RustMcLocalPackage> _localPackages = new List<RustMcLocalPackage>();
        private List<RustMcFilterOption> _filters = new List<RustMcFilterOption>();
        private RustMcFilterOption _selectedFilter;
        private string _searchText = string.Empty;
        private string _statusText = string.Empty;
        private bool _isRefreshingOnline;
        private int _onlineGeneration;

        public RustMcDownloadViewModel(IInProcessL1Context context, IRustMcRuntimeService service)
            : base(context?.Dispatcher ?? throw new ArgumentNullException(nameof(context)))
        {
            _context = context;
            _service = service ?? throw new ArgumentNullException(nameof(service));
            BuildFilters("all");
            DownloadRowCommand = new AsyncRelayCommand(p => ExecuteRowAsync(p as RustMcRowViewModel), p => p is RustMcRowViewModel r && r.ActionEnabled);
            QuickLaunchCommand = new AsyncRelayCommand(QuickLaunchAsync, () => true);
            OpenFolderCommand = new RelayCommand(OpenVersionsFolder, null);
            OpenOfficialSiteCommand = new RelayCommand(() => SafeOpenUrl("https://playhorizon.dev"), null);
            OpenModsCatalogCommand = new RelayCommand(() => SafeOpenUrl("https://playhorizon.dev/mods"), null);
            OpenRepoCommand = new RelayCommand(() => SafeOpenUrl("https://github.com/horizon-rust/horizon"), null);
            RefreshCommand = new AsyncRelayCommand(() => RefreshOnlineAsync(true), () => !_isRefreshingOnline);
            _remoteItems = SafeGetCached();
            _localPackages = SafeGetLocal();
            RebuildRows();
            _statusText = L.Plugin.StatusReady;
        }

        public ObservableCollection<RustMcRowViewModel> RustMcRows { get; } = new ObservableCollection<RustMcRowViewModel>();
        public ICommand DownloadRowCommand { get; }
        public ICommand QuickLaunchCommand { get; }
        public ICommand OpenFolderCommand { get; }
        public ICommand OpenOfficialSiteCommand { get; }
        public ICommand OpenModsCatalogCommand { get; }
        public ICommand OpenRepoCommand { get; }
        public ICommand RefreshCommand { get; }
        public IList<RustMcFilterOption> RustMcTypeFilters { get { return _filters; } }

        public RustMcFilterOption SelectedRustMcTypeFilter
        {
            get { return _selectedFilter; }
            set
            {
                if (_selectedFilter == value || value == null) return;
                foreach (RustMcFilterOption f in _filters) f.IsSelected = ReferenceEquals(f, value);
                _selectedFilter = value;
                RaisePropertyChanged("SelectedRustMcTypeFilter");
                RebuildRows();
            }
        }

        public string HeaderSearchText
        {
            get { return _searchText; }
            set
            {
                value ??= string.Empty;
                if (_searchText == value) return;
                _searchText = value;
                RaisePropertyChanged("HeaderSearchText");
                RaisePropertyChanged("RustMcSearchText");
                RebuildRows();
            }
        }

        public string RustMcSearchText { get { return HeaderSearchText; } set { HeaderSearchText = value; } }
        public string HeaderSearchWatermark { get { return L.Plugin.SearchWatermark; } }
        public string CountText { get { return string.Format(CultureInfo.CurrentCulture, L.Plugin.CountFormat, RustMcRows.Count); } }
        public bool IsEmpty { get { return RustMcRows.Count == 0; } }
        public bool HasLocalPackages { get { return _localPackages.Count > 0; } }
        public string NoSearchResultsText { get { return L.Plugin.EmptyTitle; } }
        public string NoSearchResultsHint { get { return L.Plugin.EmptyHint; } }
        public string AccountHintText { get { return L.Plugin.AccountHint; } }
        public string SectionSubtitle { get { return L.Plugin.SectionSubtitle; } }
        public string OpenFolderLabel { get { return L.Plugin.OpenFolder; } }
        public string RefreshLabel { get { return L.Plugin.Refresh; } }
        public string OfficialSiteLabel { get { return L.Plugin.OfficialSite; } }
        public string ModsCatalogLabel { get { return L.Plugin.ModsCatalog; } }
        public string RepoLabel { get { return L.Plugin.Repo; } }
        public string QuickLaunchLabel { get { return L.Plugin.QuickLaunch; } }
        public string StatusText { get { return _statusText; } private set { _statusText = value ?? string.Empty; RaisePropertyChanged("StatusText"); } }

        public bool IsRefreshingOnline
        {
            get { return _isRefreshingOnline; }
            private set { _isRefreshingOnline = value; RaisePropertyChanged("IsRefreshingOnline"); }
        }

        public void OnSectionEntered()
        {
            _localPackages = SafeGetLocal();
            RebuildRows();
            var ignored = RefreshOnlineAsync(false);
        }

        public async Task RefreshOnlineAsync(bool showBusyStatus)
        {
            if (_isRefreshingOnline) return;
            IsRefreshingOnline = true;
            int generation = ++_onlineGeneration;
            RefreshCommand.RaiseCanExecuteChangedSafe();
            if (showBusyStatus) StatusText = L.Plugin.StatusRefreshing;
            try
            {
                List<RustMcReleaseItem> fresh = await _service.RefreshReleasesAsync(CancellationToken.None).ConfigureAwait(false);
                RunOnUi(() =>
                {
                    if (generation != _onlineGeneration) return;
                    if (fresh != null && fresh.Count > 0) _remoteItems = fresh;
                    _localPackages = SafeGetLocal();
                    StatusText = L.Plugin.StatusReady;
                    RebuildRows();
                });
            }
            catch (Exception ex)
            {
                RunOnUi(() =>
                {
                    _localPackages = SafeGetLocal();
                    StatusText = string.Format(CultureInfo.CurrentCulture, L.Plugin.StatusRefreshFailedFormat, ShortText(ex.Message));
                    RebuildRows();
                });
            }
            finally
            {
                RunOnUi(() => { IsRefreshingOnline = false; RefreshCommand.RaiseCanExecuteChangedSafe(); });
            }
        }

        public void RebuildRows()
        {
            string filter = _selectedFilter?.Value ?? "all";
            string query = (_searchText ?? string.Empty).Trim();
            var matchedLocal = new HashSet<RustMcLocalPackage>();
            RustMcRows.Clear();
            foreach (RustMcReleaseItem item in _remoteItems)
            {
                if (filter != "all" && !string.Equals(item.Channel, filter, StringComparison.Ordinal)) continue;
                if (!MatchesQuery(item, query)) continue;
                RustMcLocalPackage local = _localPackages.FirstOrDefault(p => string.Equals(p.Tag, item.Tag, StringComparison.OrdinalIgnoreCase));
                if (local == null && item.TargetMc != null)
                    local = _localPackages.FirstOrDefault(p => string.Equals(p.Tag, item.Tag, StringComparison.OrdinalIgnoreCase));
                if (local != null) matchedLocal.Add(local);
                RustMcRows.Add(new RustMcRowViewModel(item) { LocalPackage = local });
            }
            foreach (RustMcLocalPackage pkg in _localPackages)
            {
                if (matchedLocal.Contains(pkg)) continue;
                if (!MatchesOrphanQuery(pkg, query)) continue;
                string ch = pkg.Tag != null && pkg.Tag.StartsWith("nightly-", StringComparison.Ordinal) ? "preview" : "release";
                if (filter != "all" && filter != ch) continue;
                var orphanItem = new RustMcReleaseItem { Tag = pkg.Tag, Version = pkg.Version, McVersion = pkg.McVersion, Title = pkg.Title, TargetMc = pkg.TargetMc, Channel = ch };
                RustMcRows.Add(new RustMcRowViewModel(orphanItem) { LocalPackage = pkg });
            }
            RaisePropertyChanged("RustMcRows");
            RaisePropertyChanged("CountText");
            RaisePropertyChanged("IsEmpty");
            RaisePropertyChanged("HasLocalPackages");
        }

        private static bool MatchesQuery(RustMcReleaseItem item, string query)
        {
            if (string.IsNullOrEmpty(query)) return true;
            return Contains(item.Version, query) || Contains(item.Tag, query) || Contains(item.TargetMc, query) || Contains(item.McVersion, query) || Contains(item.Title, query);
        }

        private static bool MatchesOrphanQuery(RustMcLocalPackage pkg, string query)
        {
            if (string.IsNullOrEmpty(query)) return true;
            return Contains(pkg.Version, query) || Contains(pkg.Tag, query) || Contains(pkg.TargetMc, query);
        }

        private static bool Contains(string source, string query)
        {
            return source != null && source.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private async Task ExecuteRowAsync(RustMcRowViewModel row)
        {
            if (row == null || row.IsBusy) return;
            if (row.IsLocal)
            {
                await LaunchPackageSafeAsync(row.LocalPackage, row).ConfigureAwait(false);
                return;
            }
            row.IsBusy = true;
            DownloadRowCommand.RaiseCanExecuteChangedSafe();
            var progress = new Progress<double>(pct =>
            {
                row.Progress = pct;
                row.SetBusyStatus(pct >= 70
                    ? L.Plugin.Installing
                    : string.Format(CultureInfo.CurrentCulture, L.Plugin.DownloadingFormat, Math.Round(pct * 100.0 / 70.0)));
            });
            try
            {
                RustMcLocalPackage installed = await _service.DownloadAndInstallAsync(row.Item, progress, CancellationToken.None).ConfigureAwait(false);
                RunOnUi(() =>
                {
                    _localPackages = SafeGetLocal();
                    row.LocalPackage = installed;
                    RebuildRows();
                    string done = string.Format(CultureInfo.CurrentCulture, L.Plugin.DownloadDoneFormat, row.Version);
                    StatusText = done;
                    Notify(done);
                });
            }
            catch (Exception ex)
            {
                RunOnUi(() =>
                {
                    string message = ex.Message != null && ex.Message.Contains("SHA256", StringComparison.OrdinalIgnoreCase)
                        ? L.Plugin.ErrorHash
                        : string.Format(CultureInfo.CurrentCulture, L.Plugin.ErrorDownloadFormat, ShortText(ex.Message));
                    StatusText = message;
                    Notify(message);
                });
            }
            finally
            {
                RunOnUi(() => { row.IsBusy = false; DownloadRowCommand.RaiseCanExecuteChangedSafe(); });
            }
        }

        private async Task QuickLaunchAsync()
        {
            _localPackages = SafeGetLocal();
            RaisePropertyChanged("HasLocalPackages");
            RustMcLocalPackage target = _localPackages.FirstOrDefault();
            if (target == null)
            {
                StatusText = L.Plugin.NoLocalToLaunch;
                Notify(StatusText);
                return;
            }
            await LaunchPackageSafeAsync(target).ConfigureAwait(false);
        }

        private async Task LaunchPackageSafeAsync(RustMcLocalPackage package, RustMcRowViewModel row = null)
        {
            string lastStage = string.Empty;
            if (row != null) { row.IsBusy = true; row.SetBusyStatus(L.Plugin.LaunchingShort); }
            DownloadRowCommand.RaiseCanExecuteChangedSafe();
            try
            {
                IProgress<string> stage = new InlineStageProgress(s =>
                {
                    lastStage = s;
                    RunOnUi(() => { StatusText = s; if (row != null) row.SetBusyStatus(L.Plugin.LaunchingShort); });
                });
                bool ok = await _service.LaunchAutoAsync(package, stage, CancellationToken.None).ConfigureAwait(false);
                if (!ok && !string.IsNullOrWhiteSpace(lastStage))
                {
                    RunOnUi(() => { StatusText = lastStage; });
                }
                else if (ok && !string.IsNullOrWhiteSpace(lastStage))
                {
                    RunOnUi(() => Notify(lastStage));
                }
            }
            catch (Exception ex)
            {
                RunOnUi(() =>
                {
                    string msg = string.Format(CultureInfo.CurrentCulture, L.Plugin.ErrorLaunchFormat, ShortText(ex.Message));
                    StatusText = msg;
                    Notify(msg);
                });
            }
            finally
            {
                RunOnUi(() => { if (row != null) row.IsBusy = false; DownloadRowCommand.RaiseCanExecuteChangedSafe(); });
            }
        }

        private sealed class InlineStageProgress : IProgress<string>
        {
            private readonly Action<string> _action;
            public InlineStageProgress(Action<string> action) { _action = action; }
            public void Report(string value) { _action(value); }
        }

        private void OpenVersionsFolder()
        {
            try { _service.EnsureDirectories(); _context.Shell?.OpenFolder(_service.VersionsDirectory); }
            catch (Exception ex) { StatusText = ex.Message; }
        }

        private void SafeOpenUrl(string url)
        {
            try { _context.Shell?.OpenUrl(url); } catch (Exception ex) { StatusText = ex.Message; }
        }

        private void Notify(string message)
        {
            try { _context.Notifications?.Show(L.Plugin.SectionLabel, message); } catch (Exception) { }
        }

        protected override void RefreshLocalized()
        {
            string selected = _selectedFilter?.Value ?? "release";
            BuildFilters(selected);
            RebuildRows();
            foreach (RustMcRowViewModel row in RustMcRows) row.NotifyLocalized();
            RaisePropertyChanged("HeaderSearchWatermark");
            RaisePropertyChanged("NoSearchResultsText");
            RaisePropertyChanged("NoSearchResultsHint");
            RaisePropertyChanged("AccountHintText");
            RaisePropertyChanged("SectionSubtitle");
            RaisePropertyChanged("OpenFolderLabel");
            RaisePropertyChanged("RefreshLabel");
            RaisePropertyChanged("OfficialSiteLabel");
            RaisePropertyChanged("ModsCatalogLabel");
            RaisePropertyChanged("RepoLabel");
            RaisePropertyChanged("QuickLaunchLabel");
        }

        private void BuildFilters(string preserve)
        {
            _filters = new List<RustMcFilterOption>
            {
                new RustMcFilterOption("release", () => L.Plugin.FilterRelease),
                new RustMcFilterOption("preview", () => L.Plugin.FilterPreview),
                new RustMcFilterOption("all", () => L.Plugin.FilterAll)
            };
            _selectedFilter = _filters.FirstOrDefault(f => f.Value == preserve) ?? _filters[0];
            foreach (RustMcFilterOption f in _filters) f.IsSelected = ReferenceEquals(f, _selectedFilter);
            RaisePropertyChanged("RustMcTypeFilters");
            RaisePropertyChanged("SelectedRustMcTypeFilter");
        }

        private List<RustMcReleaseItem> SafeGetCached()
        {
            try { return _service.GetCachedReleases() ?? new List<RustMcReleaseItem>(); } catch (Exception) { return new List<RustMcReleaseItem>(); }
        }

        private List<RustMcLocalPackage> SafeGetLocal()
        {
            try { return _service.ListInstalled() ?? new List<RustMcLocalPackage>(); } catch (Exception) { return new List<RustMcLocalPackage>(); }
        }

        private static string ShortText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            return text.Length <= 200 ? text : text.Substring(0, 200);
        }
    }

    internal static class CommandExtensions
    {
        public static void RaiseCanExecuteChangedSafe(this ICommand command)
        {
            if (command is AsyncRelayCommand arc) arc.RaiseCanExecuteChanged();
            else if (command is RelayCommand rc) rc.RaiseCanExecuteChanged();
        }
    }
}
