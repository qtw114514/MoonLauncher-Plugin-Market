using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using MoonLauncher.Abstractions.Ui;
using MoonLauncher.Core.Game.Bedrock;
using MoonLauncher.ViewModels;
using MoonLauncher.ViewModels.Ui.Plugins;

namespace MoonLauncher.BedrockExtension.ViewModels
{
    public sealed class BedrockLaunchModeViewModel : ViewModelBase, IInProcessL1LaunchMode
    {
        private const string HomeEditionKey = "home.launchEdition";
        private readonly IInProcessL1Context _context;
        private readonly IBedrockRuntimeService _service;
        private readonly IUiDispatcher _dispatcher;
        private BedrockPackageInfo _selectedHomeBedrock;
        private OfficialBedrockStatus _officialStatus;
        private bool _isBedrockLaunchMode;
        private int _isOfficialRefreshing;
        private bool _isLaunching;
        private bool _isPreparing;
        private string _statusText = string.Empty;

        public BedrockLaunchModeViewModel(IInProcessL1Context context, IBedrockRuntimeService service)
        {
            _context = context;
            _service = service;
            _dispatcher = context.Dispatcher;
            RefreshHomeBedrockPackages();
            string saved = _context.Settings == null ? "java" : _context.Settings.GetString(HomeEditionKey, "java");
            _isBedrockLaunchMode = saved == "bedrock" && HomeBedrockPackages.Count > 0;
            ToggleCommand = new RelayCommand(ToggleMode, null);
            RefreshCommand = new RelayCommand(RefreshAll, null);
            OpenSettingsCommand = new RelayCommand(OpenSettings, null);
            var ignored = RefreshOfficialStatusAsync();
        }

        public ObservableCollection<BedrockPackageInfo> HomeBedrockPackages { get; } = new ObservableCollection<BedrockPackageInfo>();
        public bool HasHomeBedrockPackages { get { return HomeBedrockPackages.Count > 0; } }
        public string HomeBedrockIconAsset { get { return "grass.png"; } }
        public string HomeBedrockEmptyText { get { return L.Versions.HomeBedrockEmpty; } }
        public string HomeBedrockRefreshText { get { return L.Versions.HomeBedrockRefresh; } }
        public string HomeNoVersion { get { return HomeBedrockEmptyText; } }
        public RelayCommand RefreshHomeBedrockCommand { get { return new RelayCommand(RefreshAll, null); } }
        public string StatusText { get { return _statusText; } private set { _statusText = value ?? string.Empty; RaisePropertyChanged("StatusText"); } }
        public bool IsLaunching { get { return _isLaunching; } private set { _isLaunching = value; RaisePropertyChanged("IsLaunching"); } }
        public bool IsPreparing { get { return _isPreparing; } private set { _isPreparing = value; RaisePropertyChanged("IsPreparing"); } }

        public BedrockPackageInfo SelectedHomeBedrockPackage
        {
            get { return _selectedHomeBedrock; }
            set
            {
                if (ReferenceEquals(_selectedHomeBedrock, value)) return;
                _selectedHomeBedrock = value;
                RaisePropertyChanged("SelectedHomeBedrockPackage");
                RaiseStateProperties();
            }
        }

        public bool IsActive { get { return _isBedrockLaunchMode; } }
        public bool HasTargets { get { return HomeBedrockPackages.Count > 0; } }
        public string ToggleLabel { get { return IsActive ? L.Versions.HomeJavaTab : L.Versions.HomeBedrockTab; } }
        public string ToolTip { get { return L.Versions.HomeSwitchListToolTip; } }
        public string LaunchLabel { get { return L.Versions.BedrockLaunchLocalAction; } }
        public string SwitchName { get { return L.Versions.BedrockLabel; } }
        public string SwitchIconUri { get { return "avares://MoonLauncher.Avalonia/Assets/Versions/cobblestone.png"; } }
        public void SetActive(bool active) { SetMode(active, true); }
        public string CurrentLabel { get { return L.Versions.HomeBedrockCurrentLabel; } }
        public string CurrentName { get { return _selectedHomeBedrock != null ? _selectedHomeBedrock.Version : L.Versions.BedrockLabel; } }
        public string CurrentIconAsset { get { return "cobblestone.png"; } }
        public string ListTitle { get { return L.Versions.HomeBedrockTab; } }
        public string EmptyText { get { return L.Versions.HomeBedrockEmpty; } }
        public string RefreshLabel { get { return L.Versions.HomeBedrockRefresh; } }
        public object ListView { get; internal set; }
        public ICommand ToggleCommand { get; }
        public ICommand RefreshCommand { get; }
        public ICommand OpenSettingsCommand { get; }

