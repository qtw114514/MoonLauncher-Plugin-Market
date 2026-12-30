using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using MoonLauncher.ViewModels;
using MoonLauncher.ViewModels.Ui.Plugins;
using MoonLauncher.RustMcExtension.Core;

namespace MoonLauncher.RustMcExtension.ViewModels
{
    public sealed class RustMcCommunityViewModel : ViewModelBase
    {
        private readonly IInProcessL1Context _context;
        private readonly HorizonCommunityCatalogService _catalog;
        private readonly string _category;
        private List<RustMcCommunityItemViewModel> _all = new List<RustMcCommunityItemViewModel>();
        private string _searchText = string.Empty;
        private bool _activated;
        private bool _isBusy;
        private string _statusText = string.Empty;
        private int _loadGeneration;

        public RustMcCommunityViewModel(IInProcessL1Context context, HorizonCommunityCatalogService catalog, string category, string storageRoot = null)
        {
            _context = context;
            _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
            _category = category;
            RefreshCommand = new AsyncRelayCommand(() => LoadAsync(true), () => !IsBusy);
            DownloadCommand = new AsyncRelayCommand(p => DownloadAsync(p as RustMcCommunityItemViewModel), p => p is RustMcCommunityItemViewModel r && !r.IsDownloading);
            OpenFolderCommand = new RelayCommand(OpenFolder, null);
            _statusText = string.Empty;
        }

        public string Category { get { return _category; } }
        public ObservableCollection<RustMcCommunityItemViewModel> Items { get; } = new ObservableCollection<RustMcCommunityItemViewModel>();
        public ICommand RefreshCommand { get; }
        public ICommand DownloadCommand { get; }
        public ICommand OpenFolderCommand { get; }

        public string Title
        {
            get { return _category == "mods" ? L.Plugin.CatMods : _category == "shaders" ? L.Plugin.CatShaders : L.Plugin.CatPacks; }
        }

        public string HintText
        {
            get { return _category == "mods" ? L.Plugin.CatModsHint : _category == "shaders" ? L.Plugin.CatShadersHint : L.Plugin.CatPacksHint; }
        }

        public string SearchWatermark { get { return L.Plugin.CommunitySearchWatermark; } }
        public string RefreshLabel { get { return L.Plugin.Refresh; } }
        public string OpenFolderLabel { get { return L.Plugin.OpenFolder; } }
        public string CountText { get { return string.Format(System.Globalization.CultureInfo.CurrentCulture, L.Plugin.CommunityCountFormat, Items.Count); } }
        public bool HasItems { get { return Items.Count > 0; } }
        public bool IsEmpty { get { return Items.Count == 0; } }
        public string NoResultsText { get { return L.Plugin.EmptyTitle; } }

        public string SearchText
        {
            get { return _searchText; }
            set { value ??= string.Empty; if (_searchText == value) return; _searchText = value; RaisePropertyChanged("SearchText"); ApplyFilter(); }
        }

        public bool IsBusy
        {
            get { return _isBusy; }
            private set { _isBusy = value; RaisePropertyChanged("IsBusy"); RefreshCommand.RaiseCanExecuteChangedSafe(); }
        }

        public string StatusText { get { return _statusText; } private set { _statusText = value ?? string.Empty; RaisePropertyChanged("StatusText"); } }

        public void Activate()
        {
            if (_activated) return;
            _activated = true;
            var ignored = LoadAsync(false);
        }

        private async Task LoadAsync(bool force)
        {
            if (IsBusy && !force) return;
            IsBusy = true;
            int gen = ++_loadGeneration;
            try
            {
                List<HorizonCommunityItem> all = await _catalog.GetAllAsync(CancellationToken.None, force).ConfigureAwait(false);
                var rows = all.Where(i => HorizonCommunityCatalogService.MatchesCategory(_category, i))
                    .Select(i => new RustMcCommunityItemViewModel(this, i, _catalog.IsInstalled(i))).ToList();
                _context.Dispatcher.Post(() =>
                {
                    if (gen != _loadGeneration) return;
                    _all = rows;
                    ApplyFilter();
                    StatusText = string.Format(System.Globalization.CultureInfo.CurrentCulture, L.Plugin.CommunityCountFormat, Items.Count);
                    IsBusy = false;
                    foreach (var row in Items.Take(60)) { var ignoredIcon = LoadIconAsync(row); }
                });
            }
            catch (Exception ex)
            {
                _context.Dispatcher.Post(() => { StatusText = ex.Message; IsBusy = false; });
            }
        }

