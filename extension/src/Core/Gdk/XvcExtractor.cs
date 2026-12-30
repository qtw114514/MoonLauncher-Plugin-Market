using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;

namespace MoonLauncher.Core.Game.Bedrock.Gdk
{
    public static class XvcExtractor
    {
        public static void Extract(string inputMsixvcFile, string outputDirectory, IList<string> cikHex96List, IProgress<double> progress, CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(inputMsixvcFile) || !File.Exists(inputMsixvcFile))
                throw new FileNotFoundException("XVC input file does not exist", inputMsixvcFile);
            if (string.IsNullOrEmpty(outputDirectory))
                throw new ArgumentException("Output directory is required", nameof(outputDirectory));
            if (File.Exists(outputDirectory))
                throw new IOException("Output path is a file: " + outputDirectory);
            if (Directory.Exists(outputDirectory) && Directory.GetFileSystemEntries(outputDirectory).Length > 0)
                throw new IOException("Output directory is not empty: " + outputDirectory);
            if (cikHex96List == null || cikHex96List.Count == 0)
                throw new ArgumentException("At least one CIK is required", nameof(cikHex96List));

            var keys = new List<XvcContentKey>();
            foreach (var hex in cikHex96List)
                keys.Add(new XvcContentKey(ParseHex48(hex)));

            Directory.CreateDirectory(outputDirectory);
            using (var container = new XvcContainer(inputMsixvcFile))
            {
                container.Parse();
                container.Extract(outputDirectory, keys, progress, cancellationToken);
            }
        }

        internal static byte[] ParseHex48(string hex)
        {
            if (hex == null || hex.Length != 96)
                throw new ArgumentException("CIK must be 96 hex characters (48 bytes)", nameof(hex));
            var bytes = new byte[48];
            for (var i = 0; i < 48; i++)
            {
                int hi = HexValue(hex[i * 2]);
                int lo = HexValue(hex[i * 2 + 1]);
                if (hi < 0 || lo < 0)
                    throw new ArgumentException("CIK contains invalid hex characters", nameof(hex));
                bytes[i] = (byte)((hi << 4) | lo);
            }
            if (bytes.Length != 48)
                throw new ArgumentException("CIK must decode to 48 bytes", nameof(hex));
            return bytes;
        }

        private static int HexValue(char c)
        {
            if (c >= '0' && c <= '9') return c - '0';
            if (c >= 'a' && c <= 'f') return c - 'a' + 10;
            if (c >= 'A' && c <= 'F') return c - 'A' + 10;
            return -1;
        }

        internal static string SafeCombinePath(string root, string relative)
        {
            if (string.IsNullOrWhiteSpace(root))
                throw new ArgumentException("Root directory is required", nameof(root));
            if (string.IsNullOrWhiteSpace(relative))
                throw new InvalidDataException("Package entry path is empty");
            if (relative.IndexOf('\0') >= 0)
                throw new InvalidDataException("Package entry path contains a null character");
            if (relative.IndexOf(':') >= 0 || Path.IsPathRooted(relative))
                throw new InvalidDataException("Package entry path must be relative: " + relative);

            var segments = relative.Split(new char[] { '/', '\\' }, StringSplitOptions.None);
            foreach (var segment in segments)
            {
                if (segment == "..")
                    throw new InvalidDataException("Package entry path contains parent traversal: " + relative);
            }

            var fullRoot = Path.GetFullPath(root);
            var rootPrefix = fullRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            var combined = Path.GetFullPath(Path.Combine(fullRoot, relative));
            if (!combined.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Package entry escapes output directory: " + relative);
            return combined;
        }
    }
}
