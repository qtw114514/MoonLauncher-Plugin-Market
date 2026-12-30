using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MoonLauncher.ViewModels;
using MoonLauncher.ViewModels.Ui.Plugins;

namespace MoonLauncher.BedrockExtension.ViewModels
{
    public sealed class BedrockCommunityViewModel : ViewModelBase
    {
        private const string ApiBase = "https://api.curseforge.com/v1";
        private const string ApiKey = "$2a$10$YwLreKrZ.cUiIteQH1eNU.kKUidi.1SvE5O9a4nj7oMqua84i/MfK";
        private static readonly HttpClient Http = CreateHttpClient();
        private static readonly HttpClient IconHttp = CreateIconHttpClient();

        private static HttpClient CreateIconHttpClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("MoonLauncher-BedrockExtension/1.0");
            return client;
        }
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte[]> IconCache =
            new System.Collections.Concurrent.ConcurrentDictionary<string, byte[]>(StringComparer.Ordinal);
        private static readonly SemaphoreSlim IconGate = new SemaphoreSlim(6, 6);
        private readonly IInProcessL1Context _context;
        private string _searchText = string.Empty;
        private bool _isSearching;
        private bool _hasSearched;
        private BedrockCommunityCategory _selectedCategory;
        private string _statusText = string.Empty;
        private CancellationTokenSource _searchCts;

        public BedrockCommunityViewModel(IInProcessL1Context context, int categoryIndex = 0)
        {
            _context = context;
            Categories = new ObservableCollection<BedrockCommunityCategory>
            {
                new BedrockCommunityCategory(4984, null, () => L.Plugin.CategoryAddons),
                new BedrockCommunityCategory(6929, null, () => L.Plugin.CategoryPacks),
                new BedrockCommunityCategory(6913, null, () => L.Plugin.CategoryWorlds),
                new BedrockCommunityCategory(6929, 6939, () => L.Plugin.CategoryShaders),
            };
            _selectedCategory = Categories[Math.Max(0, Math.Min(Categories.Count - 1, categoryIndex))];
            SearchCommand = new AsyncRelayCommand(() => SearchAsync(), () => !IsSearching);
            RefreshCommand = new AsyncRelayCommand(() => SearchAsync(true), () => !IsSearching);
            DownloadCommand = new AsyncRelayCommand(p => DownloadAsync(p as BedrockCommunityItemViewModel), p => p is BedrockCommunityItemViewModel item && !item.IsDownloading);
            OpenImportsFolderCommand = new RelayCommand(OpenImportsFolder, null);
        }

        public ObservableCollection<BedrockCommunityCategory> Categories { get; }
        public ObservableCollection<BedrockCommunityItemViewModel> Items { get; } = new ObservableCollection<BedrockCommunityItemViewModel>();
        public AsyncRelayCommand SearchCommand { get; }
        public AsyncRelayCommand RefreshCommand { get; }
        public AsyncRelayCommand DownloadCommand { get; }
        public RelayCommand OpenImportsFolderCommand { get; }

        public BedrockCommunityCategory SelectedCategory
        {
            get { return _selectedCategory; }
            set
            {
                if (ReferenceEquals(_selectedCategory, value) || value == null) return;
                _selectedCategory = value;
                RaisePropertyChanged("SelectedCategory");
                var ignoredSearch = SearchAsync(true);
            }
        }

        public string SearchText
        {
            get { return _searchText; }
            set { if (_searchText == value) return; _searchText = value ?? string.Empty; RaisePropertyChanged("SearchText"); RaisePropertyChanged("HeaderSearchText"); }
        }

        private int _headerSearchSeq;

        public string HeaderSearchText
        {
            get { return SearchText; }
            set
            {
                if (SearchText == (value ?? string.Empty)) return;
                SearchText = value;
                var ignored = DebounceHeaderSearchAsync();
            }
        }

        private async Task DebounceHeaderSearchAsync()
        {
            int seq = System.Threading.Interlocked.Increment(ref _headerSearchSeq);
            await Task.Delay(350).ConfigureAwait(false);
            if (seq != _headerSearchSeq) return;
            _context.Dispatcher.Post(() => { var ignoredSearch = SearchAsync(true); });
        }

        public string HeaderSearchWatermark { get { return SearchWatermark; } }

