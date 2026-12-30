using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using MoonLauncher.ViewModels;
using MoonLauncher.ViewModels.Ui.Plugins;
using MoonLauncher.RustMcExtension.Core;
using MoonLauncher.RustMcExtension.Views;

namespace MoonLauncher.RustMcExtension.ViewModels
{
    public sealed class RustMcLaunchModeViewModel : ViewModelBase, IInProcessL1LaunchMode
    {
        private const string LaunchModeKey = "home.rustmcLaunchMode";
        private readonly IInProcessL1Context _context;
        private readonly IRustMcRuntimeService _service;
        private RustMcLocalPackage _selected;
        private bool _isActive;
        private bool _isLaunching;
        private string _statusText = string.Empty;

        public RustMcLaunchModeViewModel(IInProcessL1Context context, IRustMcRuntimeService service)
        {
            _context = context;
            _service = service;
            RefreshPackages();
            bool saved = false;
            try { saved = _context.Settings != null && _context.Settings.GetBool(LaunchModeKey, false); } catch (Exception) { }
            _isActive = saved && HasTargets;
            ToggleCommand = new RelayCommand(ToggleMode, null);
            RefreshCommand = new RelayCommand(RefreshPackages, null);
            OpenSettingsCommand = new RelayCommand(OpenSettings, null);
        }

        public ObservableCollection<RustMcLocalPackage> HomeRustMcPackages { get; } = new ObservableCollection<RustMcLocalPackage>();
        public bool HasHomeRustMcPackages { get { return HomeRustMcPackages.Count > 0; } }
        public string HomeRustMcIconAsset { get { return "command_block.png"; } }
        public string HomeRustMcEmptyText { get { return L.Plugin.HomeEmpty; } }
        public string HomeRustMcRefreshText { get { return L.Plugin.Refresh; } }
        public ICommand RefreshHomeRustMcCommand { get { return RefreshCommand; } }

        public RustMcLocalPackage SelectedHomeRustMcPackage
        {
            get { return _selected; }
            set
            {
                if (ReferenceEquals(_selected, value)) return;
                _selected = value;
                RaisePropertyChanged("SelectedHomeRustMcPackage");
                RaiseStateProperties();
            }
        }

        public bool IsActive { get { return _isActive; } }
        public bool HasTargets { get { return HomeRustMcPackages.Count > 0; } }
        public string ToggleLabel { get { return IsActive ? L.Plugin.HomeJavaTab : L.Plugin.SectionLabel; } }
        public string ToolTip { get { return L.Plugin.HomeToolTip; } }
        public string LaunchLabel { get { return L.Plugin.HomeLaunchLabel; } }
        public string SwitchName { get { return L.Plugin.SectionLabel; } }
        public string SwitchIconUri { get { return "avares://MoonLauncher.Avalonia/Assets/Versions/command_block.png"; } }
        public void SetActive(bool active) { SetMode(active); }
        public string CurrentLabel { get { return L.Plugin.HomeCurrentLabel; } }
        public string CurrentName { get { return _selected != null ? _selected.Version : L.Plugin.SectionLabel; } }
        public string CurrentIconAsset { get { return "command_block.png"; } }
        public string ListTitle { get { return L.Plugin.HomeListTitle; } }
        public string EmptyText { get { return L.Plugin.HomeEmpty; } }
        public string RefreshLabel { get { return L.Plugin.Refresh; } }
        public object ListView { get; internal set; }
        public ICommand ToggleCommand { get; }
        public ICommand RefreshCommand { get; }
        public ICommand OpenSettingsCommand { get; }
        public string StatusText { get { return _statusText; } private set { _statusText = value ?? string.Empty; RaisePropertyChanged("StatusText"); } }
        public bool IsLaunching { get { return _isLaunching; } private set { _isLaunching = value; RaisePropertyChanged("IsLaunching"); } }

        public void RefreshLocalizedState()
        {
            RaiseStateProperties();
            RaisePropertyChanged("HomeRustMcEmptyText");
            RaisePropertyChanged("HomeRustMcRefreshText");
        }

        private void ToggleMode()
        {
            if (IsActive) SetMode(false);
            else
            {
                RefreshPackages();
                if (HasTargets) SetMode(true);
                else Notify(L.Plugin.NoLocalToLaunch);
            }
        }

