using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MoonLauncher.Core.Game.Bedrock.Auth;
using MoonLauncher.Core.Json;
using Xunit;

namespace MoonLauncher.Tests.Game.Bedrock.Auth
{
    public sealed class BedrockSessionAuthTests
    {
        [Fact]
        public void SessionJsonUsesExactNamesAndEscapesValues()
        {
            var session = new BedrockXUserSession
            {
                XblGamertag = "a\"b\\c\r\n\t\b\f\u0001",
                SisuToken = "sisu"
            };
            string json = Encoding.UTF8.GetString(session.ToUtf8JsonBytes());
            JNode root = JNode.Parse(json);
            string[] expected =
            {
                "ecc_private_blob_b64", "xbl_xuid", "xbl_gamertag", "xbl_token", "xbl_uhs", "xbl_token_expiry_epoch",
                "sisu_token", "sisu_uhs", "sisu_rp", "sisu_expiry_epoch", "mp_token", "mp_uhs", "mp_rp", "mp_expiry_epoch",
                "realms_token", "realms_uhs", "realms_rp", "realms_expiry_epoch", "lic_token", "lic_uhs", "lic_rp",
                "lic_expiry_epoch", "xbl_age_group", "xbl_privileges"
            };
            Assert.Equal(24, root.Count);
            Assert.True(expected.All(name => root.Properties().Any(p => p.Key == name)));
            Assert.Equal(session.XblGamertag, root["xbl_gamertag"].AsString());
            Assert.Equal("sisu", root["sisu_token"].AsString());
            Assert.Contains("\\u0001", json);
        }

        [Fact]
        public void BridgeFrameHeaderMatchesProtocol()
        {
            byte[] payload = Encoding.UTF8.GetBytes("{\"a\":1}");
            byte[] frame = BedrockBridgeProtocol.BuildFrame(4321, payload);
            Assert.Equal(80 + payload.Length, frame.Length);
            Assert.Equal("BMCBLXU1", Encoding.ASCII.GetString(frame, 0, 8));
            Assert.Equal(1u, BitConverter.ToUInt32(frame, 8));
            Assert.Equal(4321u, BitConverter.ToUInt32(frame, 12));
            Assert.Equal((uint)System.Diagnostics.Process.GetCurrentProcess().Id, BitConverter.ToUInt32(frame, 16));
            ulong issued = BitConverter.ToUInt64(frame, 24);
            Assert.Equal(issued + 90, BitConverter.ToUInt64(frame, 32));
            Assert.Equal((uint)payload.Length, BitConverter.ToUInt32(frame, 40));
            using (var sha = SHA256.Create())
            {
                Assert.Equal(sha.ComputeHash(payload), frame.Skip(48).Take(32).ToArray());
            }
            Assert.Equal(payload, frame.Skip(80).ToArray());
        }

        [Fact]
        public void ProofKeyRoundTripAndSignatureAreValid()
        {
            byte[] blob;
            using (ECDsa original = BedrockSessionAuthService.CreateProofKey(out blob))
            using (ECDsa restored = BedrockSessionAuthService.RestoreProofKey(Convert.ToBase64String(blob)))
            {
                Assert.Equal(104, blob.Length);
                Assert.Equal(0x32534345u, BitConverter.ToUInt32(blob, 0));
                var uri = new Uri("https://xsts.auth.xboxlive.com/xsts/authorize?x=1");
                byte[] body = Encoding.UTF8.GetBytes("{\"test\":true}");
                for (int i = 0; i < 16; i++)
                {
                    byte[] decoded = Convert.FromBase64String(BedrockSessionAuthService.CreateSignature(uri, body, original));
                    Assert.Equal(76, decoded.Length);
                    Assert.Equal(1, decoded[3]);
                    ulong timestamp = ReadBigEndianUInt64(decoded, 4);
                    byte[] digest = BedrockSessionAuthService.ComputeSignatureDigest(uri, body, timestamp);
                    Assert.True(restored.VerifyHash(digest, decoded.Skip(12).ToArray()));
                }
            }

            byte[] r = new byte[33];
            r[1] = 0x80;
            byte[] s = new byte[31];
            for (int i = 0; i < s.Length; i++) s[i] = (byte)(i + 1);
            byte[] der = new byte[2 + 2 + r.Length + 2 + s.Length];
            der[0] = 0x30;
            der[1] = (byte)(der.Length - 2);
            der[2] = 0x02;
            der[3] = (byte)r.Length;
            Buffer.BlockCopy(r, 0, der, 4, r.Length);
            der[4 + r.Length] = 0x02;
            der[5 + r.Length] = (byte)s.Length;
            Buffer.BlockCopy(s, 0, der, 6 + r.Length, s.Length);
            byte[] converted = BedrockSessionAuthService.ToP1363(der);
            Assert.Equal(64, converted.Length);
            Assert.Equal(0x80, converted[0]);
            Assert.Equal(s, converted.Skip(33).ToArray());
        }

