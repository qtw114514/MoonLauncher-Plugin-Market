using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using MoonLauncher.Core.Accounts;

namespace MoonLauncher.Core.Game.Bedrock.Auth
{
    public sealed class BedrockSessionStatus
    {
        public bool HasSession { get; set; }
        public string Gamertag { get; set; } = string.Empty;
        public string Xuid { get; set; } = string.Empty;
        public long ExpiresAtUnix { get; set; }
    }

    public sealed class BedrockUnifiedLoginOutcome
    {
        public BedrockSessionStatus Status { get; set; }
        public bool JavaTokenAcquired { get; set; }
        public string JavaAccountName { get; set; } = string.Empty;
        public string JavaSyncError { get; set; } = string.Empty;
        internal MicrosoftAccount JavaAccount { get; set; }
    }

    public sealed class BedrockSessionManager
    {
        private readonly BedrockSessionAuthService _auth;
        private readonly BedrockSessionStore _store;
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
        private BedrockSisuCredential _credential;
        private BedrockXUserSession _session;
        private AccountService _accounts;
        private BedrockXUserSession _classicSession;
        private string _classicAccountId;
        private DateTime _classicFetchedUtc;

        public void AttachAccountService(AccountService accountService)
        {
            _accounts = accountService;
            if (_accounts != null) _accounts.SetExternalSessionRefreshHandler((account, ct) => RefreshJavaAccountAsync(account, ct));
        }

        public BedrockSessionManager(string storageRoot, BedrockSessionAuthService authService = null)
        {
            _store = new BedrockSessionStore(storageRoot);
            _auth = authService ?? new BedrockSessionAuthService();
        }

        public BedrockSessionStatus GetStatus()
        {
            if (_classicSession != null && DateTime.UtcNow - _classicFetchedUtc < TimeSpan.FromMinutes(20))
            {
                return new BedrockSessionStatus
                {
                    HasSession = true,
                    Gamertag = _classicSession.XblGamertag ?? string.Empty,
                    Xuid = _classicSession.XblXuid ?? string.Empty,
                    ExpiresAtUnix = DateTimeOffset.UtcNow.AddMinutes(20).ToUnixTimeSeconds(),
                };
            }

            EnsureLoaded();
            return new BedrockSessionStatus
            {
                HasSession = _credential != null,
                Gamertag = _credential?.Gamertag ?? string.Empty,
                Xuid = _credential?.Xuid ?? string.Empty,
                ExpiresAtUnix = _credential?.ExpiresAtUnix ?? 0,
            };
        }

