using System;

namespace MoonLauncher.Core.Game.Bedrock
{
    public enum BedrockErrorCode
    {
        InvalidUpdateId,
        Fe3Failed,
        NoPackageUrl,
        HashMismatch,
        InvalidPackage,
        UnsupportedIdentity,
        NotWindows,
        DeveloperModeRequired,
        OfficialPackageConflict,
        DeploymentFailed,
        DependencyMissing,
        LaunchFailed,
        McpLauncherMissing,
        McpProfileMissing,
        BedrockLoginRequired,
    }

    public sealed class BedrockException : Exception
    {
        public BedrockException(BedrockErrorCode code, string detail = null, Exception innerException = null)
            : base(detail ?? code.ToString(), innerException)
        {
            Code = code;
            Detail = detail ?? string.Empty;
        }

        public BedrockErrorCode Code { get; private set; }
        public string Detail { get; private set; }
    }
}
