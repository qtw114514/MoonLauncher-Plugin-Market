using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MoonLauncher.Core.Game;
using MoonLauncher.RustMcExtension.Core;
using Xunit;

namespace MoonLauncher.RustMcExtension.Tests
{
    public class AutoLaunchTests
    {
        private const string Token = "secret-minecraft-token-value";

        private static IGameSession NewSession(string xuid = "1234567890") => new StubGameSession { PlayerName = "qtw114514", Uuid = "123e4567-e89b-12d3-a456-426614174000", AccessToken = Token, UserType = "msa", Xuid = xuid };

        [Fact]
        public void BuildSessionJson_UsesExactSnakeCaseKeysAndConditionalXuid()
        {
            using (var doc = JsonDocument.Parse(RustMcRuntimeService.BuildSessionJson(NewSession())))
            {
                var props = doc.RootElement.EnumerateObject().Select(p => p.Name).OrderBy(x => x).ToArray();
                Assert.Equal(new[] { "access_token", "name", "user_type", "uuid", "xuid" }, props);
                Assert.Equal("qtw114514", doc.RootElement.GetProperty("name").GetString());
                Assert.Equal(Token, doc.RootElement.GetProperty("access_token").GetString());
                Assert.Equal("msa", doc.RootElement.GetProperty("user_type").GetString());
                Assert.Equal("1234567890", doc.RootElement.GetProperty("xuid").GetString());
            }
            using (var doc = JsonDocument.Parse(RustMcRuntimeService.BuildSessionJson(NewSession(""))))
            {
                Assert.False(doc.RootElement.TryGetProperty("xuid", out _));
            }
        }

        [Fact]
        public void BuildClientArguments_HasOfficialOrderPathsAndNeverLeaksToken()
        {
            string args = RustMcRuntimeService.BuildClientArguments("C:\\data\\res", "C:\\pkg\\instance");
            int r = args.IndexOf("--resources \"C:\\data\\res\"", StringComparison.Ordinal);
            int g = args.IndexOf("--game-dir \"C:\\pkg\\instance\"", StringComparison.Ordinal);
            int h = args.IndexOf("--home \"C:\\pkg\\instance\"", StringComparison.Ordinal);
            Assert.True(r >= 0 && g > r && h > g);
            Assert.Contains("--width 1280 --height 720 --session-stdin", args);
            Assert.DoesNotContain(Token, args);
        }

        [Fact]
        public async Task WriteSessionAndClose_And_NotSignedInMarkerWork()
        {
            var writer = new RecordingWriter();
            await DefaultHorizonProcessRunner.WriteSessionAndCloseAsync(writer, "{\"name\":\"a\"}");
            Assert.Equal("{\"name\":\"a\"}", writer.Written);
            Assert.True(writer.Closed);
            Assert.True(DefaultHorizonProcessRunner.IsNotSignedInLine("2026 WARN Horizon: not signed in: invalid token"));
            Assert.False(DefaultHorizonProcessRunner.IsNotSignedInLine("Horizon started normally"));
        }

        [Fact]
        public async Task LaunchAuto_NotSignedInResultIsFailureNotSuccess()
        {
            var runner = new FakeHorizonRunner { GameResult = new HorizonGameRunResult(true, 1, true, "Horizon: not signed in: rejected") };
            var service = MakeService(runner, NewSession());
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.LaunchAutoAsync(service.ListInstalled().First(), null, CancellationToken.None));
            Assert.Equal(L.Plugin.ErrorSessionRejected, ex.Message);
        }

        [Fact]
        public async Task LaunchAuto_EarlyExitIsFailureAndSurvivalIsSuccess()
        {
            var runnerEarly = new FakeHorizonRunner { GameResult = new HorizonGameRunResult(true, 2, false, "error: unknown option") };
            var svcEarly = MakeService(runnerEarly, NewSession());
            await Assert.ThrowsAsync<InvalidOperationException>(() => svcEarly.LaunchAutoAsync(svcEarly.ListInstalled().First(), null, CancellationToken.None));

            var runnerOk = new FakeHorizonRunner { GameResult = new HorizonGameRunResult(false, 0, false, "") };
            var svcOk = MakeService(runnerOk, NewSession());
            Assert.True(await svcOk.LaunchAutoAsync(svcOk.ListInstalled().First(), null, CancellationToken.None));
            Assert.Equal(Token, JsonDocument.Parse(runnerOk.LastSessionJson).RootElement.GetProperty("access_token").GetString());
            Assert.Contains("--session-stdin", runnerOk.LastGameArguments);
            Assert.DoesNotContain(Token, runnerOk.LastGameArguments);
        }