        public bool HasItems { get { return Items.Count > 0; } }
        public bool ShowEmpty { get { return !IsSearching && !HasItems; } }
        public string NoResultsText { get { return L.Versions.NoSearchResults; } }
        public string NoResultsHint { get { return L.Versions.NoSearchResultsHint; } }

        public bool IsSearching
        {
            get { return _isSearching; }
            private set
            {
                _isSearching = value;
                RaisePropertyChanged("IsSearching");
                RaisePropertyChanged("ShowEmpty");
                SearchCommand.RaiseCanExecuteChanged();
                RefreshCommand.RaiseCanExecuteChanged();
            }
        }

        public string StatusText
        {
            get { return _statusText; }
            private set { _statusText = value ?? string.Empty; RaisePropertyChanged("StatusText"); }
        }

        public string SearchLabel { get { return L.Plugin.Search; } }
        public string RefreshLabel { get { return L.Plugin.Refresh; } }
        public string OpenImportsLabel { get { return L.Plugin.OpenImports; } }
        public string SearchWatermark { get { return L.Plugin.CommunitySearchHint; } }

        public void Activate()
        {
            if (!_hasSearched) { var ignored = SearchAsync(); }
        }

        public string ImportsDirectory
        {
            get { return Path.Combine(_context.GameRepo.GameDir, "bedrock", "imports"); }
        }

