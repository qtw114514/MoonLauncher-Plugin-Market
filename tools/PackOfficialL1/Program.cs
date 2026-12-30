using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using MoonLauncher.Abstractions.Plugins;
using MoonLauncher.Core.Settings;
using MoonLauncher.Plugins.L0;
using MoonLauncher.Plugins.Packaging;
using MoonLauncher.ViewModels.Ui.Plugins;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (args.Length == 0 || (args[0] == "pack" && args.Length < 4) || (args[0] == "verify" && args.Length < 2))
        {
            Console.Error.WriteLine("usage: PackOfficialL1 pack <payloadDir> <outMlp> <privateKeyXml> [keyId] | verify <mlpPath>");
            return 2;
        }

        if (args[0] == "pack")
        {
            string keyId = args.Length > 4 ? args[4] : "ml-official-v1";
            using RSA key = RSA.Create();
            key.FromXmlString(File.ReadAllText(args[3]));
            MlpPackage packed = MlpPackageBuilder.Pack(args[1], args[2], key, keyId);
            MlpPackage reread = MlpPackage.Read(args[2], WidgetPackageStore.CreateOfficialInProcessKey(), true);
            Console.WriteLine("packed: " + reread.Id + " " + reread.Version + " bytes=" + new FileInfo(args[2]).Length + " sha256=" + MlpPackage.Sha256Hex(File.ReadAllBytes(args[2])));
            return 0;
        }

        if (args[0] == "verify")
        {
            string mlp = Path.GetFullPath(args[1]);
            string root = Path.Combine(Path.GetTempPath(), "ml-inprocess-verify-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var settings = new Settings(Path.Combine(root, "settings.json"));
                using var manager = new WidgetManager(Path.Combine(root, "installed"), settings);
                WidgetInstallResult result = await manager.InstallAsync(mlp, new List<string>(), true, CancellationToken.None);
                Console.WriteLine("installed via WidgetManager: " + result.PluginId + " widgets=" + result.Widgets.Count);
                var snapshot = await manager.GetWidgetsAsync(CancellationToken.None);
                if (!snapshot.Any(w => w.PluginId == result.PluginId && w.IsEnabled)) throw new Exception("package widget is not enabled after install");
                if (snapshot.Where(w => w.PluginId == result.PluginId).Any(w => w.Contribution != null && w.Contribution.Layout != null))
                    throw new Exception("package still contributes a placeholder home card layout");

                var store = manager.Packages;
                object instance = store.LoadVerifiedInProcessExtension(result.PluginId, typeof(IInProcessL1Extension),
                    path => System.Runtime.Loader.AssemblyLoadContext.Default.LoadFromStream(new MemoryStream(File.ReadAllBytes(path))));
                var extension = instance as IInProcessL1Extension;
                if (extension == null) throw new Exception("loaded instance does not implement IInProcessL1Extension");
                Console.WriteLine("in-process extension loaded & signature verified: " + extension.PluginId);
                if (!string.Equals(extension.PluginId, result.PluginId, StringComparison.Ordinal)) throw new Exception("extension PluginId mismatch");

                await manager.UninstallAsync(result.PluginId, CancellationToken.None);
                if (Directory.Exists(Path.Combine(store.PackagesDirectory, result.PluginId)))
                    throw new Exception("uninstall left package files after in-process assembly load");
                Console.WriteLine("uninstall after in-process load deleted package files cleanly");
                return 0;
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }

        return 2;
    }
}
