using System;
using System.IO;
using System.Security.Cryptography;
using MoonLauncher.Core.Game.Bedrock.Gdk;
using Xunit;

namespace MoonLauncher.Tests.Game.Bedrock.Gdk
{
    public class XvcTests
    {
        [Fact]
        public void PublicCikKeys_Are96HexAndCarryKeyIdGuids()
        {
            var keys = BedrockGdkKeys.GetPublicCikHex96List();
            Assert.Equal(3, keys.Length);

            var expectedGuids = new[]
            {
                "bdb9e791-c97c-3734-e1a8-bc602552df06",
                "1f49d63f-8bf5-1f8d-ed7e-dbd89477dad9",
                "33ec8436-5a0e-4f0d-b1ce-3f29c3955039"
            };

            for (var i = 0; i < keys.Length; i++)
            {
                Assert.Equal(96, keys[i].Length);
                Assert.Equal(keys[i], keys[i].ToUpperInvariant());
                var bytes = Convert.FromHexString(keys[i]);
                Assert.Equal(48, bytes.Length);
                var guidBytes = new byte[16];
                Buffer.BlockCopy(bytes, 0, guidBytes, 0, 16);
                Assert.Equal(expectedGuids[i], new Guid(guidBytes).ToString());
            }
        }

        [Fact]
        public void XvcDecoder_SingleBlock_MatchesManualAesEcbXorTweak()
        {
            var cik = new byte[48];
            for (var i = 0; i < 48; i++) cik[i] = (byte)(i + 1);
            var contentKey = new XvcContentKey(cik);

            var tweakIv = new byte[16];
            for (var i = 0; i < 16; i++) tweakIv[i] = (byte)(0xA0 + i);

            byte[] encTweak;
            using (var aes = Aes.Create())
            {
                aes.Mode = CipherMode.ECB;
                aes.Padding = PaddingMode.None;
                aes.Key = contentKey.TweakKey;
                using (var enc = aes.CreateEncryptor())
                    encTweak = enc.TransformFinalBlock(tweakIv, 0, 16);
            }

            var plain = new byte[16];
            for (var i = 0; i < 16; i++) plain[i] = (byte)(0x30 + i);

            var xored = new byte[16];
            for (var i = 0; i < 16; i++) xored[i] = (byte)(plain[i] ^ encTweak[i]);

            byte[] cipherInner;
            using (var aes = Aes.Create())
            {
                aes.Mode = CipherMode.ECB;
                aes.Padding = PaddingMode.None;
                aes.Key = contentKey.DataKey;
                using (var enc = aes.CreateEncryptor())
                    cipherInner = enc.TransformFinalBlock(xored, 0, 16);
            }

            var cipher = new byte[16];
            for (var i = 0; i < 16; i++) cipher[i] = (byte)(cipherInner[i] ^ encTweak[i]);

            var manualPlain = new byte[16];
            using (var aes = Aes.Create())
            {
                aes.Mode = CipherMode.ECB;
                aes.Padding = PaddingMode.None;
                aes.Key = contentKey.DataKey;
                using (var dec = aes.CreateDecryptor())
                {
                    var preXor = new byte[16];
                    for (var i = 0; i < 16; i++) preXor[i] = (byte)(cipher[i] ^ encTweak[i]);
                    var decrypted = dec.TransformFinalBlock(preXor, 0, 16);
                    for (var i = 0; i < 16; i++) manualPlain[i] = (byte)(decrypted[i] ^ encTweak[i]);
                }
            }

            Assert.Equal(plain, manualPlain);

            using (var decoder = new XvcDecoder(contentKey))
            {
                var output = new byte[16];
                var count = decoder.Decrypt(cipher, output, tweakIv);
                Assert.Equal(16, count);
                Assert.Equal(plain, output);
            }
        }

        [Theory]
        [InlineData("../evil.dll")]
        [InlineData("..\\evil.dll")]
        [InlineData("sub/../../evil.dll")]
        [InlineData("C:\\evil")]
        [InlineData("C:evil.dll")]
        [InlineData("/evil.dll")]
        [InlineData("folder\0evil.dll")]
        public void SafeCombinePath_RejectsTraversalAndRootedPaths(string relative)
        {
            var root = Path.Combine(Path.GetTempPath(), "xvc-safe-root");
            Assert.Throws<InvalidDataException>(() => XvcExtractor.SafeCombinePath(root, relative));
        }

        [Fact]
        public void SafeCombinePath_AllowsNormalChildPath()
        {
            var root = Path.Combine(Path.GetTempPath(), "xvc-safe-root");
            var combined = XvcExtractor.SafeCombinePath(root, "sub\\dir\\game.dll");
            Assert.StartsWith(Path.GetFullPath(root) + Path.DirectorySeparatorChar, combined, StringComparison.OrdinalIgnoreCase);
            Assert.EndsWith(Path.Combine("sub", "dir", "game.dll"), combined);
        }
    }
}