        private void SetMode(bool enabled)
        {
            if (enabled && !HasTargets) return;
            _isActive = enabled;
            try { _context.Settings?.Set(LaunchModeKey, enabled); } catch (Exception) { }
            RaiseStateProperties();
        }

        public void RefreshPackages()
        {
            string selectedDir = _selected?.DirectoryPath;
            HomeRustMcPackages.Clear();
            try
            {
                foreach (RustMcLocalPackage pkg in _service.ListInstalled()) HomeRustMcPackages.Add(pkg);
            }
            catch (Exception) { }
            _selected = HomeRustMcPackages.FirstOrDefault(p => selectedDir != null && string.Equals(p.DirectoryPath, selectedDir, StringComparison.OrdinalIgnoreCase))
                ?? HomeRustMcPackages.FirstOrDefault();
            if (!HasTargets && _isActive) SetMode(false);
            RaisePropertyChanged("HomeRustMcPackages");
            RaisePropertyChanged("SelectedHomeRustMcPackage");
            RaisePropertyChanged("HasHomeRustMcPackages");
            RaiseStateProperties();
        }

        private void OpenSettings()
        {
            var window = new RustMcSettingsWindow
            {
                DataContext = new RustMcSettingsViewModel(_context, _service)
            };
            window.Show();
        }

        public async Task LaunchAsync(CancellationToken cancellationToken)
        {
            if (IsLaunching) return;
            if (HomeRustMcPackages.Count == 0) RefreshPackages();
            RustMcLocalPackage target = SelectedHomeRustMcPackage ?? HomeRustMcPackages.FirstOrDefault();
            if (target == null)
            {
                StatusText = L.Plugin.NoLocalToLaunch;
                Notify(StatusText);
                return;
            }
            IsLaunching = true;
            string lastStage = string.Empty;
            try
            {
                IProgress<string> stage = new SyncProgress(p =>
                {
                    lastStage = p;
                    StatusText = p;
                });
                bool ok = await _service.LaunchAutoAsync(target, stage, cancellationToken).ConfigureAwait(true);
                if (ok) Notify(lastStage);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                StatusText = string.Format(L.Plugin.ErrorLaunchFormat, ex.Message);
                Notify(StatusText);
            }
            finally
            {
                IsLaunching = false;
            }
        }

        private void Notify(string message)
        {
            try { _context.Notifications?.Show(L.Plugin.SectionLabel, message); } catch (Exception) { }
        }

        private sealed class SyncProgress : IProgress<string>
        {
            private readonly Action<string> _action;
            public SyncProgress(Action<string> action) { _action = action; }
            public void Report(string value) { _action(value); }
        }

        private void RaiseStateProperties()
        {
            RaisePropertyChanged("IsActive");
            RaisePropertyChanged("HasTargets");
            RaisePropertyChanged("ToggleLabel");
            RaisePropertyChanged("ToolTip");
            RaisePropertyChanged("LaunchLabel");
            RaisePropertyChanged("CurrentLabel");
            RaisePropertyChanged("CurrentName");
            RaisePropertyChanged("ListTitle");
            RaisePropertyChanged("EmptyText");
            RaisePropertyChanged("RefreshLabel");
        }
    }

    public sealed class RustMcSettingsViewModel : ViewModelBase
    {
        private readonly IInProcessL1Context _context;
        private readonly IRustMcRuntimeService _service;

        public RustMcSettingsViewModel(IInProcessL1Context context, IRustMcRuntimeService service)
        {
            _context = context;
            _service = service;
            OpenFolderCommand = new RelayCommand(() =>
            {
                try { _service.EnsureDirectories(); _context.Shell?.OpenFolder(_service.VersionsDirectory); } catch (Exception) { }
            }, null);
        }

        public string Title { get { return L.Plugin.SettingsTitle; } }
        public string DirectoryTitle { get { return L.Plugin.SettingsDirectoryTitle; } }
        public string DirectoryPath { get { return _service.VersionsDirectory; } }
        public string HintText { get { return L.Plugin.SettingsHint; } }
        public string OpenFolderLabel { get { return L.Plugin.OpenFolder; } }
        public ICommand OpenFolderCommand { get; }
    }
}