        public async Task<bool> TrySyncFromJavaAccountAsync(CancellationToken cancellationToken)
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                return await SyncFromJavaLockedAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }
        }

        private async Task<bool> SyncFromJavaLockedAsync(CancellationToken cancellationToken)
        {
            if (_accounts == null) return false;
            MicrosoftAccount account = _accounts.SelectedAccount as MicrosoftAccount;
            if (account == null || string.IsNullOrEmpty(account.RefreshToken) || string.Equals(account.RefreshToken, AccountService.ExternalSessionRefreshMarker, StringComparison.Ordinal))
            {
                foreach (var item in _accounts.Store.List())
                {
                    var ms = item as MicrosoftAccount;
                    if (ms != null && !string.IsNullOrEmpty(ms.RefreshToken) && !string.Equals(ms.RefreshToken, AccountService.ExternalSessionRefreshMarker, StringComparison.Ordinal)) { account = ms; break; }
                }
            }

            if (account == null || string.IsNullOrEmpty(account.RefreshToken) || string.Equals(account.RefreshToken, AccountService.ExternalSessionRefreshMarker, StringComparison.Ordinal)) return false;
            if (_classicSession != null && string.Equals(_classicAccountId, account.Id, StringComparison.Ordinal) && DateTime.UtcNow - _classicFetchedUtc < TimeSpan.FromMinutes(20)) return true;

            string msa = await _accounts.GetFreshMicrosoftAccessTokenAsync(account, cancellationToken).ConfigureAwait(false);
            BedrockXUserSession session = await _auth.BuildClassicSessionFromMsaAsync(msa, cancellationToken).ConfigureAwait(false);
            _classicSession = session;
            _classicAccountId = account.Id;
            _classicFetchedUtc = DateTime.UtcNow;
            return true;
        }

        public async Task<BedrockUnifiedLoginOutcome> LoginAsync(Func<BedrockDeviceCodePrompt, Task> onDeviceCode, IProgress<double> progress, CancellationToken cancellationToken)
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                BedrockDeviceCodePrompt prompt = await _auth.StartDeviceCodeAsync(cancellationToken).ConfigureAwait(false);
                if (onDeviceCode != null) await onDeviceCode(prompt).ConfigureAwait(false);
                BedrockLoginResult result = await _auth.CompleteDeviceCodeAsync(prompt, progress, cancellationToken).ConfigureAwait(false);
                _credential = result.Credential;
                _session = result.Session;
                _store.Save(_credential);
            }
            finally
            {
                _gate.Release();
            }

            return await FinishLoginAndJavaSyncAsync(cancellationToken).ConfigureAwait(false);
        }

        public async Task<BedrockUnifiedLoginOutcome> LoginFromMsaTokenAsync(string msaToken, CancellationToken cancellationToken)
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                BedrockLoginResult result = await _auth.BuildSessionFromMsaTokenAsync(msaToken, cancellationToken).ConfigureAwait(false);
                _credential = result.Credential;
                _session = result.Session;
                _store.Save(_credential);
            }
            finally
            {
                _gate.Release();
            }

            return await FinishLoginAndJavaSyncAsync(cancellationToken).ConfigureAwait(false);
        }

        public async Task<BedrockXUserSession> GetActiveSessionAsync(CancellationToken cancellationToken)
        {
            Exception javaFailure = null;
            try
            {
                if (await TrySyncFromJavaAccountAsync(cancellationToken).ConfigureAwait(false) && _classicSession != null) return _classicSession;
            }
            catch (Exception ex) when (!(ex is OperationCanceledException) || !cancellationToken.IsCancellationRequested)
            {
                javaFailure = ex;
            }

            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                EnsureLoaded();
                long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                if (_credential == null || _credential.ExpiresAtUnix <= now + 120)
                {
                    throw new BedrockException(BedrockErrorCode.BedrockLoginRequired, javaFailure == null ? null : javaFailure.Message);
                }

                if (_session == null || string.IsNullOrEmpty(_session.MultiplayerToken))
                {
                    BedrockLoginResult renewed = await _auth.RenewFromCredentialAsync(_credential, cancellationToken).ConfigureAwait(false);
                    _session = renewed.Session;
                    _credential = renewed.Credential;
                    _store.Save(_credential);
                }

                return _session;
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task RefreshJavaAccountAsync(MicrosoftAccount account, CancellationToken cancellationToken)
        {
            if (account == null) throw new ArgumentNullException("account");
            BedrockXUserSession session = await GetActiveSessionAsync(cancellationToken).ConfigureAwait(false);
            EnsureLoaded();
            BedrockJavaTokenResult java = await _auth.TryAcquireJavaTokenAsync(_credential, cancellationToken).ConfigureAwait(false);
            ApplyJavaToken(account, java, _credential);
        }

        public async Task<bool> TryRefreshJavaAccountAsync(MicrosoftAccount account, CancellationToken cancellationToken)
        {
            try { await RefreshJavaAccountAsync(account, cancellationToken).ConfigureAwait(false); return true; }
            catch (Exception) { return false; }
        }

        private async Task<BedrockUnifiedLoginOutcome> FinishLoginAndJavaSyncAsync(CancellationToken cancellationToken)
        {
            var outcome = new BedrockUnifiedLoginOutcome { Status = GetStatus() };
            try
            {
                BedrockJavaTokenResult java = await _auth.TryAcquireJavaTokenAsync(_credential, cancellationToken).ConfigureAwait(false);
                outcome.JavaTokenAcquired = true;
                outcome.JavaAccountName = java.ProfileName;
                var account = new MicrosoftAccount
                {
                    Xuid = _credential.Xuid,
                    UserName = java.ProfileName,
                    RefreshToken = AccountService.ExternalSessionRefreshMarker,
                };
                ApplyJavaToken(account, java, _credential);
                outcome.JavaAccount = account;
                if (_accounts != null)
                {
                    MicrosoftAccount existing = null;
                    foreach (var item in _accounts.Store.List())
                    {
                        var ms = item as MicrosoftAccount;
                        if (ms == null) continue;
                        if ((!string.IsNullOrEmpty(ms.Xuid) && string.Equals(ms.Xuid, _credential.Xuid, StringComparison.Ordinal)) || string.Equals(ms.UserName, java.ProfileName, StringComparison.OrdinalIgnoreCase)) { existing = ms; break; }
                    }

                    if (existing != null && !string.IsNullOrEmpty(existing.RefreshToken) && !string.Equals(existing.RefreshToken, AccountService.ExternalSessionRefreshMarker, StringComparison.Ordinal))
                    {
                        _accounts.SelectedAccount = existing;
                        outcome.JavaAccountName = existing.UserName;
                    }
                    else
                    {
                        _accounts.SaveInteractiveLogin(account);
                        foreach (var item in _accounts.Store.List()) if (ReferenceEquals(item, account)) { _accounts.SelectedAccount = item; break; }
                    }
                }
            }
            catch (Exception ex)
            {
                outcome.JavaSyncError = ex.Message;
            }

            return outcome;
        }

        private static void ApplyJavaToken(MicrosoftAccount account, BedrockJavaTokenResult java, BedrockSisuCredential credential)
        {
            string id = (java.ProfileUuid ?? string.Empty).Replace("-", string.Empty).ToLowerInvariant();
            string dashed = id.Length == 32 ? id.Substring(0, 8) + "-" + id.Substring(8, 4) + "-" + id.Substring(12, 4) + "-" + id.Substring(16, 4) + "-" + id.Substring(20, 12) : java.ProfileUuid;
            account.AccessToken = java.AccessToken;
            account.UserName = java.ProfileName;
            account.Uuid = dashed;
            account.ExpiresAtUtc = DateTime.UtcNow.AddSeconds(java.ExpiresInSeconds > 0 ? java.ExpiresInSeconds : 3600);
            account.Xuid = credential?.Xuid ?? account.Xuid;
            account.RefreshToken = AccountService.ExternalSessionRefreshMarker;
        }

        private void EnsureLoaded() { if (_credential == null) _credential = _store.Load(); }
    }
}
