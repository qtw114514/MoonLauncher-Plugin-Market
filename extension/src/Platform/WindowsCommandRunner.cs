using System;
using MoonLauncher.Core.Platform;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MoonLauncher.BedrockExtension.Platform
{
    public sealed class WindowsCommandResult
    {
        public WindowsCommandResult(int exitCode, string standardOutput, string standardError, bool started = true)
        {
            ExitCode = exitCode;
            StandardOutput = standardOutput ?? string.Empty;
            StandardError = standardError ?? string.Empty;
            Started = started;
        }

        public int ExitCode { get; private set; }
        public string StandardOutput { get; private set; }
        public string StandardError { get; private set; }
        public bool Started { get; set; }
    }

    public interface IWindowsCommandRunner
    {
        Task<WindowsCommandResult> RunAsync(string fileName, string arguments, TimeSpan timeout, CancellationToken cancellationToken);
        Task<WindowsCommandResult> RunElevatedAsync(string fileName, string arguments, TimeSpan timeout, CancellationToken cancellationToken);
    }

    public sealed class WindowsCommandRunner : IWindowsCommandRunner
    {
        public Task<WindowsCommandResult> RunAsync(string fileName, string arguments, TimeSpan timeout, CancellationToken cancellationToken)
        {
            return RunInternalAsync(fileName, arguments, timeout, cancellationToken, false);
        }

        public Task<WindowsCommandResult> RunElevatedAsync(string fileName, string arguments, TimeSpan timeout, CancellationToken cancellationToken)
        {
            return RunInternalAsync(fileName, arguments, timeout, cancellationToken, true);
        }

        private static async Task<WindowsCommandResult> RunInternalAsync(string fileName, string arguments, TimeSpan timeout, CancellationToken cancellationToken, bool elevated)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var startInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments ?? string.Empty,
                UseShellExecute = elevated,
                CreateNoWindow = !elevated,
                RedirectStandardOutput = !elevated,
                RedirectStandardError = !elevated,
            };
            if (elevated)
            {
                startInfo.Verb = "runas";
            }
            else
            {
                startInfo.StandardOutputEncoding = Encoding.UTF8;
                startInfo.StandardErrorEncoding = Encoding.UTF8;
            }

            Process process;
            try
            {
                process = Process.Start(startInfo);
            }
            catch (Win32Exception ex)
            {
                return new WindowsCommandResult(-1, string.Empty, ex.Message, false);
            }
            catch (InvalidOperationException ex)
            {
                return new WindowsCommandResult(-1, string.Empty, ex.Message, false);
            }

            if (process == null)
            {
                return new WindowsCommandResult(-1, string.Empty, "Process.Start returned null", false);
            }

            using (process)
            {
                var exited = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                process.EnableRaisingEvents = true;
                process.Exited += delegate { exited.TrySetResult(true); };

                Task<string> stdoutTask = elevated ? Task.FromResult(string.Empty) : process.StandardOutput.ReadToEndAsync();
                Task<string> stderrTask = elevated ? Task.FromResult(string.Empty) : process.StandardError.ReadToEndAsync();

                if (process.HasExited)
                {
                    exited.TrySetResult(true);
                }

                var cancelSource = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                using (cancellationToken.Register(delegate { cancelSource.TrySetResult(true); }))
                {
                    Task delay = Task.Delay(timeout <= TimeSpan.Zero ? TimeSpan.FromMinutes(3) : timeout);
                    Task completed = await Task.WhenAny(exited.Task, delay, cancelSource.Task).ConfigureAwait(false);
                    if (completed != exited.Task)
                    {
                        PlatformInfo.TerminateProcessTree(process);
                        try
                        {
                            await exited.Task.WaitAsyncOrDefault(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                        }
                        catch (Exception)
                        {
                        }

                        string partialOut = await ReadCompletedAsync(stdoutTask).ConfigureAwait(false);
                        string partialErr = await ReadCompletedAsync(stderrTask).ConfigureAwait(false);
                        string reason = cancelSource.Task.IsCompleted ? "cancelled" : "timeout";
                        return new WindowsCommandResult(-1, partialOut, string.IsNullOrWhiteSpace(partialErr) ? reason : partialErr + "\n" + reason, true);
                    }
                }

                int exitCode = process.ExitCode;
                string output = await ReadCompletedAsync(stdoutTask).ConfigureAwait(false);
                string error = await ReadCompletedAsync(stderrTask).ConfigureAwait(false);
                return new WindowsCommandResult(exitCode, output, error, true);
            }
        }

        private static async Task<string> ReadCompletedAsync(Task<string> task)
        {
            try
            {
                Task finished = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false);
                return finished == task ? await task.ConfigureAwait(false) : string.Empty;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }
    }

    internal static class WindowsCommandTaskExtensions
    {
        public static async Task<bool> WaitAsyncOrDefault(this Task task, TimeSpan timeout)
        {
            Task completed = await Task.WhenAny(task, Task.Delay(timeout)).ConfigureAwait(false);
            if (completed != task)
            {
                return false;
            }

            await task.ConfigureAwait(false);
            return true;
        }
    }
}