        public void ActivateBedrock()
        {
            RefreshHomeBedrockPackages();
            var ignored = RefreshOfficialStatusAsync();
            if (HasTargets) SetMode(true, true);
        }

        public void RefreshLocalizedState()
        {
            RaiseStateProperties();
            RaisePropertyChanged("HomeBedrockEmptyText");
            RaisePropertyChanged("HomeBedrockRefreshText");
        }

        private void ToggleMode()
        {
            if (IsActive) SetMode(false, true);
            else
            {
                RefreshHomeBedrockPackages();
                if (HasTargets) SetMode(true, true);
            }
        }

        private void SetMode(bool enabled, bool persist)
        {
            if (enabled && !HasTargets) return;
            _isBedrockLaunchMode = enabled;
            if (persist && _context.Settings != null) _context.Settings.Set(HomeEditionKey, enabled ? "bedrock" : "java");
            RaiseStateProperties();
        }

        private void RefreshAll()
        {
            RefreshHomeBedrockPackages();
            var ignored = RefreshOfficialStatusAsync();
        }

        private void RefreshHomeBedrockPackages()
        {
            string selectedDir = _selectedHomeBedrock == null ? null : _selectedHomeBedrock.DirectoryPath;
            HomeBedrockPackages.Clear();
            try
            {
                foreach (BedrockPackageInfo package in _service.GetInstalledPackages()) HomeBedrockPackages.Add(package);
            }
            catch (Exception) { }
            try
            {
                foreach (BedrockGdkPackageInfo gdk in _service.GetInstalledGdkPackages())
                {
                    HomeBedrockPackages.Add(new BedrockPackageInfo
                    {
                        Version = gdk.Version,
                        Channel = gdk.Channel,
                        LoaderKind = gdk.LoaderKind,
                        LoaderVersion = gdk.LoaderVersion,
                        Architecture = gdk.LoaderKind == "levilamina" ? "LeviLamina" : (gdk.LoaderKind == "vanilla" ? "GDK" : "BLoader"),
                        DirectoryPath = gdk.DirectoryPath,
                        ExecutablePath = gdk.ExecutablePath,
                        IsGdkPackage = true,
                    });
                }
            }
            catch (Exception) { }

            if (_officialStatus != null && _officialStatus.HasOfficialStoreVersion)
            {
                HomeBedrockPackages.Insert(0, new BedrockPackageInfo
                {
                    Version = _officialStatus.Version,
                    Architecture = L.Versions.HomeBedrockOfficialBadge,
                    PackageFamilyName = _officialStatus.PackageFamilyName,
                    ApplicationId = _officialStatus.ApplicationId,
                    DirectoryPath = _officialStatus.InstallLocation,
                    IsOfficialStorePackage = true,
                });
            }

            _selectedHomeBedrock = null;
            if (selectedDir != null)
            {
                foreach (BedrockPackageInfo package in HomeBedrockPackages)
                {
                    if (string.Equals(package.DirectoryPath, selectedDir, StringComparison.OrdinalIgnoreCase)) { _selectedHomeBedrock = package; break; }
                }
            }
            if (_selectedHomeBedrock == null && HomeBedrockPackages.Count > 0) _selectedHomeBedrock = HomeBedrockPackages[0];
            if (!HasTargets && _isBedrockLaunchMode)
            {
                _isBedrockLaunchMode = false;
                if (_context.Settings != null) _context.Settings.Set(HomeEditionKey, "java");
            }
            RaisePropertyChanged("HomeBedrockPackages");
            RaisePropertyChanged("SelectedHomeBedrockPackage");
            RaisePropertyChanged("HasHomeBedrockPackages");
            RaiseStateProperties();
        }

        private async Task RefreshOfficialStatusAsync()
        {
            if (System.Threading.Interlocked.CompareExchange(ref _isOfficialRefreshing, 1, 0) != 0) return;
            try
            {
                OfficialBedrockStatus status = await _service.GetOfficialBedrockStatusAsync(CancellationToken.None).ConfigureAwait(false);
                _dispatcher.Post(() => { _officialStatus = status; RefreshHomeBedrockPackages(); });
            }
            catch (Exception) { }
            finally { System.Threading.Interlocked.Exchange(ref _isOfficialRefreshing, 0); }
        }

        private void OpenSettings()
        {
            BedrockPackageInfo package = SelectedHomeBedrockPackage ?? (HomeBedrockPackages.Count > 0 ? HomeBedrockPackages[0] : null);
            if (package == null)
            {
                _context.Notifications.Show(L.Versions.BedrockTitle, L.Plugin.NoPackageSelected);
                return;
            }
            var window = new Views.BedrockSettingsWindow
            {
                WindowStartupLocation = Avalonia.Controls.WindowStartupLocation.CenterOwner,
                DataContext = new BedrockSettingsViewModel(_context, _service, package)
            };
            var lifetime = Avalonia.Application.Current != null ? Avalonia.Application.Current.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime : null;
            if (lifetime != null && lifetime.MainWindow != null) window.Show(lifetime.MainWindow);
            else window.Show();
        }