        [Fact]
        public async Task LaunchAuto_WhenCheckPassesSkipsPrepareDownload()
        {
            var runner = new FakeHorizonRunner { CheckExitBeforePrepare = 0, GameResult = new HorizonGameRunResult(false, 0, false, "") };
            var service = MakeService(runner, NewSession());
            Assert.True(await service.LaunchAutoAsync(service.ListInstalled().First(), null, CancellationToken.None));
            Assert.Equal(0, runner.PrepareCount);
            Assert.Contains(runner.Calls, c => c.args.StartsWith("--check", StringComparison.Ordinal));
        }

        [Fact]
        public async Task LaunchAuto_WhenCheckFailsRunsPrepareDownloadThenRechecks()
        {
            var runner = new FakeHorizonRunner { CheckExitBeforePrepare = 1, GameResult = new HorizonGameRunResult(false, 0, false, "") };
            var service = MakeService(runner, NewSession());
            Assert.True(await service.LaunchAutoAsync(service.ListInstalled().First(), null, CancellationToken.None));
            Assert.Equal(1, runner.PrepareCount);
            Assert.True(runner.CheckCountAfterPrepare >= 1);
        }

        [Fact]
        public async Task LaunchAuto_MissingSessionThrowsLocalizedAccountHintWithoutStarting()
        {
            var runner = new FakeHorizonRunner { GameResult = new HorizonGameRunResult(false, 0, false, "") };
            string root = CoreRuntimeTests.TempRoot();
            try
            {
                var service = new RustMcRuntimeService(root, sessionProvider: _ => Task.FromResult<IGameSession>(null), processRunner: runner);
                string pkgDir = Path.Combine(service.VersionsDirectory, "v");
                Directory.CreateDirectory(pkgDir);
                string exe = Path.Combine(pkgDir, "horizon-client.exe");
                File.WriteAllText(exe, "x");
                var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.LaunchAutoAsync(new RustMcLocalPackage { DirectoryPath = pkgDir, ExecutablePath = exe }, null, CancellationToken.None));
                Assert.Equal(L.Plugin.ErrorNoJavaAccount, ex.Message);
                Assert.Equal(0, runner.GameCalls);
                Assert.Empty(runner.Calls);
            }
            finally { Directory.Delete(root, true); }
        }

        [Fact]
        public async Task LaunchAuto_ConcurrentSecondCallIsIgnoredAndRunsOnlyOnePreparation()
        {
            var runner = new FakeHorizonRunner { InstallDelayMs = 250, GameResult = new HorizonGameRunResult(false, 0, false, "") };
            var service = MakeService(runner, NewSession());
            RustMcLocalPackage pkg = service.ListInstalled().First();
            Task<bool> first = service.LaunchAutoAsync(pkg, null, CancellationToken.None);
            await Task.Delay(60);
            bool second = await service.LaunchAutoAsync(pkg, null, CancellationToken.None);
            bool firstResult = await first;
            Assert.True(firstResult);
            Assert.False(second);
            Assert.Equal(0, runner.InstallCount);
            Assert.Equal(1, runner.GameCalls);
        }

        private static RustMcRuntimeService MakeService(FakeHorizonRunner runner, IGameSession session)
        {
            string root = CoreRuntimeTests.TempRoot();
            var service = new RustMcRuntimeService(root, sessionProvider: _ => Task.FromResult(session), processRunner: runner, observeSeconds: 1);
            string pkgDir = Path.Combine(service.VersionsDirectory, "nightly-2026-12-29-fbf1ec3");
            Directory.CreateDirectory(pkgDir);
            File.WriteAllText(Path.Combine(pkgDir, "horizon-client.exe"), "client-stub");
            File.WriteAllText(Path.Combine(pkgDir, "horizon-prepare.exe"), "prep-stub");
            File.WriteAllText(Path.Combine(pkgDir, "research-lock.json"), "{\"minecraft\":{\"version\":\"26.4.1\"}}");
            service.VanillaFilesOverride = (_, _, _) => Task.FromResult(new RustMcRuntimeService.VanillaInputSet
            {
                VersionJson = "C:\\fake\\26.4.1.json",
                ClientJar = "C:\\fake\\26.4.1.jar",
                ServerJar = "C:\\fake\\server.jar",
                LibrariesDir = "C:\\fake\\libraries",
                AssetsDir = "C:\\fake\\assets",
                JavaHome = "C:\\fake\\java25"
            });
            return service;
        }

        private sealed class StubGameSession : IGameSession
        {
            public string PlayerName { get; set; }
            public string Uuid { get; set; }
            public string AccessToken { get; set; }
            public string UserType { get; set; }
            public string Xuid { get; set; }
        }

        private sealed class RecordingWriter : StringWriter
        {
            public string Written;
            public bool Closed;
            public override Task WriteAsync(string value) { Written = value; return Task.CompletedTask; }
            public override void Close() { Closed = true; base.Close(); }
        }

        private sealed class FakeHorizonRunner : IHorizonProcessRunner
        {
            public List<(string exe, string args)> Calls { get; } = new List<(string, string)>();
            public int PrepareCount;
            public int InstallCount;
            public int CheckCountAfterPrepare;
            public int CheckExitBeforePrepare = 0;
            public int InstallDelayMs;
            public int GameCalls;
            public string LastSessionJson;
            public string LastGameArguments;
            public string LastGameExe;
            public string LastWorkingDirectory;
            public Dictionary<string, string> LastEnvironment;
            public HorizonGameRunResult GameResult = new HorizonGameRunResult(false, 0, false, "");

            public async Task<HorizonCliResult> RunCliAsync(string exePath, string arguments, string workingDirectory, string horizonLauncherHome, TimeSpan timeout, Action<string> onLine, CancellationToken cancellationToken)
            {
                lock (Calls) Calls.Add((exePath, arguments));
                if (arguments.StartsWith("--json install", StringComparison.Ordinal))
                {
                    InstallCount++;
                    if (InstallDelayMs > 0) await Task.Delay(InstallDelayMs, cancellationToken);
                    string versionDir = Path.Combine(horizonLauncherHome, "versions", "0.2.163");
                    Directory.CreateDirectory(versionDir);
                    File.WriteAllText(Path.Combine(versionDir, "horizon-client.exe"), "x");
                    File.WriteAllText(Path.Combine(versionDir, "horizon-prepare.exe"), "x");
                    File.WriteAllText(Path.Combine(versionDir, "research-lock.json"), "{\"minecraft\":{\"version\":\"26.4.1\"}}");
                    return new HorizonCliResult(0, "", "{\"installed\":\"0.2.163\",\"prepared\":false}");
                }
                if (arguments.StartsWith("--check", StringComparison.Ordinal))
                {
                    if (PrepareCount > 0) { CheckCountAfterPrepare++; return new HorizonCliResult(0, "ok", ""); }
                    return new HorizonCliResult(CheckExitBeforePrepare, "not ready", "");
                }
                if (arguments.StartsWith("--prepare ", StringComparison.Ordinal))
                {
                    PrepareCount++;
                    return new HorizonCliResult(0, "prepared", "");
                }
                return new HorizonCliResult(0, "", "");
            }

            public async Task<HorizonGameRunResult> RunGameWithSessionAsync(string exePath, string arguments, string workingDirectory, string horizonHome, string sessionJson, TimeSpan observeDuration, CancellationToken cancellationToken)
            {
                if (InstallDelayMs > 0) await Task.Delay(InstallDelayMs, cancellationToken);
                GameCalls++;
                LastGameExe = exePath;
                LastWorkingDirectory = workingDirectory;
                var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["HORIZON_RUNTIME_ENTRY"] = "bad", ["HORIZON_RUNTIME_HOLDER"] = "bad", ["HORIZON_LAUNCHER_HOME"] = "bad", ["HORIZON_ACCOUNT_SESSIONS"] = "bad" };
                DefaultHorizonProcessRunner.ApplyGameEnvironment(env, horizonHome);
                LastEnvironment = env;
                LastSessionJson = sessionJson;
                LastGameArguments = arguments;
                return GameResult;
            }
        }

        [Fact]
        public void FindMissingLibraryArtifacts_DetectsMissingAndSha1Mismatch()
        {
            string dir = CoreRuntimeTests.TempRoot();
            try
            {
                string libDir = Path.Combine(dir, "libraries");
                Directory.CreateDirectory(libDir);
                string good = Path.Combine(libDir, "a", "good.jar");
                Directory.CreateDirectory(Path.GetDirectoryName(good));
                File.WriteAllText(good, "hello");
                string goodSha;
                using (var sha = System.Security.Cryptography.SHA1.Create()) goodSha = BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(good))).Replace("-", "").ToLowerInvariant();
                string manifest = Path.Combine(dir, "manifest.json");
                File.WriteAllText(manifest, "{\"libraries\":[{\"downloads\":{\"artifact\":{\"path\":\"a/good.jar\",\"url\":\"https://u/good.jar\",\"sha1\":\"" + goodSha + "\"}}},{\"downloads\":{\"artifact\":{\"path\":\"b/missing.jar\",\"url\":\"https://u/missing.jar\",\"sha1\":\"abc\"}}}]}");
                var missing = RustMcRuntimeService.FindMissingLibraryArtifacts(manifest, libDir);
                Assert.Single(missing);
                Assert.Equal("b/missing.jar", missing[0].RelPath);
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public async Task LaunchAuto_ReusesAlreadyReadyBuildWithoutRunningInstallLatest()
        {
            var runner = new FakeHorizonRunner { CheckExitBeforePrepare = 0, GameResult = new HorizonGameRunResult(false, 0, false, "") };
            var service = MakeService(runner, NewSession());
            string existingDir = Path.Combine(service.OfficialDataDirectory, "versions", "nightly-2026-12-29-fbf1ec3");
            Directory.CreateDirectory(existingDir);
            File.WriteAllText(Path.Combine(existingDir, "horizon-client.exe"), "x");
            File.WriteAllText(Path.Combine(existingDir, "horizon-prepare.exe"), "x");
            File.WriteAllText(Path.Combine(existingDir, "research-lock.json"), "{\"minecraft\":{\"version\":\"26.4.1\"}}");
            Assert.True(await service.LaunchAutoAsync(service.ListInstalled().First(), null, CancellationToken.None));
            Assert.Equal(0, runner.InstallCount);
            Assert.Equal(0, runner.PrepareCount);
            Assert.Contains("standalone-build", runner.LastGameExe);
        }

        [Fact]
        public async Task LaunchAuto_StartsFromStandaloneMirrorOutsideOfficialDataWithCleanEnvironment()
        {
            var runner = new FakeHorizonRunner { CheckExitBeforePrepare = 0, GameResult = new HorizonGameRunResult(false, 0, false, "") };
            var service = MakeService(runner, NewSession());
            Assert.True(await service.LaunchAutoAsync(service.ListInstalled().First(), null, CancellationToken.None));
            Assert.NotNull(runner.LastGameExe);
            Assert.Contains("standalone-build", runner.LastGameExe, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("official-data", runner.LastGameExe, StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(runner.LastGameExe));
            Assert.Contains("--session-stdin", runner.LastGameArguments);
            Assert.DoesNotContain(Token, runner.LastGameArguments);
            Assert.Contains("--resources", runner.LastGameArguments);
            Assert.DoesNotContain("standalone-build", ExtractResourceArg(runner.LastGameArguments), StringComparison.OrdinalIgnoreCase);
            Assert.False(runner.LastEnvironment.ContainsKey("HORIZON_RUNTIME_ENTRY"));
            Assert.False(runner.LastEnvironment.ContainsKey("HORIZON_RUNTIME_HOLDER"));
            Assert.False(runner.LastEnvironment.ContainsKey("HORIZON_LAUNCHER_HOME"));
            Assert.False(runner.LastEnvironment.ContainsKey("HORIZON_ACCOUNT_SESSIONS"));
            Assert.Equal(ExtractOptionArg(runner.LastGameArguments, "--home"), runner.LastEnvironment["HORIZON_HOME"]);
        }

        private static string ExtractResourceArg(string args) => ExtractOptionArg(args, "--resources");

        private static string ExtractOptionArg(string args, string option)
        {
            string key = option + " \"";
            int i = args.IndexOf(key, StringComparison.Ordinal);
            if (i < 0) return string.Empty;
            int end = args.IndexOf('"', i + key.Length);
            return end > i ? args.Substring(i + key.Length, end - i - key.Length) : string.Empty;
        }
    }
}
