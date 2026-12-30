using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using MoonLauncher.RustMcExtension.Core;
using Xunit;

namespace MoonLauncher.RustMcExtension.Tests
{
    public class CommunityAndStandaloneTests
    {
        private const string FakeIndex = """
        {
          "revoked": [ { "id": "bad-mod", "sha256": "" }, { "id": "ok-name", "sha256": "deadbeef00000000000000000000000000000000000000000000000000000000" } ],
          "projects": [
            { "id": "good-mod", "kind": "mod", "name": "Nice Mod", "summary": "Adds blocks", "authors": ["alice", "bob"], "icon": "https://img/a.png", "versions": [ { "version": "1.2", "game": "26.4.1", "file": { "name": "nice.hmod", "url": "https://dl/a.hmod", "size": 4, "sha256": "" } } ] },
            { "id": "native-x", "kind": "native-mod", "name": "Native Source", "summary": "source only", "authors": ["c"], "versions": [ { "version": "1", "game": "26.4.1", "file": { "name": "src.zip", "url": "https://dl/n.zip", "size": 4 } } ] },
            { "id": "sh-1", "kind": "shader", "name": "Shader A", "summary": "pretty", "authors": ["s"], "versions": [ { "version": "2", "game": "26.4", "file": { "name": "a.hshader", "url": "https://dl/a.hshader", "size": 4 } } ] },
            { "id": "sh-2", "kind": "shaderpack", "name": "Pack B", "summary": "pack", "authors": ["s"], "versions": [ { "version": "2", "game": "26.4", "file": { "name": "b.zip", "url": "https://dl/b.zip", "size": 4 } } ] },
            { "id": "rp-1", "kind": "resourcepack", "name": "Pack R", "summary": "tex", "authors": ["r"], "versions": [ { "version": "3", "game": "26.4", "file": { "name": "r.zip", "url": "https://dl/r.zip", "size": 4 } } ] },
            { "id": "bad-mod", "kind": "mod", "name": "Revoked Id", "summary": "", "versions": [ { "version": "1", "file": { "name": "bad.hmod", "url": "https://dl/bad.hmod" } } ] },
            { "id": "sha-bad", "kind": "mod", "name": "Revoked Sha", "summary": "", "versions": [ { "version": "1", "file": { "name": "s.hmod", "url": "https://dl/s.hmod", "sha256": "deadbeef00000000000000000000000000000000000000000000000000000000" } } ] }
          ]
        }
        """;

        private static string MakeCatalogTemp(out string gameDir, out string sourceDir)
        {
            string root = CoreRuntimeTests.TempRoot();
            gameDir = Path.Combine(root, "game-instance");
            sourceDir = Path.Combine(root, "src");
            Directory.CreateDirectory(sourceDir);
            return root;
        }

        private static HorizonCommunityItem ParseOne(string kind, string id, string fileName, string content)
        {
            string sha;
            using (var h = SHA256.Create()) sha = BitConverter.ToString(h.ComputeHash(System.Text.Encoding.UTF8.GetBytes(content))).Replace("-", "").ToLowerInvariant();
            return new HorizonCommunityItem { Id = id, Kind = kind, Name = id, FileName = fileName, Sha256 = sha, Size = System.Text.Encoding.UTF8.GetByteCount(content) };
        }

        [Fact]
        public void ParseIndex_FiltersKindsAndRevoked()
        {
            List<HorizonCommunityItem> all = HorizonCommunityCatalogService.ParseIndex(FakeIndex);
            Assert.Equal(5, all.Count);
            Assert.Equal(1, all.Count(i => HorizonCommunityCatalogService.MatchesCategory("mods", i)));
            Assert.Equal(2, all.Count(i => HorizonCommunityCatalogService.MatchesCategory("shaders", i)));
            Assert.Equal(1, all.Count(i => HorizonCommunityCatalogService.MatchesCategory("resourcepacks", i)));
            Assert.DoesNotContain(all, i => i.Id == "bad-mod" || i.Id == "sha-bad");
            Assert.DoesNotContain(all.Where(i => HorizonCommunityCatalogService.MatchesCategory("mods", i)), i => i.Kind == "native-mod");
            HorizonCommunityItem mod = all.First(i => i.Kind == "mod");
            Assert.Equal("alice, bob", mod.AuthorsText);
            Assert.Equal("https://dl/a.hmod", mod.DownloadUrl);
            Assert.Equal("nice.hmod", mod.FileName);
        }

