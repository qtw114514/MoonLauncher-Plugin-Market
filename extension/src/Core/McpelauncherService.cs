using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MoonLauncher.BedrockExtension.Platform;
using PlatformInfo = MoonLauncher.Core.Platform.PlatformInfo;

namespace MoonLauncher.Core.Game.Bedrock
{
    internal sealed class ProcessStartResult
    {
        public bool Started { get; set; }
        public int Pid { get; set; }
        public string ErrorMessage { get; set; }
    }

    public sealed class McpelauncherService
    {
        private const string FlatpakAppId = "io.mrarm.mcpelauncher";
        private const string UiBinaryName = "mcpelauncher-ui-qt";

        private readonly bool _isLinux;
        private readonly bool _isMac;
        private readonly Func<string, string> _getEnvironmentVariable;
        private readonly Func<string, bool> _fileExists;
        private readonly Func<string, bool> _directoryExists;
        private readonly Func<string, string, string, int> _runAndWaitExit;
        private readonly Func<string, string> _readAllText;
        private readonly Func<string, string, ProcessStartResult> _startProcess;
        private bool? _flatpakAvailable;
        private string _flatpakExecutable;

        public McpelauncherService()
            : this(
                PlatformInfo.IsLinux,
                PlatformInfo.IsMac,
                Environment.GetEnvironmentVariable,
                File.Exists,
                Directory.Exists,
                path => Directory.Exists(path) ? (IList<string>)Directory.GetFiles(path) : new List<string>(),
                RunAndWaitExitDefault,
                path => File.ReadAllText(path, Encoding.UTF8),
                StartProcessDefault)
        {
        }

        internal McpelauncherService(
            bool isLinux,
            bool isMac,
            Func<string, string> getEnvironmentVariable,
            Func<string, bool> fileExists,
            Func<string, bool> directoryExists,
            Func<string, IList<string>> enumerateFiles,
            Func<string, string, string, int> runAndWaitExit,
            Func<string, string> readAllText = null,
            Func<string, string, ProcessStartResult> startProcess = null)
        {
            _isLinux = isLinux;
            _isMac = isMac;
            _getEnvironmentVariable = getEnvironmentVariable;
            _fileExists = fileExists;
            _directoryExists = directoryExists;
            _runAndWaitExit = runAndWaitExit;
            _readAllText = readAllText ?? (path => File.ReadAllText(path, Encoding.UTF8));
            _startProcess = startProcess ?? StartProcessDefault;
        }

        public bool IsSupportedPlatform
        {
            get { return _isLinux || _isMac; }
        }

        public bool IsLauncherAvailable()
        {
            if (!IsSupportedPlatform)
            {
                return false;
            }

            return FindNativeUi() != null || IsFlatpakAvailable();
        }

        public IList<McpProfileInfo> GetProfiles()
        {
            var result = new Dictionary<string, McpProfileInfo>(StringComparer.Ordinal);
            foreach (string dataRoot in GetDataRoots())
            {
                string iniPath = Path.Combine(dataRoot, "profiles", "profiles.ini");
                if (!_fileExists(iniPath))
                {
                    continue;
                }

                string content;
                try
                {
                    content = _readAllText(iniPath);
                }
                catch (IOException)
                {
                    continue;
                }
                catch (UnauthorizedAccessException)
                {
                    continue;
                }

                foreach (McpProfileInfo profile in ParseProfiles(content, dataRoot))
                {
                    if (!result.ContainsKey(profile.Name))
                    {
                        result[profile.Name] = profile;
                    }
                }
            }

            return result.Values.OrderBy(p => p.Name, StringComparer.Ordinal).ToList();
        }

        public string GetInstallGuideUrl()
        {
            if (_isLinux)
            {
                return "https://flathub.org/apps/io.mrarm.mcpelauncher";
            }

            if (_isMac)
            {
                return "https://github.com/minecraft-linux/macos-builder/releases/latest";
            }

            return "https://minecraft-linux.github.io/";
        }

        public string GetDocsUrl()
        {
            return "https://minecraft-linux.github.io/faq/index.html";
        }

        public Task OpenLauncherAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            EnsureAvailableAndLaunch(new List<string>(), cancellationToken);
            return Task.CompletedTask;
        }

        public Task LaunchProfileAsync(string profileName, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            EnsureAvailable();
            bool exists = GetProfiles().Any(p => string.Equals(p.Name, profileName, StringComparison.Ordinal));
            if (!exists)
            {
                throw new BedrockException(BedrockErrorCode.McpProfileMissing, "profile not found: " + profileName);
            }

            EnsureAvailableAndLaunch(new List<string> { "-p", profileName }, cancellationToken);
            return Task.CompletedTask;
        }

        internal void ClearCache()
        {
            _flatpakAvailable = null;
            _flatpakExecutable = null;
        }

