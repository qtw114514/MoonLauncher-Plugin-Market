using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MoonLauncher.Core.Json;

namespace MoonLauncher.Core.Game.Bedrock.Auth
{
    public sealed class BedrockSessionAuthService : IDisposable
    {
        private const string AndroidClientId = "0000000048183522";
        private const string AndroidScope = "service::user.auth.xboxlive.com::MBI_SSL";
        private const string AndroidUserAgent = "XAL Android 2025.04.20250326.000";
        private const string XboxLiveRelyingParty = "http://xboxlive.com";
        private const string PlayFabRelyingParty = "https://b980a380.minecraft.playfabapi.com/";
        private const string MultiplayerRelyingParty = "https://multiplayer.minecraft.net/";
        private const string RealmsRelyingParty = "https://pocket.realms.minecraft.net/";
        private const string LicensingRelyingParty = "http://licensing.xboxlive.com";
        private const string JavaRelyingParty = "rp://api.minecraftservices.com/";
        private readonly HttpClient _httpClient;
        private readonly bool _ownsHttpClient;

        public BedrockSessionAuthService(HttpClient httpClient = null)
        {
            _ownsHttpClient = httpClient == null;
            _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        }

        public void Dispose()
        {
            if (_ownsHttpClient)
            {
                _httpClient.Dispose();
            }
        }

        public async Task<BedrockDeviceCodePrompt> StartDeviceCodeAsync(CancellationToken cancellationToken)
        {
            var form = new Dictionary<string, string>
            {
                { "client_id", AndroidClientId },
                { "scope", AndroidScope },
                { "response_type", "device_code" }
            };
            using (HttpResponseMessage response = await SendWithRetryAsync(HttpMethod.Post, "https://login.live.com/oauth20_connect.srf", () => new FormUrlEncodedContent(form), false, null, null, cancellationToken).ConfigureAwait(false))
            {
                string text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                JNode root = JNode.Parse(text);
                string error = ReadString(root, "error");
                string description = ReadString(root, "error_description");
                if (!response.IsSuccessStatusCode || !string.IsNullOrEmpty(error))
                {
                    throw new InvalidOperationException(!string.IsNullOrEmpty(description) ? description : (error ?? ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture)));
                }
                string deviceCode = ReadString(root, "device_code");
                if (string.IsNullOrWhiteSpace(deviceCode))
                {
                    throw new InvalidOperationException(description ?? "Missing device_code.");
                }
                int interval = ReadInt(root, "interval", 5);
                if (interval < 1 || interval > 60)
                {
                    interval = 5;
                }
                return new BedrockDeviceCodePrompt
                {
                    UserCode = ReadString(root, "user_code") ?? string.Empty,
                    VerificationUri = ReadString(root, "verification_uri") ?? "https://www.microsoft.com/link",
                    DeviceCode = deviceCode,
                    ExpiresInSeconds = ReadInt(root, "expires_in", 900),
                    IntervalSeconds = interval
                };
            }
        }

        public async Task<BedrockLoginResult> CompleteDeviceCodeAsync(BedrockDeviceCodePrompt prompt, IProgress<double> progress, CancellationToken cancellationToken)
        {
            if (prompt == null)
            {
                throw new ArgumentNullException(nameof(prompt));
            }
            int interval = prompt.IntervalSeconds < 1 ? 5 : prompt.IntervalSeconds;
            int lifetime = prompt.ExpiresInSeconds > 0 ? prompt.ExpiresInSeconds : 900;
            DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(lifetime);
            DateTimeOffset started = DateTimeOffset.UtcNow;
            while (DateTimeOffset.UtcNow < deadline)
            {
                await Task.Delay(TimeSpan.FromSeconds(interval), cancellationToken).ConfigureAwait(false);
                double fraction = Math.Min(1.0, Math.Max(0.0, (DateTimeOffset.UtcNow - started).TotalSeconds / lifetime));
                if (progress != null)
                {
                    progress.Report(fraction * 40.0);
                }
                var form = new Dictionary<string, string>
                {
                    { "client_id", AndroidClientId },
                    { "device_code", prompt.DeviceCode },
                    { "grant_type", "urn:ietf:params:oauth:grant-type:device_code" }
                };
                JNode root;
                using (var response = await SendWithRetryAsync(HttpMethod.Post, "https://login.live.com/oauth20_token.srf", () => new FormUrlEncodedContent(form), false, null, null, cancellationToken).ConfigureAwait(false))
                {
                    root = JNode.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                }
                string error = ReadString(root, "error");
                if (error == "authorization_pending")
                {
                    continue;
                }
                if (error == "slow_down")
                {
                    interval = Math.Min(60, interval + 5);
                    continue;
                }
                if (!string.IsNullOrWhiteSpace(error))
                {
                    throw new InvalidOperationException(ReadString(root, "error_description") ?? error);
                }
                string accessToken = ReadString(root, "access_token");
                if (string.IsNullOrWhiteSpace(accessToken))
                {
                    throw new InvalidOperationException("Missing access_token.");
                }
                for (int attempt = 1; ; attempt++)
                {
                    try
                    {
                        return await BuildSessionAsync(accessToken, progress, cancellationToken).ConfigureAwait(false);
                    }
                    catch (HttpRequestException)
                    {
                        if (attempt >= 3) throw;
                        await Task.Delay(TimeSpan.FromSeconds(1.5 * attempt), cancellationToken).ConfigureAwait(false);
                    }
                }
            }
            throw new TimeoutException("Microsoft device code expired.");
        }