        [Fact]
        public void Install_ModLandsInRootAndUpsertsEnableFilePreservingOtherLines()
        {
            string root = MakeCatalogTemp(out string gameDir, out string src);
            try
            {
                var catalog = new HorizonCommunityCatalogService(root, gameDir);
                string srcFile = Path.Combine(src, "mod.bin");
                File.WriteAllText(srcFile, "hello");
                Directory.CreateDirectory(Path.Combine(gameDir, "horizon-mods"));
                File.WriteAllText(Path.Combine(gameDir, "horizon-mods.txt"), "custom.keep=yes\nmod.other:true\nmod.m1:false\n");
                var item = ParseOne("mod", "m1", "nice.hmod", "hello");
                catalog.InstallDownloadedFile(srcFile, item);
                Assert.True(File.Exists(Path.Combine(gameDir, "horizon-mods", "nice.hmod")));
                Assert.False(Directory.Exists(Path.Combine(gameDir, "horizon-mods", "m1")));
                string[] lines = File.ReadAllLines(Path.Combine(gameDir, "horizon-mods.txt"));
                Assert.Contains("custom.keep=yes", lines);
                Assert.Contains("mod.other:true", lines);
                Assert.Contains("mod.m1:true", lines);
                Assert.DoesNotContain("mod.m1:false", lines);
            }
            finally { Directory.Delete(root, true); }
        }

        [Fact]
        public void Install_PacksAndShadersLandInExpectedDirectories()
        {
            string root = MakeCatalogTemp(out string gameDir, out string src);
            try
            {
                var catalog = new HorizonCommunityCatalogService(root, gameDir);
                string srcFile = Path.Combine(src, "data.bin");
                File.WriteAllText(srcFile, "packdata");
                catalog.InstallDownloadedFile(srcFile, ParseOne("resourcepack", "rp", "r.zip", "packdata"));
                catalog.InstallDownloadedFile(srcFile, ParseOne("shader", "s1", "s.hshader", "packdata"));
                catalog.InstallDownloadedFile(srcFile, ParseOne("shaderpack", "s2", "sp.zip", "packdata"));
                Assert.True(File.Exists(Path.Combine(gameDir, "resourcepacks", "r.zip")));
                Assert.True(File.Exists(Path.Combine(gameDir, "shaderpacks", "s.hshader")));
                Assert.True(File.Exists(Path.Combine(gameDir, "shaderpacks", "sp.zip")));
            }
            finally { Directory.Delete(root, true); }
        }

        [Fact]
        public void MirrorStandalone_SkipsLocalCratesToolsButCopiesRest()
        {
            string root = CoreRuntimeTests.TempRoot();
            try
            {
                string vd = Path.Combine(root, "official-data", "versions", "nightly-test");
                Directory.CreateDirectory(Path.Combine(vd, ".local"));
                Directory.CreateDirectory(Path.Combine(vd, "crates"));
                Directory.CreateDirectory(Path.Combine(vd, "tools"));
                Directory.CreateDirectory(Path.Combine(vd, "exporters"));
                Directory.CreateDirectory(Path.Combine(vd, "mods"));
                File.WriteAllText(Path.Combine(vd, "horizon-client.exe"), "exe-bytes");
                File.WriteAllText(Path.Combine(vd, "dxcompiler.dll"), "dll");
                File.WriteAllText(Path.Combine(vd, ".local", "cache.bin"), "skip");
                File.WriteAllText(Path.Combine(vd, "crates", "a.rs"), "skip");
                File.WriteAllText(Path.Combine(vd, "tools", "b.py"), "skip");
                File.WriteAllText(Path.Combine(vd, "exporters", "a.json"), "{}");
                File.WriteAllText(Path.Combine(vd, "mods", "m.hmod"), "m");
                string outDir = RustMcRuntimeService.MirrorStandaloneBuild(vd, root);
                Assert.Contains("standalone-build", outDir);
                Assert.DoesNotContain("official-data", outDir);
                Assert.True(File.Exists(Path.Combine(outDir, "horizon-client.exe")));
                Assert.True(File.Exists(Path.Combine(outDir, "exporters", "a.json")));
                Assert.True(File.Exists(Path.Combine(outDir, "mods", "m.hmod")));
                Assert.False(Directory.Exists(Path.Combine(outDir, ".local")));
                Assert.False(Directory.Exists(Path.Combine(outDir, "crates")));
                Assert.False(Directory.Exists(Path.Combine(outDir, "tools")));
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
