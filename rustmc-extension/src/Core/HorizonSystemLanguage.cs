using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace MoonLauncher.RustMcExtension.Core
{
    internal static class HorizonSystemLanguage
    {
        [DllImport("kernel32.dll")]
        private static extern ushort GetUserDefaultUILanguage();

        public static void ApplyToInstance(string instanceDir, string resourcesDir)
        {
            if (string.IsNullOrWhiteSpace(instanceDir)) return;
            string code = ResolveSystemHorizonLang(resourcesDir);
            string content = string.Empty;
            string path = Path.Combine(instanceDir, "options.txt");
            if (File.Exists(path)) content = File.ReadAllText(path);
            Directory.CreateDirectory(instanceDir);
            string updated = UpsertLangOption(content, code);
            File.WriteAllText(path, updated, new UTF8Encoding(false));
        }

        public static string UpsertLangOption(string content, string code)
        {
            var lines = new List<string>();
            if (!string.IsNullOrEmpty(content))
            {
                string[] parts = content.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None);
                foreach (string part in parts) if (!string.IsNullOrWhiteSpace(part)) lines.Add(part);
            }

            string desired = "lang:" + code;
            bool replaced = false;
            for (int i = 0; i < lines.Count; i++)
            {
                string trimmed = lines[i].TrimStart();
                if (trimmed.StartsWith("lang:", StringComparison.Ordinal))
                {
                    lines[i] = desired;
                    replaced = true;
                    break;
                }
            }
            if (!replaced) lines.Add(desired);
            return string.Join("\n", lines) + "\n";
        }

        public static string ResolveSystemHorizonLang(string resourcesDir)
        {
            CultureInfo culture;
            try
            {
                ushort lcid = GetUserDefaultUILanguage();
                culture = lcid != 0 ? CultureInfo.GetCultureInfo(lcid) : CultureInfo.InstalledUICulture;
            }
            catch (Exception)
            {
                culture = CultureInfo.InstalledUICulture;
            }
            return MapCultureToHorizonLang(culture, Path.Combine(resourcesDir ?? string.Empty, "assets", "minecraft", "lang"));
        }

        public static string MapCultureToHorizonLang(CultureInfo culture, string langDirectory)
        {
            string name = (culture == null ? "en-us" : culture.Name ?? "en-us").ToLowerInvariant();
            var candidates = new List<string>();
            if (name == "zh-cn" || name == "zh-hans" || name == "zh-hans-cn") candidates.Add("zh_cn");
            else if (name == "zh-hk" || name == "zh-mo") candidates.Add("zh_hk");
            else if (name == "zh-tw" || name == "zh-hant" || name == "zh-hant-tw") candidates.Add("zh_tw");
            else if (name.StartsWith("zh-", StringComparison.Ordinal))
            {
                candidates.Add(name.Contains("hant") ? "zh_tw" : "zh_cn");
            }
            else if (name.StartsWith("en-", StringComparison.Ordinal) || name == "en") candidates.Add("en_us");
            else candidates.Add(name.Replace('-', '_'));

            string generic = name.Replace('-', '_');
            if (!candidates.Contains(generic)) candidates.Add(generic);
            candidates.Add("en_us");

            string fallback = candidates[0];
            if (string.IsNullOrWhiteSpace(langDirectory) || !Directory.Exists(langDirectory)) return fallback;
            foreach (string candidate in candidates)
            {
                if (File.Exists(Path.Combine(langDirectory, candidate + ".json"))) return candidate;
            }
            return fallback;
        }
    }
}
