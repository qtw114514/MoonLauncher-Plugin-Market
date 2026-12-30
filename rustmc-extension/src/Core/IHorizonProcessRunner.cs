using System;
using System.Threading;
using System.Threading.Tasks;

namespace MoonLauncher.RustMcExtension.Core
{
    public sealed class HorizonCliResult
    {
        public HorizonCliResult(int exitCode, string tailText, string stdoutText)
        {
            ExitCode = exitCode;
            TailText = tailText ?? string.Empty;
            StdoutText = stdoutText ?? string.Empty;
        }

        public int ExitCode { get; }
        public string TailText { get; }
        public string StdoutText { get; }
    }

    public sealed class HorizonGameRunResult
    {
        public HorizonGameRunResult(bool exitedEarly, int exitCode, bool sawNotSignedIn, string tailText)
        {
            ExitedEarly = exitedEarly;
            ExitCode = exitCode;
            SawNotSignedIn = sawNotSignedIn;
            TailText = tailText ?? string.Empty;
        }

        public bool ExitedEarly { get; }
        public int ExitCode { get; }
        public bool SawNotSignedIn { get; }
        public string TailText { get; }
    }

    public interface IHorizonProcessRunner
    {
        Task<HorizonCliResult> RunCliAsync(string exePath, string arguments, string workingDirectory, string horizonLauncherHome, TimeSpan timeout, Action<string> onLine, CancellationToken cancellationToken);
        Task<HorizonGameRunResult> RunGameWithSessionAsync(string exePath, string arguments, string workingDirectory, string horizonHome, string sessionJson, TimeSpan observeDuration, CancellationToken cancellationToken);
    }
}
