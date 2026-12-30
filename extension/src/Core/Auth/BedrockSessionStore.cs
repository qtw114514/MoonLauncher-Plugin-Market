using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace MoonLauncher.Core.Game.Bedrock.Auth
{
    internal sealed class BedrockSessionStore
    {
        private const string Magic = "MLBS1";
        private readonly string _filePath;
        private readonly string _keyPath;

        public BedrockSessionStore(string storageRoot)
        {
            string dir = Path.Combine(storageRoot, "auth");
            Directory.CreateDirectory(dir);
            _filePath = Path.Combine(dir, "session.bin");
            _keyPath = Path.Combine(dir, "session.key");
        }

        public void Save(BedrockSisuCredential credential)
        {
            if (credential == null) throw new ArgumentNullException("credential");
            string plain = EncodeFields(new[]
            {
                credential.ProofPrivateBlobBase64, credential.DeviceToken, credential.SisuUserToken, credential.SisuTitleToken,
                credential.Xuid, credential.Gamertag, credential.IdentityToken, credential.IdentityUhs, credential.IdentityExpiry,
                credential.AgeGroup, credential.Privileges, credential.ExpiresAtUnix.ToString(System.Globalization.CultureInfo.InvariantCulture),
            });
            byte[] plainBytes = Encoding.UTF8.GetBytes(plain);
            byte[] key = EnsureKey();
            byte[] hmacKey = DeriveHmacKey(key);
            byte[] iv = new byte[16];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(iv);
            byte[] cipher;
            using (var aes = Aes.Create())
            {
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                aes.Key = key;
                aes.IV = iv;
                using (var enc = aes.CreateEncryptor()) cipher = enc.TransformFinalBlock(plainBytes, 0, plainBytes.Length);
            }

            using (var hmac = new HMACSHA256(hmacKey))
            {
                byte[] tag = hmac.ComputeHash(Concat(iv, cipher));
                byte[] all = Concat(Encoding.ASCII.GetBytes(Magic), Concat(iv, Concat(cipher, tag)));
                string temp = _filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllBytes(temp, all);
                if (File.Exists(_filePath)) File.Delete(_filePath);
                File.Move(temp, _filePath);
            }

            try { File.SetAttributes(_keyPath, FileAttributes.Hidden | FileAttributes.Normal); } catch (Exception) { }
        }

        public BedrockSisuCredential Load()
        {
            if (!File.Exists(_filePath) || !File.Exists(_keyPath)) return null;
            try
            {
                byte[] all = File.ReadAllBytes(_filePath);
                byte[] magic = Encoding.ASCII.GetBytes(Magic);
                if (all.Length < magic.Length + 16 + 48) return null;
                for (int i = 0; i < magic.Length; i++) if (all[i] != magic[i]) return null;
                byte[] key = File.ReadAllBytes(_keyPath);
                if (key.Length != 32) return null;
                byte[] hmacKey = DeriveHmacKey(key);
                int cipherLen = all.Length - magic.Length - 16 - 32;
                byte[] iv = Slice(all, magic.Length, 16);
                byte[] cipher = Slice(all, magic.Length + 16, cipherLen);
                byte[] expectedTag = Slice(all, all.Length - 32, 32);
                byte[] actualTag;
                using (var hmac = new HMACSHA256(hmacKey)) actualTag = hmac.ComputeHash(Concat(iv, cipher));
                if (Diff(actualTag, expectedTag) != 0) return null;
                byte[] plainBytes;
                using (var aes = Aes.Create())
                {
                    aes.Mode = CipherMode.CBC;
                    aes.Padding = PaddingMode.PKCS7;
                    aes.Key = key;
                    aes.IV = iv;
                    using (var dec = aes.CreateDecryptor()) plainBytes = dec.TransformFinalBlock(cipher, 0, cipher.Length);
                }

                string[] fields = DecodeFields(Encoding.UTF8.GetString(plainBytes));
                long exp;
                long.TryParse(fields[11], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out exp);
                return new BedrockSisuCredential
                {
                    ProofPrivateBlobBase64 = fields[0], DeviceToken = fields[1], SisuUserToken = fields[2], SisuTitleToken = fields[3],
                    Xuid = fields[4], Gamertag = fields[5], IdentityToken = fields[6], IdentityUhs = fields[7], IdentityExpiry = fields[8],
                    AgeGroup = fields[9], Privileges = fields[10], ExpiresAtUnix = exp,
                };
            }
            catch (Exception)
            {
                return null;
            }
        }

        public void Clear()
        {
            if (File.Exists(_filePath)) File.Delete(_filePath);
        }

        private byte[] EnsureKey()
        {
            if (File.Exists(_keyPath))
            {
                byte[] existing = File.ReadAllBytes(_keyPath);
                if (existing.Length == 32) return existing;
            }
            byte[] key = new byte[32];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(key);
            string temp = _keyPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllBytes(temp, key);
            if (File.Exists(_keyPath)) File.Delete(_keyPath);
            File.Move(temp, _keyPath);
            try { File.SetAttributes(_keyPath, FileAttributes.Hidden); } catch (Exception) { }
            return key;
        }

        private static byte[] DeriveHmacKey(byte[] key) { using (var s = SHA256.Create()) return s.ComputeHash(Encoding.UTF8.GetBytes("hmac:" + Convert.ToBase64String(key))); }
        private static byte[] Concat(params byte[][] arrays) { int total = 0; foreach (byte[] a in arrays) total += a.Length; byte[] r = new byte[total]; int offset = 0; foreach (byte[] a in arrays) { Buffer.BlockCopy(a, 0, r, offset, a.Length); offset += a.Length; } return r; }
        private static byte[] Slice(byte[] a, int off, int len) { byte[] r = new byte[len]; Buffer.BlockCopy(a, off, r, 0, len); return r; }
        private static int Diff(byte[] a, byte[] b) { if (a.Length != b.Length) return 1; int d = 0; for (int i = 0; i < a.Length; i++) d |= a[i] ^ b[i]; return d; }
        private static string EncodeFields(string[] fields) { var b = new StringBuilder(); for (int i = 0; i < fields.Length; i++) { if (i > 0) b.Append(':'); b.Append(Convert.ToBase64String(Encoding.UTF8.GetBytes(fields[i] ?? string.Empty))); } return b.ToString(); }
        private static string[] DecodeFields(string text) { string[] parts = text.Split(':'); if (parts.Length != 12) throw new FormatException(); var r = new string[12]; for (int i = 0; i < 12; i++) r[i] = Encoding.UTF8.GetString(Convert.FromBase64String(parts[i])); return r; }
    }
}