        public async Task LaunchAsync(CancellationToken cancellationToken)
        {
            if (IsLaunching || IsPreparing) return;
            if (HomeBedrockPackages.Count == 0) RefreshHomeBedrockPackages();
            BedrockPackageInfo target = SelectedHomeBedrockPackage ?? (HomeBedrockPackages.Count > 0 ? HomeBedrockPackages[0] : null);
            if (target == null)
            {
                StatusText = L.Versions.BedrockNoLocalToLaunch;
                _context.Notifications.Show(L.Versions.BedrockTitle, StatusText);
                return;
            }

            IsLaunching = true;
            IsPreparing = true;
            StatusText = string.Empty;
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                try
                {
                    if (target.IsOfficialStorePackage)
                    {
                        bool launched = await _service.LaunchOfficialBedrockAsync(new OfficialBedrockStatus
                        {
                            HasOfficialStoreVersion = true,
                            Version = target.Version,
                            PackageFamilyName = target.PackageFamilyName,
                            ApplicationId = string.IsNullOrWhiteSpace(target.ApplicationId) ? "App" : target.ApplicationId,
                        }, linked.Token).ConfigureAwait(true);
                        if (!launched) throw new BedrockException(BedrockErrorCode.LaunchFailed, "Store launch rejected");
                    }
                    else
                    {
                        IProgress<string> stage = new Progress<string>(s => _dispatcher.Post(() => { if (IsPreparing) StatusText = FormatStage(s); }));
                        bool ok = await _service.LaunchLocalPackageWithSessionAsync(target, false, linked.Token, stage).ConfigureAwait(true);
                        if (!ok) throw new BedrockException(BedrockErrorCode.LaunchFailed, "Launch failed");
                    }
                    StatusText = string.Format(CultureInfo.CurrentCulture, L.Versions.HomeBedrockStarted, target.Version);
                    _context.Notifications.Show(L.Versions.BedrockTitle, StatusText);
                }
                catch (OperationCanceledException)
                {
                    StatusText = L.Ui.HomeLaunchCancelled;
                }
                catch (Exception ex)
                {
                    StatusText = FormatError(ex);
                    _context.Notifications.Show(L.Versions.BedrockTitle, StatusText);
                }
                finally
                {
                    IsPreparing = false;
                    IsLaunching = false;
                }
            }
        }

        private static string FormatStage(string stage)
        {
            switch (stage) { case "dependencies": return L.Versions.BedrockStageDependencies; case "register": return L.Versions.BedrockStageRegister; case "saves": return L.Versions.BedrockStageSaves; case "launch": return L.Versions.BedrockStageLaunch; default: return string.Empty; }
        }

        private static string FormatError(Exception exception)
        {
            BedrockException be = exception as BedrockException;
            if (be == null) return string.Format(CultureInfo.CurrentCulture, L.Versions.BedrockGenericErrorFormat, exception.Message);
            switch (be.Code)
            {
                case BedrockErrorCode.DeveloperModeRequired: return L.Versions.BedrockErrDevMode;
                case BedrockErrorCode.OfficialPackageConflict: return L.Versions.BedrockStatusConflict;
                case BedrockErrorCode.DependencyMissing: return string.Format(CultureInfo.CurrentCulture, L.Versions.BedrockErrDependency, be.Detail);
                case BedrockErrorCode.LaunchFailed: return string.Format(CultureInfo.CurrentCulture, L.Versions.BedrockErrLaunch, be.Detail);
                case BedrockErrorCode.DeploymentFailed: return string.Format(CultureInfo.CurrentCulture, L.Versions.BedrockErrDeploy, be.Detail);
                default: return string.Format(CultureInfo.CurrentCulture, L.Versions.BedrockGenericErrorFormat, be.Detail);
            }
        }

        private void RaiseStateProperties()
        {
            RaisePropertyChanged("IsActive");
            RaisePropertyChanged("HasTargets");
            RaisePropertyChanged("ToggleLabel");
            RaisePropertyChanged("LaunchLabel");
            RaisePropertyChanged("CurrentName");
            RaisePropertyChanged("CurrentLabel");
            RaisePropertyChanged("ListTitle");
            RaisePropertyChanged("EmptyText");
            RaisePropertyChanged("RefreshLabel");
        }
    }
}
