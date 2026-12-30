using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MoonLauncher.Core.Game.Bedrock;
using Xunit;

namespace MoonLauncher.Tests.Game.Bedrock
{
    public class McpelauncherServiceTests
    {
        private sealed class FakeEnvironment
        {
            public readonly Dictionary<string, string> Variables = new Dictionary<string, string>(StringComparer.Ordinal);
            public readonly HashSet<string> Files = new HashSet<string>(StringComparer.Ordinal);
            public readonly HashSet<string> Directories = new HashSet<string>(StringComparer.Ordinal);
            public readonly Dictionary<string, string> Texts = new Dictionary<string, string>(StringComparer.Ordinal);
            public readonly List<KeyValuePair<string, string>> Started = new List<KeyValuePair<string, string>>();
            public Func<string, int> FlatpakInfoExit = _ => 0;

            public McpelauncherService Create(bool linux = true, bool mac = false)
            {
                return new McpelauncherService(
                    linux,
                    mac,
                    key => Variables.TryGetValue(key, out string value) ? value : null,
                    path => Files.Contains(path),
                    path => Directories.Contains(path),
                    _ => new List<string>(),
                    (file, args, cwd) => args.Contains("info io.mrarm.mcpelauncher") ? FlatpakInfoExit(file) : 1,
                    path => Texts[path],
                    (file, args) =>
                    {
                        Started.Add(new KeyValuePair<string, string>(file, args));
                        return new ProcessStartResult { Started = true, Pid = 1234 };
                    });
            }

            public void AddIni(string dataRoot, string content)
            {
                string path = Path.Combine(dataRoot, "profiles", "profiles.ini");
                Files.Add(path);
                Texts[path] = content;
            }
        }

        [Fact]
        public void XdgDataHomeTakesPriorityAndNativeRootWinsDuplicateNames()
        {
            var fake = new FakeEnvironment();
            fake.Variables["HOME"] = "/home/tester";
            fake.Variables["XDG_DATA_HOME"] = "/xdg";
            string xdgRoot = Path.Combine("/xdg", "mcpelauncher");
            string defaultRoot = Path.Combine("/home/tester", ".local", "share", "mcpelauncher");
            fake.AddIni(xdgRoot, "[Shared]\ndir=1.20.0\n[Default]\nversion=googleplay\n");
            fake.AddIni(defaultRoot, "[Shared]\ndir=9.9.9\n");
            fake.Directories.Add(Path.GetFullPath(Path.Combine(xdgRoot, "versions", "1.20.0")));

            var profiles = fake.Create().GetProfiles();

            Assert.Equal(2, profiles.Count);
            Assert.Equal("Default", profiles[0].Name);
            Assert.Equal("Shared", profiles[1].Name);
            Assert.True(profiles[1].IsAvailable);
            Assert.Equal(Path.GetFullPath(Path.Combine(xdgRoot, "versions", "1.20.0")), profiles[1].VersionDirectory);
        }

        [Fact]
        public void DefaultHomeAndFlatpakRootsMergeAndParseQuotesCommentsCustomDir()
        {
            var fake = new FakeEnvironment();
            fake.Variables["HOME"] = "/home/tester";
            string nativeRoot = Path.Combine("/home/tester", ".local", "share", "mcpelauncher");
            string flatpakRoot = Path.Combine("/home/tester", ".var", "app", "io.mrarm.mcpelauncher", "data", "mcpelauncher");
            fake.AddIni(nativeRoot, "\uFEFF# comment\n; another\n[General]\nfoo=bar\n[My Profile]\ndir=\"1.21 with space\"\ndataDirCustom=true\ndataDir=\"/custom/data\"\n");
            fake.Directories.Add(Path.GetFullPath(Path.Combine(nativeRoot, "versions", "1.21 with space")));
            fake.AddIni(flatpakRoot, "[FlatOnly]\nversion=googleplay\n[BrokenDir]\ndir=missing-version\n");

            var profiles = fake.Create().GetProfiles();

            Assert.Equal(new[] { "BrokenDir", "FlatOnly", "My Profile" }, profiles.Select(p => p.Name).ToArray());
            var mine = profiles.Single(p => p.Name == "My Profile");
            Assert.True(mine.IsAvailable);
            Assert.Equal(Path.GetFullPath("/custom/data"), mine.DataRootPath);
            Assert.False(profiles.Single(p => p.Name == "BrokenDir").IsAvailable);
            Assert.True(profiles.Single(p => p.Name == "FlatOnly").IsAvailable);
        }