        public Task<BedrockLoginResult> BuildSessionFromMsaTokenAsync(string msaAccessToken, CancellationToken cancellationToken, string appId = null, string accessTokenPrefix = null)
        {
            return BuildSessionAsync(msaAccessToken, null, cancellationToken, appId, accessTokenPrefix);
        }

        public async Task<BedrockXUserSession> BuildClassicSessionFromMsaAsync(string msaAccessToken, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(msaAccessToken)) throw new ArgumentException("MSA access token is required.", nameof(msaAccessToken));
            using (ECDsa proofKey = CreateProofKey(out byte[] privateBlob))
            {
                string jwk = CreateJwk(proofKey.ExportParameters(true));
                string deviceBody = "{\"RelyingParty\":\"http://auth.xboxlive.com\",\"TokenType\":\"JWT\",\"Properties\":{\"AuthMethod\":\"ProofOfPossession\",\"Id\":" + BedrockXUserSession.Quote(Guid.NewGuid().ToString()) + ",\"DeviceType\":\"Win32\",\"Version\":\"10.0.22631\",\"ProofKey\":" + jwk + "}}";
                string deviceToken = RequireString(JNode.Parse(await PostSignedJsonAsync("https://device.auth.xboxlive.com/device/authenticate", deviceBody, proofKey, cancellationToken).ConfigureAwait(false)), "Token");

                string userBody = "{\"RelyingParty\":\"http://auth.xboxlive.com\",\"TokenType\":\"JWT\",\"Properties\":{\"AuthMethod\":\"RPS\",\"SiteName\":\"user.auth.xboxlive.com\",\"RpsTicket\":" + BedrockXUserSession.Quote("d=" + msaAccessToken) + "}}";
                string userToken = RequireString(JNode.Parse(await PostSignedJsonAsync("https://user.auth.xboxlive.com/user/authenticate", userBody, proofKey, cancellationToken).ConfigureAwait(false)), "Token");

                XboxToken xbl = await GetClassicXstsAsync("http://xboxlive.com", userToken, deviceToken, jwk, proofKey, cancellationToken).ConfigureAwait(false);
                XboxToken pf = await GetClassicXstsAsync(PlayFabRelyingParty, userToken, deviceToken, jwk, proofKey, cancellationToken).ConfigureAwait(false);
                XboxToken mp = await GetClassicXstsAsync(MultiplayerRelyingParty, userToken, deviceToken, jwk, proofKey, cancellationToken).ConfigureAwait(false);
                XboxToken rm = await GetClassicXstsAsync(RealmsRelyingParty, userToken, deviceToken, jwk, proofKey, cancellationToken).ConfigureAwait(false);
                XboxToken lic = await TryClassicXstsAsync(LicensingRelyingParty, userToken, deviceToken, jwk, proofKey, cancellationToken).ConfigureAwait(false);

                return new BedrockXUserSession
                {
                    EccPrivateBlobBase64 = Convert.ToBase64String(privateBlob),
                    XblXuid = xbl.Xuid,
                    XblGamertag = string.IsNullOrEmpty(xbl.Gamertag) ? xbl.Xuid : xbl.Gamertag,
                    XblToken = xbl.Token,
                    XblUhs = xbl.Uhs,
                    XblTokenExpiryEpoch = xbl.Expiry,
                    SisuToken = pf.Token,
                    SisuUhs = pf.Uhs,
                    SisuRelyingParty = PlayFabRelyingParty,
                    SisuExpiryEpoch = pf.Expiry,
                    MultiplayerToken = mp.Token,
                    MultiplayerUhs = mp.Uhs,
                    MultiplayerRelyingParty = MultiplayerRelyingParty,
                    MultiplayerExpiryEpoch = mp.Expiry,
                    RealmsToken = rm.Token,
                    RealmsUhs = rm.Uhs,
                    RealmsRelyingParty = RealmsRelyingParty,
                    RealmsExpiryEpoch = rm.Expiry,
                    LicensingToken = lic == null ? null : lic.Token,
                    LicensingUhs = lic == null ? null : lic.Uhs,
                    LicensingRelyingParty = lic == null ? null : LicensingRelyingParty,
                    LicensingExpiryEpoch = lic == null ? null : lic.Expiry,
                    AgeGroup = string.IsNullOrEmpty(xbl.AgeGroup) ? "adult" : xbl.AgeGroup,
                    Privileges = string.IsNullOrEmpty(xbl.Privileges) ? "185 254 255" : xbl.Privileges,
                };
            }
        }

        private async Task<XboxToken> TryClassicXstsAsync(string relyingParty, string userToken, string deviceToken, string jwk, ECDsa proofKey, CancellationToken cancellationToken)
        {
            try { return await GetClassicXstsAsync(relyingParty, userToken, deviceToken, jwk, proofKey, cancellationToken).ConfigureAwait(false); }
            catch (Exception) when (!cancellationToken.IsCancellationRequested) { return null; }
        }

        private async Task<XboxToken> GetClassicXstsAsync(string relyingParty, string userToken, string deviceToken, string jwk, ECDsa proofKey, CancellationToken cancellationToken)
        {
            string body = "{\"RelyingParty\":" + BedrockXUserSession.Quote(relyingParty) + ",\"TokenType\":\"JWT\",\"Properties\":{\"SandboxId\":\"RETAIL\",\"UserTokens\":[" + BedrockXUserSession.Quote(userToken) + "],\"DeviceToken\":" + BedrockXUserSession.Quote(deviceToken) + ",\"ProofKey\":" + jwk + "}}";
            string text = await PostSignedJsonAsync("https://xsts.auth.xboxlive.com/xsts/authorize", body, proofKey, cancellationToken).ConfigureAwait(false);
            return ParseXboxToken(JNode.Parse(text), relyingParty);
        }

        public async Task<BedrockLoginResult> RenewFromCredentialAsync(BedrockSisuCredential credential, CancellationToken cancellationToken)
        {
            if (credential == null)
            {
                throw new ArgumentNullException(nameof(credential));
            }
            using (ECDsa proofKey = RestoreProofKey(credential.ProofPrivateBlobBase64))
            {
                BedrockXUserSession session = await BuildServiceTokensAsync(credential, proofKey, cancellationToken).ConfigureAwait(false);
                long minimum = MinEpoch(credential.IdentityExpiry, session.XblTokenExpiryEpoch, session.SisuExpiryEpoch, session.MultiplayerExpiryEpoch, session.RealmsExpiryEpoch, session.LicensingExpiryEpoch);
                if (minimum > 0)
                {
                    credential.ExpiresAtUnix = minimum;
                }
                return new BedrockLoginResult { Session = session, Credential = credential };
            }
        }

        public async Task<BedrockJavaTokenResult> TryAcquireJavaTokenAsync(BedrockSisuCredential credential, CancellationToken cancellationToken)
        {
            if (credential == null)
            {
                throw new ArgumentNullException(nameof(credential));
            }
            XboxToken xsts;
            using (ECDsa proofKey = RestoreProofKey(credential.ProofPrivateBlobBase64))
            {
                xsts = await GetXstsAsync(credential.DeviceToken, credential.SisuTitleToken, credential.SisuUserToken, JavaRelyingParty, proofKey, cancellationToken).ConfigureAwait(false);
            }
            string loginBody = "{\"identityToken\":" + BedrockXUserSession.Quote("XBL3.0 x=" + xsts.Uhs + ";" + xsts.Token) + ",\"ensureLegacyEnabled\":true}";
            string loginText = await SendJsonAsync("https://api.minecraftservices.com/authentication/login_with_xbox", loginBody, cancellationToken).ConfigureAwait(false);
            JNode loginRoot = JNode.Parse(loginText);
            string accessToken = ReadString(loginRoot, "access_token");
            if (string.IsNullOrWhiteSpace(accessToken))
            {
                throw new InvalidOperationException("Missing Java access_token.");
            }
            using (HttpResponseMessage response = await SendWithRetryAsync(HttpMethod.Get, "https://api.minecraftservices.com/minecraft/profile", null, false, null, null, cancellationToken, request =>
            {
                request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + accessToken);
                request.Headers.TryAddWithoutValidation("User-Agent", AndroidUserAgent);
            }).ConfigureAwait(false))
            {
                string profileText = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    throw new InvalidOperationException("Minecraft profile request failed: " + ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture));
                }
                JNode profile = JNode.Parse(profileText);
                return new BedrockJavaTokenResult
                {
                    AccessToken = accessToken,
                    TokenType = ReadString(loginRoot, "token_type") ?? string.Empty,
                    ExpiresInSeconds = ReadInt(loginRoot, "expires_in", 86400),
                    ProfileName = ReadString(profile, "name") ?? string.Empty,
                    ProfileUuid = ReadString(profile, "id") ?? string.Empty
                };
            }
        }

        private async Task<BedrockLoginResult> BuildSessionAsync(string msaToken, IProgress<double> progress, CancellationToken cancellationToken, string appId = null, string accessTokenPrefix = null)
        {
            if (string.IsNullOrWhiteSpace(msaToken))
            {
                throw new ArgumentException("MSA access token is required.", nameof(msaToken));
            }
            using (ECDsa proofKey = CreateProofKey(out byte[] privateBlob))
            {
                string jwk = CreateJwk(proofKey.ExportParameters(true));
                string deviceBody = "{\"RelyingParty\":\"http://auth.xboxlive.com\",\"TokenType\":\"JWT\",\"Properties\":{\"AuthMethod\":\"ProofOfPossession\",\"Id\":" + BedrockXUserSession.Quote(Guid.NewGuid().ToString()) + ",\"DeviceType\":\"Android\",\"Version\":\"13\",\"ProofKey\":" + jwk + "}}";
                JNode deviceRoot = JNode.Parse(await PostSignedJsonAsync("https://device.auth.xboxlive.com/device/authenticate", deviceBody, proofKey, cancellationToken).ConfigureAwait(false));
                string deviceToken = RequireString(deviceRoot, "Token");
                string deviceExpiry = ParseExpiry(ReadString(deviceRoot, "NotAfter"));
                if (progress != null) progress.Report(45.0);

                string sisuBody = "{\"AccessToken\":" + BedrockXUserSession.Quote((string.IsNullOrEmpty(accessTokenPrefix) ? "t=" : accessTokenPrefix) + msaToken) + ",\"AppId\":" + BedrockXUserSession.Quote(string.IsNullOrWhiteSpace(appId) ? AndroidClientId : appId) + ",\"DeviceToken\":" + BedrockXUserSession.Quote(deviceToken) + ",\"ProofKey\":" + jwk + ",\"RelyingParty\":" + BedrockXUserSession.Quote(XboxLiveRelyingParty) + ",\"Sandbox\":\"RETAIL\",\"SiteName\":\"user.auth.xboxlive.com\",\"UseModernGamertag\":true}";
                JNode sisuRoot = JNode.Parse(await PostSignedJsonAsync("https://sisu.xboxlive.com/authorize", sisuBody, proofKey, cancellationToken).ConfigureAwait(false));
                JNode authNode = sisuRoot["AuthorizationToken"];
                if (authNode == null) throw new InvalidOperationException("SISU response missing AuthorizationToken.");
                XboxToken identity = ParseXboxToken(authNode, "AuthorizationToken");
                if (string.IsNullOrWhiteSpace(identity.Xuid)) throw new InvalidOperationException("SISU identity missing XUID.");
                XboxToken user = ParseSisuTicket(sisuRoot, "UserToken");
                XboxToken title = ParseSisuTicket(sisuRoot, "TitleToken");
                var credential = new BedrockSisuCredential
                {
                    ProofPrivateBlobBase64 = Convert.ToBase64String(privateBlob),
                    DeviceToken = deviceToken,
                    SisuUserToken = user.Token,
                    SisuTitleToken = title.Token,
                    Xuid = identity.Xuid,
                    Gamertag = string.IsNullOrWhiteSpace(identity.Gamertag) ? identity.Xuid : identity.Gamertag,
                    IdentityToken = identity.Token,
                    IdentityUhs = identity.Uhs,
                    IdentityExpiry = identity.Expiry,
                    AgeGroup = identity.AgeGroup,
                    Privileges = identity.Privileges,
                    ExpiresAtUnix = MinEpoch(deviceExpiry, user.Expiry, title.Expiry, identity.Expiry)
                };
                if (progress != null) progress.Report(70.0);
                BedrockXUserSession session = await BuildServiceTokensAsync(credential, proofKey, cancellationToken).ConfigureAwait(false);
                if (progress != null) progress.Report(100.0);
                return new BedrockLoginResult { Session = session, Credential = credential };
            }
        }

        private async Task<BedrockXUserSession> BuildServiceTokensAsync(BedrockSisuCredential credential, ECDsa proofKey, CancellationToken cancellationToken)
        {
            XboxToken playFab = await GetXstsAsync(credential.DeviceToken, credential.SisuTitleToken, credential.SisuUserToken, PlayFabRelyingParty, proofKey, cancellationToken).ConfigureAwait(false);
            XboxToken multiplayer = await GetXstsAsync(credential.DeviceToken, credential.SisuTitleToken, credential.SisuUserToken, MultiplayerRelyingParty, proofKey, cancellationToken).ConfigureAwait(false);
            XboxToken realms = await GetXstsAsync(credential.DeviceToken, credential.SisuTitleToken, credential.SisuUserToken, RealmsRelyingParty, proofKey, cancellationToken).ConfigureAwait(false);
            XboxToken licensing = null;
            try
            {
                licensing = await GetXstsAsync(credential.DeviceToken, credential.SisuTitleToken, credential.SisuUserToken, LicensingRelyingParty, proofKey, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception)
            {
            }
            return new BedrockXUserSession
            {
                EccPrivateBlobBase64 = credential.ProofPrivateBlobBase64,
                XblXuid = credential.Xuid,
                XblGamertag = credential.Gamertag,
                XblToken = credential.IdentityToken,
                XblUhs = credential.IdentityUhs,
                XblTokenExpiryEpoch = credential.IdentityExpiry,
                SisuToken = playFab.Token,
                SisuUhs = playFab.Uhs,
                SisuRelyingParty = PlayFabRelyingParty,
                SisuExpiryEpoch = playFab.Expiry,
                MultiplayerToken = multiplayer.Token,
                MultiplayerUhs = multiplayer.Uhs,
                MultiplayerRelyingParty = MultiplayerRelyingParty,
                MultiplayerExpiryEpoch = multiplayer.Expiry,
                RealmsToken = realms.Token,
                RealmsUhs = realms.Uhs,
                RealmsRelyingParty = RealmsRelyingParty,
                RealmsExpiryEpoch = realms.Expiry,
                LicensingToken = licensing == null ? string.Empty : licensing.Token,
                LicensingUhs = licensing == null ? string.Empty : licensing.Uhs,
                LicensingRelyingParty = licensing == null ? string.Empty : LicensingRelyingParty,
                LicensingExpiryEpoch = licensing == null ? string.Empty : licensing.Expiry,
                AgeGroup = credential.AgeGroup,
                Privileges = credential.Privileges
            };
        }

        private async Task<XboxToken> GetXstsAsync(string deviceToken, string titleToken, string userToken, string relyingParty, ECDsa proofKey, CancellationToken cancellationToken)
        {
            string body = "{\"RelyingParty\":" + BedrockXUserSession.Quote(relyingParty) + ",\"TokenType\":\"JWT\",\"Properties\":{\"SandboxId\":\"RETAIL\",\"DeviceToken\":" + BedrockXUserSession.Quote(deviceToken) + ",\"TitleToken\":" + BedrockXUserSession.Quote(titleToken) + ",\"UserTokens\":[" + BedrockXUserSession.Quote(userToken) + "]}}";
            JNode root = JNode.Parse(await PostSignedJsonAsync("https://xsts.auth.xboxlive.com/xsts/authorize", body, proofKey, cancellationToken).ConfigureAwait(false));
            return ParseXboxToken(root, relyingParty);
        }

        private async Task<HttpResponseMessage> SendWithRetryAsync(HttpMethod method, string url, Func<HttpContent> contentFactory, bool signedRequest, ECDsa proofKey, string jsonBody, CancellationToken cancellationToken, Action<HttpRequestMessage> configureRequest = null)
        {
            for (int attempt = 1; attempt <= 4; attempt++)
            {
                HttpResponseMessage response = null;
                try
                {
                    using (var request = new HttpRequestMessage(method, url))
                    {
                        if (contentFactory != null)
                        {
                            request.Content = contentFactory();
                        }
                        if (signedRequest)
                        {
                            byte[] bodyBytes = Encoding.UTF8.GetBytes(jsonBody);
                            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                            request.Headers.TryAddWithoutValidation("User-Agent", AndroidUserAgent);
                            request.Headers.TryAddWithoutValidation("X-Xbl-Contract-Version", "1");
                            request.Headers.TryAddWithoutValidation("Signature", CreateSignature(new Uri(url), bodyBytes, proofKey));
                        }
                        if (configureRequest != null)
                        {
                            configureRequest(request);
                        }
                        response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
                    }
                    if (IsRetryableStatus(response.StatusCode) && attempt < 4)
                    {
                        response.Dispose();
                        await Task.Delay(600 * attempt, cancellationToken).ConfigureAwait(false);
                        continue;
                    }
                    return response;
                }
                catch (HttpRequestException)
                {
                    if (response != null)
                    {
                        response.Dispose();
                    }
                    if (attempt == 4)
                    {
                        throw;
                    }
                    await Task.Delay(600 * attempt, cancellationToken).ConfigureAwait(false);
                }
            }
            throw new InvalidOperationException("Unreachable retry state.");
        }

        private static bool IsRetryableStatus(HttpStatusCode statusCode)
        {
            int code = (int)statusCode;
            return code == 408 || code == 429 || code == 500 || code == 502 || code == 503 || code == 504;
        }

        private async Task<string> PostSignedJsonAsync(string url, string body, ECDsa proofKey, CancellationToken cancellationToken)
        {
            using (HttpResponseMessage response = await SendWithRetryAsync(HttpMethod.Post, url, () => new ByteArrayContent(Encoding.UTF8.GetBytes(body)), true, proofKey, body, cancellationToken).ConfigureAwait(false))
            {
                string text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    string message = text;
                    try
                    {
                        JNode root = JNode.Parse(text);
                        message = ReadString(root, "Message") ?? ReadString(root, "message") ?? ReadString(root, "error_description") ?? ReadString(root, "error") ?? text;
                    }
                    catch (FormatException)
                    {
                    }
                    throw new InvalidOperationException("Xbox request failed " + ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture) + ": " + message);
                }
                return text;
            }
        }

        private async Task<string> SendJsonAsync(string url, string body, CancellationToken cancellationToken)
        {
            using (HttpResponseMessage response = await SendWithRetryAsync(HttpMethod.Post, url, () =>
            {
                var content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
                content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                return content;
            }, false, null, null, cancellationToken, request => request.Headers.TryAddWithoutValidation("User-Agent", AndroidUserAgent)).ConfigureAwait(false))
            {
                string text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    throw new InvalidOperationException("HTTP request failed " + ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture) + ": " + text);
                }
                return text;
            }
        }

        private static XboxToken ParseSisuTicket(JNode sisu, string name)
        {
            JNode node = sisu[name];
            if (node == null) throw new InvalidOperationException("SISU response missing " + name + ".");
            return new XboxToken(RequireString(node, "Token"), string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, ParseExpiry(ReadString(node, "NotAfter")));
        }

        private static XboxToken ParseXboxToken(JNode response, string serviceName)
        {
            JNode xui = response["DisplayClaims"] == null ? null : response["DisplayClaims"]["xui"];
            JNode claims = xui != null && xui.Count > 0 ? xui.Get(0) : null;
            if (claims == null) throw new InvalidOperationException(serviceName + " response missing DisplayClaims.xui.");
            string xuid = ReadString(claims, "xid");
            if (string.IsNullOrEmpty(xuid)) xuid = ReadString(claims, "xuid");
            string gamertag = ReadString(claims, "gtg");
            if (string.IsNullOrEmpty(gamertag)) gamertag = ReadString(claims, "gamertag");
            return new XboxToken(
                RequireString(response, "Token"),
                RequireString(claims, "uhs"),
                xuid ?? string.Empty,
                gamertag ?? string.Empty,
                ReadString(claims, "agg") ?? string.Empty,
                ReadString(claims, "prv") ?? string.Empty,
                ParseExpiry(ReadString(response, "NotAfter")));
        }

        internal static ECDsa CreateProofKey(out byte[] privateBlob)
        {
            ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            ECParameters parameters = key.ExportParameters(true);
            if (parameters.Q.X == null || parameters.Q.X.Length != 32 || parameters.Q.Y == null || parameters.Q.Y.Length != 32 || parameters.D == null || parameters.D.Length != 32)
            {
                key.Dispose();
                throw new CryptographicException("P-256 proof key export failed.");
            }
            privateBlob = new byte[104];
            privateBlob[0] = 0x45;
            privateBlob[1] = 0x43;
            privateBlob[2] = 0x53;
            privateBlob[3] = 0x32;
            privateBlob[4] = 32;
            Buffer.BlockCopy(parameters.Q.X, 0, privateBlob, 8, 32);
            Buffer.BlockCopy(parameters.Q.Y, 0, privateBlob, 40, 32);
            Buffer.BlockCopy(parameters.D, 0, privateBlob, 72, 32);
            return key;
        }

        internal static ECDsa RestoreProofKey(string base64Blob)
        {
            byte[] blob = Convert.FromBase64String(base64Blob);
            if (blob.Length < 104) throw new InvalidOperationException("Proof key blob length is invalid.");
            var parameters = new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint { X = Slice(blob, 8, 32), Y = Slice(blob, 40, 32) },
                D = Slice(blob, 72, 32)
            };
            ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            key.ImportParameters(parameters);
            return key;
        }

        internal static string CreateJwk(ECParameters parameters)
        {
            return "{\"kty\":\"EC\",\"crv\":\"P-256\",\"alg\":\"ES256\",\"use\":\"sig\",\"x\":" + BedrockXUserSession.Quote(Base64Url(parameters.Q.X)) + ",\"y\":" + BedrockXUserSession.Quote(Base64Url(parameters.Q.Y)) + "}";
        }

        internal static byte[] ComputeSignatureDigest(Uri uri, byte[] body, ulong timestamp)
        {
            return ComputeSignatureDigestCore(uri, body, timestamp);
        }

        internal static string CreateSignature(Uri uri, byte[] body, ECDsa key)
        {
            ulong timestamp = GetFileTimeNow();
            byte[] digest = ComputeSignatureDigestCore(uri, body, timestamp);
            byte[] raw = key.SignHash(digest);
            byte[] signature = raw.Length == 64 ? raw : ToP1363(raw);
            if (signature.Length != 64) throw new CryptographicException("Xbox signature length is invalid.");
            byte[] output = new byte[76];
            output[3] = 1;
            WriteUInt64BigEndian(output, 4, timestamp);
            Buffer.BlockCopy(signature, 0, output, 12, 64);
            return Convert.ToBase64String(output);
        }

        private static byte[] ComputeSignatureDigestCore(Uri uri, byte[] body, ulong timestamp)
        {
            byte[] prefix = new byte[14];
            prefix[3] = 1;
            WriteUInt64BigEndian(prefix, 5, timestamp);
            byte[] method = Encoding.UTF8.GetBytes("POST");
            byte[] path = Encoding.UTF8.GetBytes(uri.PathAndQuery);
            byte[] input = new byte[prefix.Length + method.Length + 1 + path.Length + 1 + 1 + body.Length + 1];
            int offset = 0;
            Buffer.BlockCopy(prefix, 0, input, offset, prefix.Length); offset += prefix.Length;
            Buffer.BlockCopy(method, 0, input, offset, method.Length); offset += method.Length;
            offset++;
            Buffer.BlockCopy(path, 0, input, offset, path.Length); offset += path.Length;
            offset += 2;
            Buffer.BlockCopy(body, 0, input, offset, body.Length); offset += body.Length;
            using (var sha = SHA256.Create())
            {
                return sha.ComputeHash(input);
            }
        }

        private static ulong GetFileTimeNow()
        {
            return (ulong)(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 10000L + 116444736000000000L);
        }

        internal static byte[] ToP1363(byte[] signature)
        {
            if (signature == null || signature.Length < 8 || signature[0] != 0x30) throw new CryptographicException("Invalid ECDSA DER signature.");
            int pos = 2;
            if (signature[1] == 0x81) pos = 3;
            if (pos + 2 > signature.Length || signature[pos] != 0x02) throw new CryptographicException("Invalid ECDSA DER R tag.");
            int rLength = signature[pos + 1];
            pos += 2;
            if (rLength == 0 || pos + rLength + 2 > signature.Length) throw new CryptographicException("Invalid ECDSA DER R length.");
            byte[] r = Slice(signature, pos, rLength);
            pos += rLength;
            if (signature[pos] != 0x02) throw new CryptographicException("Invalid ECDSA DER S tag.");
            int sLength = signature[pos + 1];
            pos += 2;
            if (sLength == 0 || pos + sLength > signature.Length) throw new CryptographicException("Invalid ECDSA DER S length.");
            byte[] s = Slice(signature, pos, sLength);
            byte[] result = new byte[64];
            WriteFixed32(r, result, 0);
            WriteFixed32(s, result, 32);
            return result;
        }

        private static void WriteFixed32(byte[] source, byte[] target, int offset)
        {
            int start = 0;
            while (start < source.Length - 1 && source[start] == 0) start++;
            int length = source.Length - start;
            if (length > 32) throw new CryptographicException("ECDSA component exceeds 32 bytes.");
            Buffer.BlockCopy(source, start, target, offset + 32 - length, length);
        }

        private static string ParseExpiry(string value)
        {
            DateTimeOffset parsed;
            if (DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out parsed))
            {
                return parsed.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            }
            return DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        }

        private static long MinEpoch(params string[] values)
        {
            long min = long.MaxValue;
            foreach (string value in values)
            {
                long parsed;
                if (long.TryParse(value, out parsed) && parsed > 0 && parsed < min) min = parsed;
            }
            return min == long.MaxValue ? 0 : min;
        }

        private static string ReadString(JNode node, string name)
        {
            JNode value = node == null ? null : node[name];
            if (value == null || value.Type == JNodeType.Null) return null;
            if (value.Type == JNodeType.String) return value.AsString();
            if (value.Type == JNodeType.Number) return value.AsNumber().ToString(CultureInfo.InvariantCulture);
            return value.Type == JNodeType.Bool ? value.AsBool().ToString() : null;
        }

        private static string RequireString(JNode node, string name)
        {
            string value = ReadString(node, name);
            if (string.IsNullOrWhiteSpace(value)) throw new InvalidOperationException("Missing required field: " + name);
            return value;
        }

        private static int ReadInt(JNode node, string name, int fallback)
        {
            JNode value = node == null ? null : node[name];
            if (value == null) return fallback;
            if (value.Type == JNodeType.Number) return (int)value.AsNumber();
            int parsed;
            return value.Type == JNodeType.String && int.TryParse(value.AsString(), out parsed) ? parsed : fallback;
        }

        private static string Base64Url(byte[] value)
        {
            return Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        private static byte[] Slice(byte[] source, int offset, int count)
        {
            byte[] result = new byte[count];
            Buffer.BlockCopy(source, offset, result, 0, count);
            return result;
        }

        private static void WriteUInt64BigEndian(byte[] buffer, int offset, ulong value)
        {
            for (int i = 0; i < 8; i++)
            {
                buffer[offset + i] = (byte)(value >> (56 - 8 * i));
            }
        }

        private sealed class XboxToken
        {
            public readonly string Token;
            public readonly string Uhs;
            public readonly string Xuid;
            public readonly string Gamertag;
            public readonly string AgeGroup;
            public readonly string Privileges;
            public readonly string Expiry;

            public XboxToken(string token, string uhs, string xuid, string gamertag, string ageGroup, string privileges, string expiry)
            {
                Token = token;
                Uhs = uhs;
                Xuid = xuid;
                Gamertag = gamertag;
                AgeGroup = ageGroup;
                Privileges = privileges;
                Expiry = expiry;
            }
        }
    }
}