        [Fact]
        public async Task FullLoginFlowMapsTokensAndFetchesJavaProfile()
        {
            var handler = new FakeHandler((request, body, counter) =>
            {
                string url = request.RequestUri.AbsoluteUri;
                if (url.Contains("oauth20_connect.srf"))
                {
                    Assert.Equal("application/x-www-form-urlencoded", request.Content.Headers.ContentType.MediaType);
                    Assert.Contains("client_id=0000000048183522", body);
                    return Json(HttpStatusCode.OK, "{\"user_code\":\"ABCD\",\"verification_uri\":\"https://www.microsoft.com/link\",\"device_code\":\"devcode\",\"expires_in\":900,\"interval\":1}");
                }
                if (url.Contains("oauth20_token.srf"))
                {
                    if (counter == 1) return Json(HttpStatusCode.BadRequest, "{\"error\":\"authorization_pending\"}");
                    return Json(HttpStatusCode.OK, "{\"access_token\":\"msa-token\"}");
                }
                if (url.Contains("device.auth.xboxlive.com") || url.Contains("sisu.xboxlive.com") || url.Contains("xsts.auth.xboxlive.com"))
                {
                    Assert.True(request.Headers.TryGetValues("Signature", out var signatures));
                    Assert.Equal(76, Convert.FromBase64String(signatures.First()).Length);
                }
                Assert.Equal("XAL Android 2025.04.20250326.000", string.Join(" ", request.Headers.GetValues("User-Agent")));
                if (url.Contains("device/auth.xboxlive.com") || url.Contains("device.auth.xboxlive.com"))
                {
                    return XboxTicket("device-ticket", "duhs");
                }
                if (url.Contains("sisu.xboxlive.com"))
                {
                    JNode sisu = JNode.Parse(body);
                    Assert.Equal("0000000048183522", sisu["AppId"].AsString());
                    Assert.Equal("t=msa-token", sisu["AccessToken"].AsString());
                    return Json(HttpStatusCode.OK, "{\"AuthorizationToken\":" + TicketJson("identity-ticket", "iuhs", "123456", "Steve") + ",\"UserToken\":{\"Token\":\"user-ticket\",\"NotAfter\":\"2099-01-01T00:00:00Z\"},\"TitleToken\":{\"Token\":\"title-ticket\",\"NotAfter\":\"2099-01-01T00:00:00Z\"}}");
                }
                if (url.Contains("xsts.auth.xboxlive.com"))
                {
                    string rp = JNode.Parse(body)["RelyingParty"].AsString();
                    if (rp == "http://licensing.xboxlive.com") return Json(HttpStatusCode.Forbidden, "{\"Message\":\"denied\"}");
                    if (rp == "rp://api.minecraftservices.com/") return Json(HttpStatusCode.OK, TicketJson("java-xsts", "juhs", null, null));
                    return Json(HttpStatusCode.OK, TicketJson("xsts:" + rp, "xuhs", null, null));
                }
                if (url.Contains("login_with_xbox"))
                {
                    JNode login = JNode.Parse(body);
                    Assert.Equal("XBL3.0 x=juhs;java-xsts", login["identityToken"].AsString());
                    Assert.True(login["ensureLegacyEnabled"].AsBool());
                    return Json(HttpStatusCode.OK, "{\"access_token\":\"java-at\",\"token_type\":\"bearer\",\"expires_in\":3600}");
                }
                if (url.EndsWith("/minecraft/profile"))
                {
                    Assert.Equal("Bearer java-at", request.Headers.GetValues("Authorization").First());
                    return Json(HttpStatusCode.OK, "{\"name\":\"Alex\",\"id\":\"uuid-1\"}");
                }
                throw new InvalidOperationException("Unexpected URL " + url);
            });

            using (var client = new HttpClient(handler))
            using (var service = new BedrockSessionAuthService(client))
            {
                BedrockDeviceCodePrompt prompt = await service.StartDeviceCodeAsync(CancellationToken.None);
                Assert.Equal("ABCD", prompt.UserCode);
                BedrockLoginResult result = await service.CompleteDeviceCodeAsync(prompt, null, CancellationToken.None);
                Assert.Equal("identity-ticket", result.Session.XblToken);
                Assert.Equal("xsts:https://b980a380.minecraft.playfabapi.com/", result.Session.SisuToken);
                Assert.Equal("xsts:https://multiplayer.minecraft.net/", result.Session.MultiplayerToken);
                Assert.Equal("xsts:https://pocket.realms.minecraft.net/", result.Session.RealmsToken);
                Assert.Equal(string.Empty, result.Session.LicensingToken);
                Assert.Equal("Steve", result.Session.XblGamertag);

                BedrockJavaTokenResult java = await service.TryAcquireJavaTokenAsync(result.Credential, CancellationToken.None);
                Assert.Equal("java-at", java.AccessToken);
                Assert.Equal("Alex", java.ProfileName);
                Assert.Equal("uuid-1", java.ProfileUuid);
                Assert.Equal(3600, java.ExpiresInSeconds);
            }
        }