        private async Task SearchAsync(bool force = false)
        {
            if (IsSearching && !force) return;
            if (_searchCts != null) _searchCts.Cancel();
            var cts = new CancellationTokenSource();
            _searchCts = cts;
            IsSearching = true;
            StatusText = L.Plugin.Refresh;
            try
            {
                string path = "/mods/search?gameId=78022&classId=" + _selectedCategory.ClassId
                    + "&sortField=1&sortOrder=desc&index=0&pageSize=30";
                if (_selectedCategory.CategoryId.HasValue) path += "&categoryIds=" + _selectedCategory.CategoryId.Value;
                if (!string.IsNullOrWhiteSpace(SearchText)) path += "&searchFilter=" + Uri.EscapeDataString(SearchText.Trim());
                string json = await GetStringAsync(path, cts.Token).ConfigureAwait(false);
                var results = new List<BedrockCommunityItemViewModel>();
                using (JsonDocument doc = JsonDocument.Parse(json))
                {
                    if (doc.RootElement.TryGetProperty("data", out JsonElement data) && data.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement node in data.EnumerateArray())
                        {
                            string name = GetString(node, "name");
                            long downloads = node.TryGetProperty("downloadCount", out JsonElement dl) && dl.ValueKind == JsonValueKind.Number ? dl.GetInt64() : 0;
                            string author = string.Empty;
                            if (node.TryGetProperty("authors", out JsonElement authors) && authors.ValueKind == JsonValueKind.Array && authors.GetArrayLength() > 0)
                                author = GetString(authors[0], "name");
                            string id = node.TryGetProperty("id", out JsonElement idNode) && idNode.ValueKind == JsonValueKind.Number ? idNode.GetInt64().ToString(CultureInfo.InvariantCulture) : string.Empty;
                            results.Add(new BedrockCommunityItemViewModel(this, id, name, author, GetString(node, "summary"), downloads, ExtractLogoUrl(node)));
                        }
                    }
                }
                _hasSearched = true;
                _context.Dispatcher.Post(() =>
                {
                    if (cts.IsCancellationRequested) return;
                    Items.Clear();
                    foreach (var item in results) Items.Add(item);
                    var ignoredIcons = LoadIconsAsync(results, cts.Token);
                    RaisePropertyChanged("HasItems");
                    RaisePropertyChanged("ShowEmpty");
                    StatusText = string.Format(CultureInfo.CurrentCulture, L.Versions.CountFormat, Items.Count);
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                _context.Dispatcher.Post(() => { StatusText = ex.Message; _context.Notifications.Show(L.Plugin.CommunityTitle, ex.Message); });
            }
            finally
            {
                _context.Dispatcher.Post(() =>
                {
                    if (ReferenceEquals(_searchCts, cts)) IsSearching = false;
                });
            }
        }

        private async Task DownloadAsync(BedrockCommunityItemViewModel item)
        {
            if (item == null || item.IsDownloading) return;
            item.IsDownloading = true;
            item.StatusText = L.Plugin.Download;
            try
            {
                string filesJson = await GetStringAsync("/mods/" + Uri.EscapeDataString(item.Id) + "/files?pageSize=50", CancellationToken.None).ConfigureAwait(false);
                string url = null;
                string fileName = null;
                using (JsonDocument doc = JsonDocument.Parse(filesJson))
                {
                    if (doc.RootElement.TryGetProperty("data", out JsonElement data) && data.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement file in data.EnumerateArray())
                        {
                            string candidateName = GetString(file, "fileName");
                            if (!IsPackExtension(candidateName)) continue;
                            if (file.TryGetProperty("downloadUrl", out JsonElement urlNode) && urlNode.ValueKind == JsonValueKind.String)
                            {
                                url = urlNode.GetString();
                                fileName = candidateName;
                                break;
                            }
                        }
                    }
                }
                if (string.IsNullOrWhiteSpace(url)) throw new InvalidOperationException(L.Plugin.NoFiles);
                Directory.CreateDirectory(ImportsDirectory);
                string targetPath = Path.Combine(ImportsDirectory, Path.GetFileName(fileName));
                using (HttpResponseMessage response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, CancellationToken.None).ConfigureAwait(false))
                {
                    response.EnsureSuccessStatusCode();
                    long? total = response.Content.Headers.ContentLength;
                    using (Stream input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (var output = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        byte[] buffer = new byte[65536];
                        long written = 0;
                        int read;
                        while ((read = await input.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
                        {
                            await output.WriteAsync(buffer, 0, read).ConfigureAwait(false);
                            written += read;
                            if (total.HasValue && total.Value > 0)
                            {
                                double pct = Math.Min(100, written * 100.0 / total.Value);
                                _context.Dispatcher.Post(() =>
                                {
                                    item.Progress = pct;
                                    item.StatusText = string.Format(CultureInfo.CurrentCulture, L.Plugin.DownloadingFormat, pct.ToString("0", CultureInfo.CurrentCulture));
                                });
                            }
                        }
                    }
                }
                string doneMessage = string.Format(CultureInfo.CurrentCulture, L.Plugin.DownloadedFormat, fileName);
                _context.Dispatcher.Post(() =>
                {
                    item.StatusText = "100%";
                    item.IsDownloading = false;
                    _context.Notifications.Show(L.Plugin.Download, doneMessage);
                });
            }
            catch (Exception ex)
            {
                string failedMessage = string.Format(CultureInfo.CurrentCulture, L.Plugin.DownloadFailedFormat, ex.Message);
                _context.Dispatcher.Post(() =>
                {
                    item.StatusText = failedMessage;
                    item.IsDownloading = false;
                });
            }
        }

        private void OpenImportsFolder()
        {
            try
            {
                Directory.CreateDirectory(ImportsDirectory);
                _context.Shell.OpenFolder(ImportsDirectory);
            }
            catch (Exception ex) { StatusText = ex.Message; }
        }

        internal static string ExtractLogoUrl(JsonElement node)
        {
            if (!node.TryGetProperty("logo", out JsonElement logo) || logo.ValueKind != JsonValueKind.Object) return string.Empty;
            string thumb = GetString(logo, "thumbnailUrl");
            return string.IsNullOrWhiteSpace(thumb) ? GetString(logo, "url") : thumb;
        }

        private async Task LoadIconsAsync(IList<BedrockCommunityItemViewModel> items, CancellationToken cancellationToken)
        {
            var tasks = new List<Task>();
            for (int i = 0; i < items.Count; i++)
            {
                BedrockCommunityItemViewModel item = items[i];
                string url = item.IconUrl;
                if (string.IsNullOrWhiteSpace(url) || cancellationToken.IsCancellationRequested) continue;
                tasks.Add(LoadOneIconSafeAsync(item, url, cancellationToken));
            }
            try { await Task.WhenAll(tasks).ConfigureAwait(false); } catch (Exception) { }
        }

        private async Task LoadOneIconSafeAsync(BedrockCommunityItemViewModel item, string url, CancellationToken cancellationToken)
        {
            try
            {
                Uri uri;
                if (!Uri.TryCreate(url, UriKind.Absolute, out uri) || (uri.Scheme != "https" && uri.Scheme != "http")) return;
                await IconGate.WaitAsync(cancellationToken).ConfigureAwait(false);
                byte[] bytes;
                try
                {
                    if (!IconCache.TryGetValue(url, out bytes))
                    {
                        bytes = await IconHttp.GetByteArrayAsync(uri, cancellationToken).ConfigureAwait(false);
                        if (bytes == null || bytes.Length == 0 || bytes.Length > 5 * 1024 * 1024) return;
                        if (IconCache.Count > 256) IconCache.Clear();
                        IconCache[url] = bytes;
                    }
                }
                finally
                {
                    IconGate.Release();
                }

                if (cancellationToken.IsCancellationRequested) return;
                _context.Dispatcher.Post(() =>
                {
                    if (cancellationToken.IsCancellationRequested) return;
                    try
                    {
                        using (var stream = new MemoryStream(bytes))
                        {
                            item.IconImage = new Avalonia.Media.Imaging.Bitmap(stream);
                        }
                    }
                    catch (Exception ex)
                    {
                        MoonLauncher.Core.Logging.Log.Warn("community icon decode failed: " + ex.Message);
                    }
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { MoonLauncher.Core.Logging.Log.Warn("community icon download failed: " + url + " (" + ex.Message + ")"); }
        }

        private static HttpClient CreateHttpClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            client.DefaultRequestHeaders.TryAddWithoutValidation("x-api-key", ApiKey);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("MoonLauncher-BedrockExtension/1.0");
            return client;
        }

        private static async Task<string> GetStringAsync(string path, CancellationToken ct)
        {
            using (HttpResponseMessage response = await Http.GetAsync(ApiBase + path, ct).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            }
        }

        private static string GetString(JsonElement element, string name)
        {
            return element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : string.Empty;
        }

        private static bool IsPackExtension(string name)
        {
            string ext = Path.GetExtension(name ?? string.Empty);
            return string.Equals(ext, ".mcpack", StringComparison.OrdinalIgnoreCase)
                || string.Equals(ext, ".mcaddon", StringComparison.OrdinalIgnoreCase)
                || string.Equals(ext, ".mcworld", StringComparison.OrdinalIgnoreCase);
        }
    }

    public sealed class BedrockCommunityCategory
    {
        private readonly Func<string> _label;
        public BedrockCommunityCategory(int classId, int? categoryId, Func<string> label)
        {
            ClassId = classId;
            CategoryId = categoryId;
            _label = label;
        }
        public int ClassId { get; }
        public int? CategoryId { get; }
        public string Label { get { return _label(); } }
        public override string ToString() { return Label; }
    }

    public sealed class BedrockCommunityItemViewModel : ViewModelBase
    {
        private readonly BedrockCommunityViewModel _owner;
        private string _statusText;
        private bool _isDownloading;
        private double _progress;

        private Avalonia.Media.Imaging.Bitmap _iconImage;

        public BedrockCommunityItemViewModel(BedrockCommunityViewModel owner, string id, string name, string author, string summary, long downloads, string iconUrl = null)
        {
            _owner = owner;
            IconUrl = iconUrl ?? string.Empty;
            Id = id;
            Name = name;
            Author = string.IsNullOrWhiteSpace(author) ? string.Empty : author;
            Summary = summary ?? string.Empty;
            DownloadsText = downloads.ToString("N0", CultureInfo.CurrentCulture);
            _statusText = L.Plugin.Download;
        }

        public string IconUrl { get; }
        public bool HasIcon { get { return _iconImage != null; } }
        public Avalonia.Media.Imaging.Bitmap IconImage
        {
            get { return _iconImage; }
            set { if (ReferenceEquals(_iconImage, value)) return; _iconImage = value; RaisePropertyChanged("IconImage"); RaisePropertyChanged("HasIcon"); }
        }
        public string Id { get; }
        public string Name { get; }
        public string Author { get; }
        public string Summary { get; }
        public string DownloadsText { get; }
        public string DownloadLabel { get { return L.Plugin.Download; } }
        public string StatusText { get { return _statusText; } set { _statusText = value; RaisePropertyChanged("StatusText"); } }
        public double Progress { get { return _progress; } set { _progress = value; RaisePropertyChanged("Progress"); } }
        public bool IsDownloading
        {
            get { return _isDownloading; }
            set { _isDownloading = value; RaisePropertyChanged("IsDownloading"); _owner.DownloadCommand.RaiseCanExecuteChanged(); }
        }
    }
}
