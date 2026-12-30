using System.Collections.Generic;

namespace MoonLauncher.Core.Game.Bedrock
{
    public sealed class BedrockDependencyRequirement
    {
        public string Name { get; set; }
        public string MinVersion { get; set; }
        public string Architecture { get; set; }
        public string Publisher { get; set; }
    }

    public sealed class BedrockManifestInfo
    {
        public string IdentityName { get; set; }
        public string Publisher { get; set; }
        public string PackageVersion { get; set; }
        public string Architecture { get; set; }
        public string Executable { get; set; }
        public string ApplicationId { get; set; }
        public IList<BedrockDependencyRequirement> Dependencies { get; set; } = new List<BedrockDependencyRequirement>();
    }
}
