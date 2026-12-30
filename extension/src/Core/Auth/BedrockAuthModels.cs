using System.Collections.Generic;
using System.Text;

namespace MoonLauncher.Core.Game.Bedrock.Auth
{
    public sealed class BedrockSisuCredential
    {
        public string ProofPrivateBlobBase64 { get; set; } = string.Empty;
        public string DeviceToken { get; set; } = string.Empty;
        public string SisuUserToken { get; set; } = string.Empty;
        public string SisuTitleToken { get; set; } = string.Empty;
        public string Xuid { get; set; } = string.Empty;
        public string Gamertag { get; set; } = string.Empty;
        public string IdentityToken { get; set; } = string.Empty;
        public string IdentityUhs { get; set; } = string.Empty;
        public string IdentityExpiry { get; set; } = string.Empty;
        public string AgeGroup { get; set; } = string.Empty;
        public string Privileges { get; set; } = string.Empty;
        public long ExpiresAtUnix { get; set; }
    }

    public sealed class BedrockXUserSession
    {
        public string EccPrivateBlobBase64 { get; set; } = string.Empty;
        public string XblXuid { get; set; } = string.Empty;
        public string XblGamertag { get; set; } = string.Empty;
        public string XblToken { get; set; } = string.Empty;
        public string XblUhs { get; set; } = string.Empty;
        public string XblTokenExpiryEpoch { get; set; } = string.Empty;
        public string SisuToken { get; set; } = string.Empty;
        public string SisuUhs { get; set; } = string.Empty;
        public string SisuRelyingParty { get; set; } = string.Empty;
        public string SisuExpiryEpoch { get; set; } = string.Empty;
        public string MultiplayerToken { get; set; } = string.Empty;
        public string MultiplayerUhs { get; set; } = string.Empty;
        public string MultiplayerRelyingParty { get; set; } = string.Empty;
        public string MultiplayerExpiryEpoch { get; set; } = string.Empty;
        public string RealmsToken { get; set; } = string.Empty;
        public string RealmsUhs { get; set; } = string.Empty;
        public string RealmsRelyingParty { get; set; } = string.Empty;
        public string RealmsExpiryEpoch { get; set; } = string.Empty;
        public string LicensingToken { get; set; } = string.Empty;
        public string LicensingUhs { get; set; } = string.Empty;
        public string LicensingRelyingParty { get; set; } = string.Empty;
        public string LicensingExpiryEpoch { get; set; } = string.Empty;
        public string AgeGroup { get; set; } = string.Empty;
        public string Privileges { get; set; } = string.Empty;

        public byte[] ToUtf8JsonBytes()
        {
            var fields = new KeyValuePair<string, string>[]
            {
                new KeyValuePair<string, string>("ecc_private_blob_b64", EccPrivateBlobBase64),
                new KeyValuePair<string, string>("xbl_xuid", XblXuid),
                new KeyValuePair<string, string>("xbl_gamertag", XblGamertag),
                new KeyValuePair<string, string>("xbl_token", XblToken),
                new KeyValuePair<string, string>("xbl_uhs", XblUhs),
                new KeyValuePair<string, string>("xbl_token_expiry_epoch", XblTokenExpiryEpoch),
                new KeyValuePair<string, string>("sisu_token", SisuToken),
                new KeyValuePair<string, string>("sisu_uhs", SisuUhs),
                new KeyValuePair<string, string>("sisu_rp", SisuRelyingParty),
                new KeyValuePair<string, string>("sisu_expiry_epoch", SisuExpiryEpoch),
                new KeyValuePair<string, string>("mp_token", MultiplayerToken),
                new KeyValuePair<string, string>("mp_uhs", MultiplayerUhs),
                new KeyValuePair<string, string>("mp_rp", MultiplayerRelyingParty),
                new KeyValuePair<string, string>("mp_expiry_epoch", MultiplayerExpiryEpoch),
                new KeyValuePair<string, string>("realms_token", RealmsToken),
                new KeyValuePair<string, string>("realms_uhs", RealmsUhs),
                new KeyValuePair<string, string>("realms_rp", RealmsRelyingParty),
                new KeyValuePair<string, string>("realms_expiry_epoch", RealmsExpiryEpoch),
                new KeyValuePair<string, string>("lic_token", LicensingToken),
                new KeyValuePair<string, string>("lic_uhs", LicensingUhs),
                new KeyValuePair<string, string>("lic_rp", LicensingRelyingParty),
                new KeyValuePair<string, string>("lic_expiry_epoch", LicensingExpiryEpoch),
                new KeyValuePair<string, string>("xbl_age_group", AgeGroup),
                new KeyValuePair<string, string>("xbl_privileges", Privileges)
            };
            var builder = new StringBuilder();
            builder.Append('{');
            for (int i = 0; i < fields.Length; i++)
            {
                if (i > 0)
                {
                    builder.Append(',');
                }
                AppendEscaped(builder, fields[i].Key);
                builder.Append(':');
                AppendEscaped(builder, fields[i].Value ?? string.Empty);
            }
            builder.Append('}');
            return Encoding.UTF8.GetBytes(builder.ToString());
        }

        internal static void AppendEscaped(StringBuilder builder, string value)
        {
            builder.Append('"');
            foreach (char c in value)
            {
                switch (c)
                {
                    case '\\': builder.Append("\\\\"); break;
                    case '"': builder.Append("\\\""); break;
                    case '\r': builder.Append("\\r"); break;
                    case '\n': builder.Append("\\n"); break;
                    case '\t': builder.Append("\\t"); break;
                    case '\b': builder.Append("\\b"); break;
                    case '\f': builder.Append("\\f"); break;
                    default:
                        if (c < 0x20)
                        {
                            builder.Append("\\u00").Append(((int)c).ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            builder.Append(c);
                        }
                        break;
                }
            }
            builder.Append('"');
        }

        internal static string Quote(string value)
        {
            var builder = new StringBuilder();
            AppendEscaped(builder, value ?? string.Empty);
            return builder.ToString();
        }
    }

    public sealed class BedrockDeviceCodePrompt
    {
        public string UserCode { get; set; } = string.Empty;
        public string VerificationUri { get; set; } = string.Empty;
        public string DeviceCode { get; set; } = string.Empty;
        public int ExpiresInSeconds { get; set; }
        public int IntervalSeconds { get; set; }
    }

    public sealed class BedrockLoginResult
    {
        public BedrockXUserSession Session { get; set; } = new BedrockXUserSession();
        public BedrockSisuCredential Credential { get; set; } = new BedrockSisuCredential();
    }

    public sealed class BedrockJavaTokenResult
    {
        public string AccessToken { get; set; } = string.Empty;
        public string TokenType { get; set; } = string.Empty;
        public int ExpiresInSeconds { get; set; }
        public string ProfileName { get; set; } = string.Empty;
        public string ProfileUuid { get; set; } = string.Empty;
    }
}
