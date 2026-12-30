using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using MoonLauncher.Core.Json;

namespace MoonLauncher.Core.Game.Bedrock
{
    public static class BedrockCatalog
    {
        public static IList<BedrockCatalogEntry> Load()
        {
            Assembly assembly = typeof(BedrockCatalog).GetTypeInfo().Assembly;
            string resourceName = assembly.GetManifestResourceNames()
                .FirstOrDefault(name => name.EndsWith("Game.Bedrock.BedrockCatalog.json", StringComparison.Ordinal));
            if (resourceName == null)
            {
                throw new InvalidOperationException("Bedrock catalog resource missing.");
            }

            string json;
            using (Stream stream = assembly.GetManifestResourceStream(resourceName))
            using (StreamReader reader = new StreamReader(stream))
            {
                json = reader.ReadToEnd();
            }

            JNode root = JNode.Parse(json);
            JNode entries = root["entries"];
            List<BedrockCatalogEntry> result = new List<BedrockCatalogEntry>();
            if (entries == null || entries.Type != JNodeType.Array)
            {
                return result;
            }

            for (int i = 0; i < entries.Count; i++)
            {
                JNode item = entries.Get(i);
                string version = item["version"] == null ? null : item["version"].AsString();
                string channel = item["channel"] == null ? null : item["channel"].AsString();
                string updateId = item["updateId"] == null ? null : item["updateId"].AsString();
                int revision = item["revision"] == null ? 1 : (int)item["revision"].AsNumber();
                if (string.IsNullOrEmpty(version) || string.IsNullOrEmpty(updateId))
                {
                    continue;
                }

                result.Add(new BedrockCatalogEntry(version, channel, updateId, revision));
            }

            return result;
        }
    }
}