        private void ApplyFilter()
        {
            string q = (_searchText ?? string.Empty).Trim();
            IEnumerable<RustMcCommunityItemViewModel> query = _all;
            if (q.Length > 0)
                query = query.Where(r => Contains(r.Item.Name, q) || Contains(r.Item.Summary, q) || Contains(r.Item.AuthorsText, q));
            Items.Clear();
            foreach (var r in query.ToList()) Items.Add(r);
            RaisePropertyChanged("Items");
            RaisePropertyChanged("HasItems");
            RaisePropertyChanged("IsEmpty");
            RaisePropertyChanged("CountText");
        }

        private static bool Contains(string text, string q) => text != null && text.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;

        private async Task LoadIconAsync(RustMcCommunityItemViewModel row)
        {
            string path = await _catalog.GetCachedIconPathAsync(row.Item, CancellationToken.None).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(path)) return;
            _context.Dispatcher.Post(() => { row.IconPath = path; row.HasIcon = true; });
        }

        private async Task DownloadAsync(RustMcCommunityItemViewModel row)
        {
            if (row == null || row.IsDownloading) return;
            row.IsDownloading = true;
            try
            {
                string saved = await _catalog.DownloadAndInstallAsync(row.Item, null, CancellationToken.None).ConfigureAwait(false);
                string toast = string.Equals(row.Item.Kind, "mod", StringComparison.Ordinal)
                    ? string.Format(System.Globalization.CultureInfo.CurrentCulture, L.Plugin.ToastModDoneFormat, row.Item.Name)
                    : string.Format(System.Globalization.CultureInfo.CurrentCulture, L.Plugin.ToastPackDoneFormat, row.Item.Name);
                _context.Dispatcher.Post(() =>
                {
                    row.IsDownloading = false;
                    row.IsDownloaded = true;
                    StatusText = saved;
                    Notify(toast);
                    DownloadCommand.RaiseCanExecuteChangedSafe();
                });
            }
            catch (Exception ex)
            {
                _context.Dispatcher.Post(() =>
                {
                    row.IsDownloading = false;
                    StatusText = ex.Message;
                    Notify(ex.Message);
                });
            }
        }

        private void OpenFolder()
        {
            try
            {
                string kind = _category == "mods" ? "mod" : _category == "resourcepacks" ? "resourcepack" : "shader";
                string dir = _catalog.GetTargetDirectory(kind);
                System.IO.Directory.CreateDirectory(dir);
                _context.Shell?.OpenFolder(dir);
            }
            catch (Exception ex) { StatusText = ex.Message; }
        }

        public void RefreshLocalized()
        {
            RaisePropertyChanged("Title");
            RaisePropertyChanged("HintText");
            RaisePropertyChanged("RefreshLabel");
            RaisePropertyChanged("OpenFolderLabel");
            RaisePropertyChanged("CountText");
            foreach (var r in Items) r.RefreshLocalized();
        }

        private void Notify(string msg)
        {
            try { _context.Notifications?.Show(Title, msg); } catch (Exception) { }
        }
    }

    public sealed class RustMcCommunityItemViewModel : ViewModelBase
    {
        private bool _isDownloading;
        private bool _isDownloaded;
        private string _iconPath;
        private bool _hasIcon;

        public RustMcCommunityItemViewModel(RustMcCommunityViewModel owner, HorizonCommunityItem item, bool isDownloaded)
        {
            Item = item;
            _isDownloaded = isDownloaded;
        }

        public HorizonCommunityItem Item { get; }
        public string Name { get { return Item.Name; } }
        public string AuthorsText { get { return Item.AuthorsText; } }
        public string Summary { get { return string.IsNullOrWhiteSpace(Item.Summary) ? Item.Description : Item.Summary; } }
        public string Version { get { return Item.Version; } }
        public string Game { get { return string.IsNullOrWhiteSpace(Item.Game) ? "" : "MC " + Item.Game; } }
        public string DownloadLabel { get { return IsDownloaded ? L.Plugin.DownloadedLabel : L.Plugin.Download; } }

        public string IconPath { get { return _iconPath; } set { _iconPath = value; RaisePropertyChanged("IconPath"); RaisePropertyChanged("IconImage"); } }
        public Avalonia.Media.Imaging.Bitmap IconImage { get { try { return string.IsNullOrWhiteSpace(_iconPath) ? null : new Avalonia.Media.Imaging.Bitmap(_iconPath); } catch (System.Exception) { return null; } } }
        public bool HasIcon { get { return _hasIcon; } set { _hasIcon = value; RaisePropertyChanged("HasIcon"); } }

        public bool IsDownloaded
        {
            get { return _isDownloaded; }
            set { _isDownloaded = value; RaisePropertyChanged("IsDownloaded"); RaisePropertyChanged("DownloadLabel"); }
        }

        public bool IsDownloading
        {
            get { return _isDownloading; }
            set { _isDownloading = value; RaisePropertyChanged("IsDownloading"); RaisePropertyChanged("DownloadLabel"); }
        }

        public void RefreshLocalized() { RaisePropertyChanged("DownloadLabel"); }
    }
}
