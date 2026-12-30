using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MoonLauncher.RustMcExtension.Core
{
    public sealed class DefaultHorizonProcessRunner : IHorizonProcessRunner
    {
        private const string NotSignedInMarker = "Horizon: not signed in:";
        private const int TailCapacity = 40;

        internal static async Task WriteSessionAndCloseAsync(TextWriter writer, string sessionJson)
        {
            if (writer == null) throw new ArgumentNullException(nameof(writer));
            await writer.WriteAsync(sessionJson).ConfigureAwait(false);
            writer.Close();
        }

        internal static bool IsNotSignedInLine(string line)
        {
            return line != null && line.IndexOf(NotSignedInMarker, StringComparison.Ordinal) >= 0;
        }

        public async Task<HorizonCliResult> RunCliAsync(string exePath, string arguments, string workingDirectory, string horizonLauncherHome, TimeSpan timeout, Action<string> onLine, CancellationToken cancellationToken)
        {
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = arguments,
                WorkingDirectory = workingDirectory ?? string.Empty,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true
            };
            if (!string.IsNullOrEmpty(horizonLauncherHome)) psi.Environment["HORIZON_LAUNCHER_HOME"] = horizonLauncherHome;
            psi.Environment.Remove("HORIZON_ACCOUNT_SESSIONS");

            using (Process process = Process.Start(psi))
            {
                if (process == null) throw new InvalidOperationException("Failed to start CLI process");
                try { process.StandardInput.Close(); } catch (Exception) { }
                var tail = new Queue<string>();
                var gate = new object();
                var stdoutAll = new StringBuilder();
                var stdoutDrain = Task.Run(async () =>
                {
                    try
                    {
                        string line;
                        while ((line = await process.StandardOutput.ReadLineAsync().ConfigureAwait(false)) != null)
                        {
                            lock (gate)
                            {
                                AppendTail(tail, line);
                                if (stdoutAll.Length < 512 * 1024) stdoutAll.AppendLine(line);
                            }
                            try { onLine?.Invoke(line); } catch (Exception) { }
                        }
                    }
                    catch (Exception) { }
                });
                var stderrDrain = Task.Run(async () =>
                {
                    try
                    {
                        string line;
                        while ((line = await process.StandardError.ReadLineAsync().ConfigureAwait(false)) != null)
                        {
                            lock (gate) AppendTail(tail, line);
                        }
                    }
                    catch (Exception) { }
                });

                using (var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    cts.CancelAfter(timeout);
                    try
                    {
                        await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                        await Task.WhenAll(stdoutDrain, stderrDrain).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        try { process.Kill(true); } catch (Exception) { }
                        throw new TimeoutException("CLI step timed out");
                    }
                    catch (OperationCanceledException)
                    {
                        try { process.Kill(true); } catch (Exception) { }
                        throw;
                    }
                }
                lock (gate)
                {
                    string joined = string.Join("\n", tail);
                    return new HorizonCliResult(process.ExitCode, joined, stdoutAll.ToString());
                }
            }
        }

        public async Task<HorizonGameRunResult> RunGameWithSessionAsync(string exePath, string arguments, string workingDirectory, string horizonHome, string sessionJson, TimeSpan observeDuration, CancellationToken cancellationToken)
        {
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = arguments,
                WorkingDirectory = workingDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            ApplyGameEnvironment(psi.Environment, horizonHome);

            Process process = Process.Start(psi);
            if (process == null) throw new InvalidOperationException("Failed to start horizon-client");
            var tail = new Queue<string>();
            var gate = new object();
            int notSignedIn = 0;
            var stdoutDrain = Task.Run(async () =>
            {
                try
                {
                    string line;
                    while ((line = await process.StandardOutput.ReadLineAsync().ConfigureAwait(false)) != null)
                    {
                        lock (gate) AppendTail(tail, line);
                    }
                }
                catch (Exception) { }
            });
            var stderrDrain = Task.Run(async () =>
            {
                try
                {
                    string line;
                    while ((line = await process.StandardError.ReadLineAsync().ConfigureAwait(false)) != null)
                    {
                        lock (gate) AppendTail(tail, line);
                        if (IsNotSignedInLine(line)) Interlocked.Exchange(ref notSignedIn, 1);
                    }
                }
                catch (Exception) { }
            });

            try
            {
                await WriteSessionAndCloseAsync(process.StandardInput, sessionJson).ConfigureAwait(false);
                DateTime deadline = DateTime.UtcNow.Add(observeDuration);
                while (DateTime.UtcNow < deadline)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (Volatile.Read(ref notSignedIn) != 0)
                    {
                        try { process.Kill(true); } catch (Exception) { }
                        lock (gate) return new HorizonGameRunResult(true, TryGetExitCode(process), true, string.Join("\n", tail));
                    }
                    if (process.HasExited)
                    {
                        lock (gate) return new HorizonGameRunResult(true, TryGetExitCode(process), Volatile.Read(ref notSignedIn) != 0, string.Join("\n", tail));
                    }
                    await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
                }
                if (Volatile.Read(ref notSignedIn) != 0)
                {
                    try { process.Kill(true); } catch (Exception) { }
                    lock (gate) return new HorizonGameRunResult(true, TryGetExitCode(process), true, string.Join("\n", tail));
                }
                process.EnableRaisingEvents = true;
                process.Exited += (sender, args) =>
                {
                    try { (sender as Process)?.Dispose(); } catch (Exception) { }
                };
                if (process.HasExited) { try { process.Dispose(); } catch (Exception) { } }
                return new HorizonGameRunResult(false, 0, false, string.Empty);
            }
            catch
            {
                try { if (!process.HasExited) process.Kill(true); } catch (Exception) { }
                process.Dispose();
                throw;
            }
        }

        internal static void ApplyGameEnvironment(IDictionary<string, string> env, string horizonHome)
        {
            env["HORIZON_HOME"] = horizonHome;
            env.Remove("HORIZON_RUNTIME_ENTRY");
            env.Remove("HORIZON_RUNTIME_HOLDER");
            env.Remove("HORIZON_LAUNCHER_HOME");
            env.Remove("HORIZON_ACCOUNT_SESSIONS");
        }

        private static int TryGetExitCode(Process process)
        {
            try { return process.HasExited ? process.ExitCode : 0; } catch (Exception) { return -1; }
        }

        private static void AppendTail(Queue<string> queue, string line)
        {
            queue.Enqueue(line ?? string.Empty);
            while (queue.Count > TailCapacity) queue.Dequeue();
        }
    }
}
