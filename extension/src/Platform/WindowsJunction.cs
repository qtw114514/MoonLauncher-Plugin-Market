using System;
using MoonLauncher.Core.Platform;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace MoonLauncher.BedrockExtension.Platform
{
    public static class WindowsJunction
    {
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool RemoveDirectory(string lpPathName);

        public static void Create(string linkPath, string targetDirectory)
        {
            ValidateSegment(linkPath);
            ValidateSegment(targetDirectory);
            Directory.CreateDirectory(targetDirectory);
            if (Directory.Exists(linkPath) || File.Exists(linkPath))
            {
                throw new IOException("Junction path already exists: " + linkPath);
            }

            string parent = Path.GetDirectoryName(Path.GetFullPath(linkPath));
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }

            string arguments = "/c mklink /J \"" + linkPath + "\" \"" + targetDirectory + "\"";
            var startInfo = new ProcessStartInfo("cmd.exe", arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using (Process process = Process.Start(startInfo))
            {
                if (process == null || !process.WaitForExit(30000))
                {
                    if (process != null)
                    {
                        PlatformInfo.TerminateProcessTree(process);
                    }

                    throw new IOException("mklink timed out");
                }

                string output = process.StandardOutput.ReadToEnd();
                string error = process.StandardError.ReadToEnd();
                if (process.ExitCode != 0 || !IsJunction(linkPath))
                {
                    throw new IOException("mklink failed (" + process.ExitCode + "): " + (string.IsNullOrWhiteSpace(error) ? output : error));
                }
            }
        }

        public static bool IsJunction(string path)
        {
            try
            {
                if (!Directory.Exists(path))
                {
                    return false;
                }

                return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }

        public static void Remove(string linkPath)
        {
            if (!IsJunction(linkPath))
            {
                return;
            }

            if (PlatformInfo.IsWindows)
            {
                if (!RemoveDirectory(linkPath))
                {
                    throw new IOException("RemoveDirectory failed: " + Marshal.GetLastWin32Error());
                }
            }
            else
            {
                Directory.Delete(linkPath, false);
            }
        }

        private static void ValidateSegment(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.IndexOf('"') >= 0 || value.IndexOf('\0') >= 0)
            {
                throw new ArgumentException("Invalid path", nameof(value));
            }
        }
    }
}
