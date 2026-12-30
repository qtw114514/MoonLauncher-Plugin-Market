using System.Globalization;
using System.IO;
using MoonLauncher.RustMcExtension.Core;
using Xunit;

namespace MoonLauncher.RustMcExtension.Tests
{
    public class LanguageOptionsTests
    {
        [Fact]
        public void MapZhCnZhTwAndEnUs()
        {
            Assert.Equal("zh_cn", HorizonSystemLanguage.MapCultureToHorizonLang(new CultureInfo("zh-CN"), null));
            Assert.Equal("zh_tw", HorizonSystemLanguage.MapCultureToHorizonLang(new CultureInfo("zh-TW"), null));
            Assert.Equal("zh_hk", HorizonSystemLanguage.MapCultureToHorizonLang(new CultureInfo("zh-HK"), null));
            Assert.Equal("en_us", HorizonSystemLanguage.MapCultureToHorizonLang(new CultureInfo("en-US"), null));
            Assert.Equal("ja_jp", HorizonSystemLanguage.MapCultureToHorizonLang(new CultureInfo("ja-JP"), null));
        }

        [Fact]
        public void MapPrefersExistingLangFileInResources()
        {
            string dir = Path.Combine(Path.GetTempPath(), "hzlang-test-" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                File.WriteAllText(Path.Combine(dir, "zh_cn.json"), "{}");
                Assert.Equal("zh_cn", HorizonSystemLanguage.MapCultureToHorizonLang(new CultureInfo("zh-CN"), dir));
                Assert.Equal("en_us", HorizonSystemLanguage.MapCultureToHorizonLang(new CultureInfo("en-US"), dir));
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void UpsertReplacesExistingEnUsLineAndPreservesOthers()
        {
            string input = "version:5141\nlang:en_us\nmaxFps:120\n";
            string updated = HorizonSystemLanguage.UpsertLangOption(input, "zh_cn");
            Assert.Contains("lang:zh_cn\n", updated);
            Assert.DoesNotContain("lang:en_us", updated);
            Assert.Contains("version:5141", updated);
            Assert.Contains("maxFps:120", updated);
            Assert.Equal(3, updated.TrimEnd('\n').Split('\n').Length);
        }

        [Fact]
        public void UpsertAppendsWhenMissingAndHandlesCrlf()
        {
            string updated = HorizonSystemLanguage.UpsertLangOption("ao:true\r\nmaxFps:90\r\n", "zh_cn");
            Assert.EndsWith("lang:zh_cn\n", updated);
            Assert.Contains("ao:true", updated);
        }

        [Fact]
        public void ApplyWritesOptionsFileWithSystemLanguage()
        {
            string root = Path.Combine(Path.GetTempPath(), "hzapply-test-" + System.Guid.NewGuid().ToString("N"));
            string res = Path.Combine(root, "res");
            string langDir = Path.Combine(res, "assets", "minecraft", "lang");
            Directory.CreateDirectory(langDir);
            try
            {
                File.WriteAllText(Path.Combine(langDir, "zh_cn.json"), "{}");
                string expectedCode = HorizonSystemLanguage.ResolveSystemHorizonLang(res);
                string inst = Path.Combine(root, "inst");
                HorizonSystemLanguage.ApplyToInstance(inst, res);
                string opt = File.ReadAllText(Path.Combine(inst, "options.txt"));
                Assert.Contains("lang:" + expectedCode, opt);
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