        [Fact]
        public async Task TokenPollRetriesTransientHttpRequestExceptionAndCompletesLogin()
        {
            int pollAttempts = 0;
            var handler = new FakeHandler((request, body, counter) =>
            {
                string url = request.RequestUri.AbsoluteUri;
                if (url.Contains("oauth20_token.srf"))
                {
                    pollAttempts++;
                    if (pollAttempts == 1) throw new HttpRequestException("simulated drop");
                    return Json(HttpStatusCode.OK, "{\"access_token\":\"msa-token\"}");
                }
                return RespondXbox(url, body);
            });
            using (var client = new HttpClient(handler))
            using (var service = new BedrockSessionAuthService(client))
            {
                BedrockLoginResult result = await service.CompleteDeviceCodeAsync(CreatePrompt(), null, CancellationToken.None);
                Assert.NotNull(result);
                Assert.Equal("identity-ticket", result.Session.XblToken);
                Assert.Equal(2, pollAttempts);
            }
        }

        [Fact]
        public async Task DeviceAuthenticateRetriesFourTimesThenThrowsHttpRequestException()
        {
            int deviceAttempts = 0;
            var handler = new FakeHandler((request, body, counter) =>
            {
                if (request.RequestUri.AbsoluteUri.Contains("device.auth.xboxlive.com"))
                {
                    deviceAttempts++;
                    throw new HttpRequestException("simulated drop");
                }
                throw new InvalidOperationException("Unexpected URL " + request.RequestUri);
            });
            using (var client = new HttpClient(handler))
            using (var service = new BedrockSessionAuthService(client))
            {
                await Assert.ThrowsAsync<HttpRequestException>(() => service.BuildSessionFromMsaTokenAsync("msa-token", CancellationToken.None));
                Assert.Equal(4, deviceAttempts);
            }
        }