        [Fact]
        public async Task LaunchProfileUsesUiDashPAndQuotesProfileWithSpacesWithoutShell()
        {
            var fake = new FakeEnvironment();
            fake.Variables["HOME"] = "/home/tester";
            fake.Files.Add("/usr/bin/mcpelauncher-ui-qt");
            fake.AddIni(Path.Combine("/home/tester", ".local", "share", "mcpelauncher"), "[My Profile]\nversion=googleplay\n");

            await fake.Create().LaunchProfileAsync("My Profile", CancellationToken.None);

            var started = Assert.Single(fake.Started);
            Assert.Equal("/usr/bin/mcpelauncher-ui-qt", started.Key);
            Assert.Equal("\"-p\" \"My Profile\"", started.Value);
        }

        [Fact]
        public async Task FlatpakLaunchUsesRunAppIdDashPOrder()
        {
            var fake = new FakeEnvironment();
            fake.Variables["HOME"] = "/home/tester";
            fake.Variables["PATH"] = "/usr/bin";
            fake.Files.Add(Path.Combine("/usr/bin", "flatpak"));
            fake.AddIni(Path.Combine("/home/tester", ".var", "app", "io.mrarm.mcpelauncher", "data", "mcpelauncher"), "[Flat Prof]\nversion=googleplay\n");
            var service = fake.Create();

            await service.LaunchProfileAsync("Flat Prof", CancellationToken.None);

            Assert.True(service.IsLauncherAvailable());
            var started = Assert.Single(fake.Started);
            Assert.Equal(Path.Combine("/usr/bin", "flatpak"), started.Key);
            Assert.Equal("\"run\" \"io.mrarm.mcpelauncher\" \"-p\" \"Flat Prof\"", started.Value);
        }

        [Fact]
        public async Task OpenLauncherStartsWithoutProfileFlag()
        {
            var fake = new FakeEnvironment();
            fake.Files.Add("/usr/local/bin/mcpelauncher-ui-qt");
            var service = fake.Create();

            await service.OpenLauncherAsync(CancellationToken.None);

            var started = Assert.Single(fake.Started);
            Assert.Equal(string.Empty, started.Value);
            Assert.DoesNotContain("github.com", service.GetInstallGuideUrl());
        }

        [Fact]
        public async Task MissingProfileAndMissingLauncherThrowExpectedCodes()
        {
            var noLauncher = new FakeEnvironment();
            noLauncher.Variables["HOME"] = "/home/tester";
            var missingService = noLauncher.Create();
            Assert.False(missingService.IsLauncherAvailable());
            Assert.True(missingService.IsSupportedPlatform);
            var launcherError = await Assert.ThrowsAsync<BedrockException>(() => missingService.LaunchProfileAsync("Any", CancellationToken.None));
            Assert.Equal(BedrockErrorCode.McpLauncherMissing, launcherError.Code);
            var openError = await Assert.ThrowsAsync<BedrockException>(() => missingService.OpenLauncherAsync(CancellationToken.None));
            Assert.Equal(BedrockErrorCode.McpLauncherMissing, openError.Code);

            var noProfile = new FakeEnvironment();
            noProfile.Files.Add("/usr/bin/mcpelauncher-ui-qt");
            var profileService = noProfile.Create();
            var profileError = await Assert.ThrowsAsync<BedrockException>(() => profileService.LaunchProfileAsync("Absent", CancellationToken.None));
            Assert.Equal(BedrockErrorCode.McpProfileMissing, profileError.Code);
            Assert.Empty(noProfile.Started);
        }

        [Fact]
        public void PlatformSupportUrlsAndWindowsBehavior()
        {
            var windows = new FakeEnvironment().Create(false, false);
            Assert.False(windows.IsSupportedPlatform);
            Assert.False(windows.IsLauncherAvailable());
            Assert.Equal("https://minecraft-linux.github.io/", windows.GetInstallGuideUrl());

            var mac = new FakeEnvironment { Variables = { ["HOME"] = "/Users/a" } };
            mac.Files.Add(Path.Combine("/Users/a", "Applications/Minecraft Bedrock Launcher.app/Contents/MacOS", "mcpelauncher-ui-qt"));
            var macService = mac.Create(false, true);
            Assert.True(macService.IsSupportedPlatform);
            Assert.True(macService.IsLauncherAvailable());
            Assert.Equal("https://github.com/minecraft-linux/macos-builder/releases/latest", macService.GetInstallGuideUrl());
            Assert.Equal("https://minecraft-linux.github.io/faq/index.html", macService.GetDocsUrl());

            var linux = new FakeEnvironment().Create(true, false);
            Assert.True(linux.IsSupportedPlatform);
            Assert.Equal("https://flathub.org/apps/io.mrarm.mcpelauncher", linux.GetInstallGuideUrl());
        }
    }
}