        internal static string BuildArguments(IEnumerable<string> args)
        {
            var parts = new List<string>();
            foreach (string arg in args)
            {
                var builder = new StringBuilder();
                builder.Append('"');
                int backslashes = 0;
                string value = arg ?? string.Empty;
                foreach (char c in value)
                {
                    if (c == '\\')
                    {
                        backslashes++;
                    }
                    else if (c == '"')
                    {
                        builder.Append('\\', backslashes * 2 + 1);
                        builder.Append('"');
                        backslashes = 0;
                    }
                    else
                    {
                        builder.Append('\\', backslashes);
                        backslashes = 0;
                        builder.Append(c);
                    }
                }

                builder.Append('\\', backslashes * 2);
                builder.Append('"');
                parts.Add(builder.ToString());
            }

            return string.Join(" ", parts.ToArray());
        }

        private static int RunAndWaitExitDefault(string fileName, string arguments, string workingDirectory)
        {
            try
            {
                var startInfo = new ProcessStartInfo(fileName, arguments)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = workingDirectory ?? string.Empty,
                };
                using (Process process = Process.Start(startInfo))
                {
                    if (process == null)
                    {
                        return -1;
                    }

                    if (!process.WaitForExit(10000))
                    {
                        try
                        {
                            process.Kill();
                        }
                        catch (InvalidOperationException)
                        {
                        }

                        return -1;
                    }

                    return process.ExitCode;
                }
            }
            catch (Exception)
            {
                return -1;
            }
        }

        private static ProcessStartResult StartProcessDefault(string fileName, string arguments)
        {
            try
            {
                var startInfo = new ProcessStartInfo(fileName, arguments)
                {
                    UseShellExecute = false,
                    CreateNoWindow = false,
                };
                using (Process process = Process.Start(startInfo))
                {
                    if (process == null)
                    {
                        return new ProcessStartResult { Started = false, ErrorMessage = "process start returned null" };
                    }

                    return new ProcessStartResult { Started = true, Pid = process.Id };
                }
            }
            catch (Exception ex)
            {
                return new ProcessStartResult { Started = false, ErrorMessage = ex.Message };
            }
        }

        private void EnsureAvailable()
        {
            if (!IsLauncherAvailable())
            {
                throw new BedrockException(BedrockErrorCode.McpLauncherMissing, "mcpelauncher-ui-qt not found");
            }
        }

        private void EnsureAvailableAndLaunch(List<string> profileArguments, CancellationToken cancellationToken)
        {
            EnsureAvailable();
            cancellationToken.ThrowIfCancellationRequested();
            string nativeUi = FindNativeUi();
            string executable;
            List<string> arguments;
            if (nativeUi != null)
            {
                executable = nativeUi;
                arguments = new List<string>(profileArguments);
            }
            else if (IsFlatpakAvailable())
            {
                executable = _flatpakExecutable;
                arguments = new List<string> { "run", FlatpakAppId };
                arguments.AddRange(profileArguments);
            }
            else
            {
                throw new BedrockException(BedrockErrorCode.McpLauncherMissing, "mcpelauncher launcher not found");
            }

            ProcessStartResult started = _startProcess(executable, BuildArguments(arguments));
            if (started == null || !started.Started)
            {
                string detail = started != null ? started.ErrorMessage : null;
                throw new BedrockException(BedrockErrorCode.McpLauncherMissing, detail ?? "failed to start mcpelauncher", null);
            }
        }

        private string FindNativeUi()
        {
            foreach (string candidate in GetNativeUiCandidates())
            {
                if (_fileExists(candidate))
                {
                    return candidate;
                }
            }

            return null;
        }

        private IEnumerable<string> GetNativeUiCandidates()
        {
            var candidates = new List<string>();
            if (_isLinux)
            {
                candidates.Add("/usr/bin/" + UiBinaryName);
                candidates.Add("/usr/local/bin/" + UiBinaryName);
            }
            else if (_isMac)
            {
                candidates.Add("/Applications/Minecraft Bedrock Launcher.app/Contents/MacOS/" + UiBinaryName);
                string home = _getEnvironmentVariable("HOME");
                if (!string.IsNullOrEmpty(home))
                {
                    candidates.Add(Path.Combine(home, "Applications/Minecraft Bedrock Launcher.app/Contents/MacOS", UiBinaryName));
                }
            }

            string pathVariable = _getEnvironmentVariable("PATH");
            if (!string.IsNullOrEmpty(pathVariable))
            {
                foreach (string directory in pathVariable.Split(Path.PathSeparator))
                {
                    if (!string.IsNullOrWhiteSpace(directory))
                    {
                        candidates.Add(Path.Combine(directory.Trim(), UiBinaryName));
                    }
                }
            }

            return candidates.Distinct(StringComparer.Ordinal).ToList();
        }

        private bool IsFlatpakAvailable()
        {
            if (_flatpakAvailable.HasValue)
            {
                return _flatpakAvailable.Value;
            }

            string flatpak = FindExecutableOnPath("flatpak");
            if (flatpak == null)
            {
                _flatpakAvailable = false;
                return false;
            }

            bool ok = _runAndWaitExit(flatpak, "info " + FlatpakAppId, null) == 0;
            if (ok)
            {
                _flatpakExecutable = flatpak;
            }

            _flatpakAvailable = ok;
            return ok;
        }

        private string FindExecutableOnPath(string name)
        {
            string pathVariable = _getEnvironmentVariable("PATH");
            if (string.IsNullOrEmpty(pathVariable))
            {
                return null;
            }

            foreach (string directory in pathVariable.Split(Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(directory))
                {
                    continue;
                }

                string candidate = Path.Combine(directory.Trim(), name);
                if (_fileExists(candidate))
                {
                    return candidate;
                }
            }

            return null;
        }

        private List<string> GetDataRoots()
        {
            var roots = new List<string>();
            string home = _getEnvironmentVariable("HOME");
            if (_isLinux)
            {
                string xdg = _getEnvironmentVariable("XDG_DATA_HOME");
                if (!string.IsNullOrWhiteSpace(xdg) && Path.IsPathRooted(xdg))
                {
                    roots.Add(Path.Combine(xdg, "mcpelauncher"));
                }
                else if (!string.IsNullOrEmpty(home))
                {
                    roots.Add(Path.Combine(home, ".local", "share", "mcpelauncher"));
                }

                if (!string.IsNullOrEmpty(home))
                {
                    roots.Add(Path.Combine(home, ".var", "app", FlatpakAppId, "data", "mcpelauncher"));
                }
            }
            else if (_isMac && !string.IsNullOrEmpty(home))
            {
                roots.Add(Path.Combine(home, "Library", "Application Support", "mcpelauncher"));
            }

            return roots;
        }

        private IEnumerable<McpProfileInfo> ParseProfiles(string content, string dataRoot)
        {
            var profiles = new List<McpProfileInfo>();
            if (string.IsNullOrEmpty(content))
            {
                return profiles;
            }

            Dictionary<string, string> current = null;
            string currentName = null;
            var sections = new List<KeyValuePair<string, Dictionary<string, string>>>();
            using (var reader = new StringReader(content.TrimStart('\uFEFF')))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    string trimmed = line.Trim();
                    if (trimmed.Length == 0 || trimmed[0] == ';' || trimmed[0] == '#')
                    {
                        continue;
                    }

                    if (trimmed.Length > 2 && trimmed[0] == '[' && trimmed[trimmed.Length - 1] == ']')
                    {
                        currentName = trimmed.Substring(1, trimmed.Length - 2).Trim();
                        current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        sections.Add(new KeyValuePair<string, Dictionary<string, string>>(currentName, current));
                        continue;
                    }

                    if (current == null)
                    {
                        continue;
                    }

                    int equalsIndex = trimmed.IndexOf('=');
                    if (equalsIndex <= 0)
                    {
                        continue;
                    }

                    string key = trimmed.Substring(0, equalsIndex).Trim();
                    string value = UnquoteValue(trimmed.Substring(equalsIndex + 1).Trim());
                    current[key] = value;
                }
            }

            foreach (KeyValuePair<string, Dictionary<string, string>> section in sections)
            {
                string name = section.Key;
                if (string.IsNullOrWhiteSpace(name) || string.Equals(name, "General", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                Dictionary<string, string> values = section.Value;
                string dir;
                values.TryGetValue("dir", out dir);
                bool custom = values.ContainsKey("dataDirCustom")
                    && (string.Equals(values["dataDirCustom"], "true", StringComparison.OrdinalIgnoreCase) || values["dataDirCustom"] == "1");
                string versionDirectory = string.Empty;
                bool isAvailable = true;
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    try
                    {
                        versionDirectory = Path.IsPathRooted(dir) ? Path.GetFullPath(dir) : Path.GetFullPath(Path.Combine(dataRoot, "versions", dir));
                        isAvailable = _directoryExists(versionDirectory);
                    }
                    catch (Exception)
                    {
                        versionDirectory = dir;
                        isAvailable = false;
                    }
                }

                string dataRootPath = string.Empty;
                string dataDir;
                if (custom && values.TryGetValue("dataDir", out dataDir) && !string.IsNullOrWhiteSpace(dataDir))
                {
                    try
                    {
                        dataRootPath = Path.GetFullPath(dataDir);
                    }
                    catch (Exception)
                    {
                        dataRootPath = string.Empty;
                    }
                }

                profiles.Add(new McpProfileInfo
                {
                    Name = name,
                    DataRootPath = dataRootPath,
                    VersionDirectory = versionDirectory,
                    IsAvailable = isAvailable,
                });
            }

            return profiles;
        }

        private static string UnquoteValue(string value)
        {
            if (value.Length >= 2 && value[0] == '"' && value[value.Length - 1] == '"')
            {
                string inner = value.Substring(1, value.Length - 2);
                return inner.Replace("\\\"", "\"").Replace("\\\\", "\\");
            }

            return value;
        }
    }
}
