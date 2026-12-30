using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using MoonLauncher.Core.Game.Bedrock;
using MoonLauncher.ViewModels;
using MoonLauncher.ViewModels.Ui.Plugins;

namespace MoonLauncher.BedrockExtension.ViewModels
{
    public sealed class BedrockSettingsViewModel : ViewModelBase
    {
        private readonly IInProcessL1Context _context;
        private readonly IBedrockRuntimeService _service;
        private BedrockPackageInfo _package;
        private string _statusText = string.Empty;
        private bool _isSwitching;

        public BedrockSettingsViewModel(IInProcessL1Context context, IBedrockRuntimeService service, BedrockPackageInfo package)
        {
            _context = context;
            _service = service;
            _package = package;
        }

        public string Title { get { return L.Plugin.SettingsTitle; } }
        public string BedrockPackageTitle { get { return _package == null ? string.Empty : _package.Version; } }
        public string BedrockPackageKindText { get { return _package == null ? string.Empty : (_package.IsGdkPackage ? "GDK" : "UWP"); } }
        public string BedrockDirectoryGroupTitleText { get { return L.Versions.BedrockDirectoryGroupTitle; } }
        public string BedrockDirectoryPathText { get { return _package == null ? string.Empty : _package.DirectoryPath; } }
        public string OpenFolderLabel { get { return L.Plugin.OpenFolder; } }
        public bool ShowBedrockLoaderSwitch { get { return _package != null && _package.IsGdkPackage; } }
        public string BedrockLoaderGroupTitleText { get { return L.Versions.BedrockLoaderGroupTitle; } }
        public string BedrockVanillaLabel { get { return L.Versions.BedrockLoaderVanilla; } }
        public string BedrockAccountHintText
        {
            get
            {
                try
                {
                    var status = _service.Sessions == null ? null : _service.Sessions.GetStatus();
                    if (status != null && status.HasSession) return string.Format(CultureInfo.CurrentCulture, L.Versions.BedrockLoggedInFormat, status.Gamertag);
                }
                catch (Exception) { }
                return L.Versions.BedrockLoginHint;
            }
        }

        public string BedrockLoaderStatusText
        {
            get
            {
                if (_package == null) return string.Empty;
                string kind = string.IsNullOrEmpty(_package.LoaderKind) ? (_package.IsGdkPackage ? "bloader" : "vanilla") : _package.LoaderKind;
                string label = kind == "levilamina" ? "LeviLamina" : kind == "bloader" ? "BLoader" : L.Versions.BedrockLoaderVanilla;
                string text = string.IsNullOrEmpty(_package.LoaderVersion) ? label : label + " " + _package.LoaderVersion;
                return string.IsNullOrEmpty(_statusText) ? text : text + " · " + _statusText;
            }
        }

        public RelayCommand OpenBedrockFolderCommand
        {
            get
            {
                return new RelayCommand(() =>
                {
                    if (_package != null && !string.IsNullOrWhiteSpace(_package.DirectoryPath))
                    {
                        try { _context.Shell.OpenFolder(_package.DirectoryPath); } catch (Exception) { }
                    }
                }, null);
            }
        }

        public AsyncRelayCommand SwitchBedrockLoaderCommand
        {
            get
            {
                return new AsyncRelayCommand(p => SwitchLoaderAsync(p as string), p =>
                    !_isSwitching && _package != null && _package.IsGdkPackage && BedrockLoaderService.IsValidLoaderKind(p as string));
            }
        }

        private async Task SwitchLoaderAsync(string loaderKind)
        {
            if (_package == null || !BedrockLoaderService.IsValidLoaderKind(loaderKind)) return;
            _isSwitching = true;
            _statusText = L.Versions.BedrockStatusDownloading;
            RaiseLoaderProperties();
            try
            {
                BedrockPackageInfo updated = await _service.InstallLocalGdkLoaderAsync(_package, loaderKind, null, CancellationToken.None).ConfigureAwait(true);
                if (updated != null) _package = updated;
                _statusText = string.Format(CultureInfo.CurrentCulture, L.Versions.BedrockInstallOnlyDoneToast, _package.Version);
                _context.Notifications.Show(Title, _statusText);
            }
            catch (Exception ex)
            {
                _statusText = ex.Message;
            }
            finally
            {
                _isSwitching = false;
                RaiseLoaderProperties();
            }
        }

        private void RaiseLoaderProperties()
        {
            RaisePropertyChanged("BedrockLoaderStatusText");
            RaisePropertyChanged("SwitchBedrockLoaderCommand");
        }
    }
}
