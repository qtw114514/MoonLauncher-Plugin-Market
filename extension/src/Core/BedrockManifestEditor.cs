using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace MoonLauncher.Core.Game.Bedrock
{
    public static class BedrockManifestEditor
    {
        private const string MarkerName = ".ml-manifest-edited-v4";
        private const string BackupName = ".ml-original-manifest";

        public static string EnsureEdited(string directory, string displayName)
        {
            string manifestPath = ResolveManifestPath(directory);
            string marker = Path.Combine(directory, MarkerName);
            if (File.Exists(marker)) return manifestPath;

            string backup = Path.Combine(directory, BackupName);
            if (!File.Exists(backup)) File.Copy(manifestPath, backup);
            File.Copy(backup, manifestPath, true);

            XNamespace ns = "http://schemas.microsoft.com/appx/manifest/foundation/windows10";
            var doc = XDocument.Load(manifestPath, LoadOptions.PreserveWhitespace);
            XElement package = doc.Root;
            if (package == null) throw new InvalidDataException("Empty manifest");

            foreach (XElement prop in package.Descendants().Where(e => e.Name.LocalName.IndexOf("Virtualization", StringComparison.OrdinalIgnoreCase) >= 0).ToList()) prop.Remove();
            foreach (XElement dep in package.Descendants().Where(e => e.Name.LocalName == "PackageDependency" && string.Equals(e.Attribute("Name")?.Value, "Microsoft.Services.Store.Engagement", StringComparison.OrdinalIgnoreCase)).ToList()) dep.Remove();

            XElement application = package.Element(ns + "Applications")?.Elements(ns + "Application").FirstOrDefault();
            if (application != null) application.Element(ns + "Extensions")?.Remove();

            string sccd = Path.Combine(directory, "CustomCapability.SCCD");
            if (File.Exists(sccd)) File.Delete(sccd);

            doc.Save(manifestPath, SaveOptions.DisableFormatting);
            File.WriteAllText(marker, "1");
            return manifestPath;
        }

        public static string ResolveManifestPath(string directory)
        {
            if (string.IsNullOrWhiteSpace(directory)) throw new DirectoryNotFoundException("Package directory empty");
            string canonical = Path.Combine(directory, "AppxManifest.xml");
            if (File.Exists(canonical)) return canonical;
            string lower = Path.Combine(directory, "appxmanifest.xml");
            if (File.Exists(lower)) return lower;
            string[] files = Directory.Exists(directory) ? Directory.GetFiles(directory, "*anifest*.xml") : new string[0];
            foreach (string file in files) if (Path.GetFileName(file).Equals("appxmanifest.xml", StringComparison.OrdinalIgnoreCase)) return file;
            throw new FileNotFoundException("AppxManifest.xml not found", canonical);
        }
    }
}