        [Fact]
        public async Task BuildSessionRetriesWithoutRepollingDeviceCode()
        {
            int pollCalls = 0;
            int deviceAttempts = 0;
            var handler = new FakeHandler((request, body, counter) =>
            {
                string url = request.RequestUri.AbsoluteUri;
                if (url.Contains("oauth20_token.srf"))
                {
                    pollCalls++;
                    return Json(HttpStatusCode.OK, "{\"access_token\":\"msa-token\"}");
                }
                if (url.Contains("device.auth.xboxlive.com") && deviceAttempts < 4)
                {
                    deviceAttempts++;
                    throw new HttpRequestException("simulated drop");
                }
                if (url.Contains("device.auth.xboxlive.com")) deviceAttempts++;
                return RespondXbox(url, body);
            });
            using (var client = new HttpClient(handler))
            using (var service = new BedrockSessionAuthService(client))
            {
                BedrockLoginResult result = await service.CompleteDeviceCodeAsync(CreatePrompt(), null, CancellationToken.None);
                Assert.NotNull(result);
                Assert.Equal("identity-ticket", result.Session.XblToken);
                Assert.Equal(1, pollCalls);
                Assert.Equal(5, deviceAttempts);
            }
        }

        private static BedrockDeviceCodePrompt CreatePrompt()
        {
            return new BedrockDeviceCodePrompt
            {
                UserCode = "ABCD",
                VerificationUri = "https://www.microsoft.com/link",
                DeviceCode = "devcode",
                ExpiresInSeconds = 900,
                IntervalSeconds = 1
            };
        }

        private static HttpResponseMessage RespondXbox(string url, string body)
        {
            if (url.Contains("device.auth.xboxlive.com")) return XboxTicket("device-ticket", "duhs");
            if (url.Contains("sisu.xboxlive.com"))
            {
                return Json(HttpStatusCode.OK, "{\"AuthorizationToken\":" + TicketJson("identity-ticket", "iuhs", "123456", "Steve") + ",\"UserToken\":{\"Token\":\"user-ticket\",\"NotAfter\":\"2099-01-01T00:00:00Z\"},\"TitleToken\":{\"Token\":\"title-ticket\",\"NotAfter\":\"2099-01-01T00:00:00Z\"}}");
            }
            if (url.Contains("xsts.auth.xboxlive.com"))
            {
                string rp = JNode.Parse(body)["RelyingParty"].AsString();
                if (rp == "http://licensing.xboxlive.com") return Json(HttpStatusCode.Forbidden, "{\"Message\":\"denied\"}");
                return Json(HttpStatusCode.OK, TicketJson("xsts:" + rp, "xuhs", null, null));
            }
            throw new InvalidOperationException("Unexpected URL " + url);
        }

        private static HttpResponseMessage XboxTicket(string token, string uhs)
        {
            return Json(HttpStatusCode.OK, "{\"Token\":\"" + token + "\",\"NotAfter\":\"2099-01-01T00:00:00Z\"}");
        }

        private static string TicketJson(string token, string uhs, string xid, string gtg)
        {
            string extra = (xid == null ? "" : ",\"xid\":\"" + xid + "\"") + (gtg == null ? "" : ",\"gtg\":\"" + gtg + "\"");
            return "{\"Token\":\"" + token + "\",\"NotAfter\":\"2099-01-01T00:00:00Z\",\"DisplayClaims\":{\"xui\":[{\"uhs\":\"" + uhs + "\"" + extra + ",\"agg\":\"2\",\"prv\":\"255\"}]}}";
        }

        private static HttpResponseMessage Json(HttpStatusCode status, string body)
        {
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }

        private static ulong ReadBigEndianUInt64(byte[] data, int offset)
        {
            ulong value = 0;
            for (int i = 0; i < 8; i++) value = (value << 8) | data[offset + i];
            return value;
        }

        private sealed class FakeHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, string, int, HttpResponseMessage> _responder;
            private int _tokenCalls;

            public FakeHandler(Func<HttpRequestMessage, string, int, HttpResponseMessage> responder)
            {
                _responder = responder;
            }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                string body = request.Content == null ? string.Empty : await request.Content.ReadAsStringAsync().ConfigureAwait(false);
                int counter = request.RequestUri.AbsoluteUri.Contains("oauth20_token.srf") ? ++_tokenCalls : 0;
                return _responder(request, body, counter);
            }
        }
    }
}
