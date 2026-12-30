using System;
using MoonLauncher.Core.Platform;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MoonLauncher.Core.Game.Bedrock.Auth;

namespace MoonLauncher.BedrockExtension.Platform
{
    public static class WindowsGdkProcessLauncher
    {
        private const uint CreateSuspended = 0x00000004;
        private const uint CreateUnicodeEnvironment = 0x00000400;
        private const uint MemCommit = 0x00001000;
        private const uint MemReserve = 0x00002000;
        private const uint MemRelease = 0x00008000;
        private const uint PageReadWrite = 0x04;
        private const uint WaitObject0 = 0;
        private const uint WaitTimeout = 0x102;
        private const uint SnapModule = 0x00000008;
        private const uint SnapModule32 = 0x00000010;
        private const uint InjectionTimeoutMs = 60000;
        private static readonly IntPtr InvalidHandleValue = new IntPtr(-1);

        public static Process Launch(string executablePath, string arguments, string loaderDllPath, BedrockXUserSession session, TimeSpan pipeTimeout, CancellationToken cancellationToken)
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                throw new PlatformNotSupportedException("GDK process launch is only supported on Windows.");
            }

            string workingDirectory = Path.GetDirectoryName(executablePath);
            if (session == null || string.IsNullOrEmpty(loaderDllPath))
            {
                return Process.Start(new ProcessStartInfo
                {
                    FileName = executablePath,
                    Arguments = arguments ?? string.Empty,
                    WorkingDirectory = workingDirectory,
                    UseShellExecute = false
                });
            }

            if (RuntimeInformation.ProcessArchitecture != Architecture.X64)
            {
                throw new PlatformNotSupportedException("Bedrock Xbox session injection requires an x64 launcher.");
            }

            string commandText = "\"" + executablePath + "\"";
            if (!string.IsNullOrEmpty(arguments))
            {
                commandText += " " + arguments;
            }

            var commandLine = new StringBuilder(commandText, Math.Max(1024, commandText.Length * 2));
            var startupInfo = new STARTUPINFO { cb = Marshal.SizeOf(typeof(STARTUPINFO)) };
            PROCESS_INFORMATION processInfo;
            if (!CreateProcessW(executablePath, commandLine, IntPtr.Zero, IntPtr.Zero, false,
                CreateSuspended | CreateUnicodeEnvironment, IntPtr.Zero, workingDirectory, ref startupInfo, out processInfo))
            {
                throw new InvalidOperationException("Failed to create suspended GDK process, Win32 error " + Marshal.GetLastWin32Error());
            }

            int processId = (int)processInfo.dwProcessId;
            try
            {
                Task pipeTask = BedrockBridgeProtocol.BeginPipeAsync(processId, session, cancellationToken);
                ResumeThread(processInfo.hThread);
                IntPtr remoteLoadLibrary = WaitForRemoteLoadLibrary(processId, 5000);
                if (remoteLoadLibrary == IntPtr.Zero)
                {
                    throw new InvalidOperationException("Unable to locate LoadLibraryW in the target process.");
                }

                InjectModule(processInfo.hProcess, remoteLoadLibrary, loaderDllPath);
                try
                {
                    Task completed = Task.WhenAny(pipeTask, Task.Delay(pipeTimeout, cancellationToken)).GetAwaiter().GetResult();
                    if (completed != pipeTask)
                    {
                        throw new TimeoutException("BLoader XUser pipe timed out.");
                    }

                    pipeTask.GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    TerminateAndConfirm(processInfo.hProcess);
                    throw new InvalidOperationException("BLoader XUser session pipe failed or timed out", ex);
                }
            }
            catch
            {
                AbortCreatedProcess(processInfo.hProcess);
                throw;
            }
            finally
            {
                CloseHandle(processInfo.hThread);
                CloseHandle(processInfo.hProcess);
            }

            return Process.GetProcessById(processId);
        }

        public static Process LaunchWithLoaderOnly(string executablePath, string arguments, string loaderDllPath, CancellationToken cancellationToken)
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                throw new PlatformNotSupportedException("GDK process launch is only supported on Windows.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            string workingDirectory = Path.GetDirectoryName(executablePath);
            string commandText = "\"" + executablePath + "\"";
            if (!string.IsNullOrEmpty(arguments))
            {
                commandText += " " + arguments;
            }

            var commandLine = new StringBuilder(commandText, Math.Max(1024, commandText.Length * 2));
            var startupInfo = new STARTUPINFO { cb = Marshal.SizeOf(typeof(STARTUPINFO)) };
            PROCESS_INFORMATION processInfo;
            if (!CreateProcessW(executablePath, commandLine, IntPtr.Zero, IntPtr.Zero, false,
                CreateSuspended | CreateUnicodeEnvironment, IntPtr.Zero, workingDirectory, ref startupInfo, out processInfo))
            {
                throw new InvalidOperationException("Failed to create suspended GDK process, Win32 error " + Marshal.GetLastWin32Error());
            }

            int processId = (int)processInfo.dwProcessId;
            try
            {
                ResumeThread(processInfo.hThread);
                cancellationToken.ThrowIfCancellationRequested();
                IntPtr remoteLoadLibrary = WaitForRemoteLoadLibrary(processId, 5000);
                if (remoteLoadLibrary == IntPtr.Zero)
                {
                    throw new InvalidOperationException("Unable to locate LoadLibraryW in the target process.");
                }

                InjectModule(processInfo.hProcess, remoteLoadLibrary, loaderDllPath);
            }
            catch
            {
                AbortCreatedProcess(processInfo.hProcess);
                throw;
            }
            finally
            {
                CloseHandle(processInfo.hThread);
                CloseHandle(processInfo.hProcess);
            }

            return Process.GetProcessById(processId);
        }

        public static async Task AttachSessionToProcessAsync(int processId, string loaderDllPath, BedrockXUserSession session, TimeSpan pipeTimeout, CancellationToken cancellationToken)
        {
            if (processId <= 0) throw new ArgumentOutOfRangeException("processId");
            if (string.IsNullOrWhiteSpace(loaderDllPath) || !File.Exists(loaderDllPath)) throw new FileNotFoundException("BLoader.dll missing", loaderDllPath);
            if (session == null) throw new ArgumentNullException("session");

            Task pipeTask = BedrockBridgeProtocol.BeginPipeAsync(processId, session, cancellationToken);
            IntPtr handle = OpenProcess(0x0002 | 0x0400 | 0x0008 | 0x0020 | 0x0010, false, processId);
            if (handle == IntPtr.Zero) throw new InvalidOperationException("OpenProcess failed for pid " + processId);
            try
            {
                IntPtr remoteLoadLibrary = WaitForRemoteLoadLibrary(processId, 5000);
                if (remoteLoadLibrary == IntPtr.Zero) throw new InvalidOperationException("Cannot resolve LoadLibraryW in running process");
                await Task.Run(() => InjectModule(handle, remoteLoadLibrary, loaderDllPath), cancellationToken).ConfigureAwait(false);
                Task finished = await Task.WhenAny(pipeTask, Task.Delay(pipeTimeout, cancellationToken)).ConfigureAwait(false);
                if (!ReferenceEquals(finished, pipeTask)) throw new TimeoutException("BLoader session pipe timed out");
                await pipeTask.ConfigureAwait(false);
            }
            finally
            {
                CloseHandle(handle);
            }
        }

        public static int FindProcessIdByDirectory(string directory, TimeSpan timeout, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(directory)) return 0;
            string root = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            DateTime deadline = DateTime.UtcNow.Add(timeout);
            string[] names = { "Minecraft.Windows", "Minecraft.Win10.DX11" };
            while (DateTime.UtcNow <= deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                foreach (string name in names)
                {
                    foreach (Process p in Process.GetProcessesByName(name))
                    {
                        try
                        {
                            IntPtr h = OpenProcess(0x1000, false, p.Id);
                            if (h == IntPtr.Zero) { p.Dispose(); continue; }
                            try
                            {
                                var sb = new StringBuilder(1024);
                                uint size = (uint)sb.Capacity;
                                if (QueryFullProcessImageName(h, 0, sb, ref size))
                                {
                                    string exe = sb.ToString();
                                    if (exe.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return p.Id;
                                }
                            }
                            finally { CloseHandle(h); }
                        }
                        catch (Exception) { }
                        finally { p.Dispose(); }
                    }
                }
                Thread.Sleep(500);
            }
            return 0;
        }

        private static void InjectModule(IntPtr processHandle, IntPtr loadLibrary, string dllPath)
        {
            byte[] bytes = Encoding.Unicode.GetBytes(dllPath + "\0");
            IntPtr remotePath = VirtualAllocEx(processHandle, IntPtr.Zero, (uint)bytes.Length, MemCommit | MemReserve, PageReadWrite);
            if (remotePath == IntPtr.Zero)
            {
                throw new InvalidOperationException("VirtualAllocEx failed in target process.");
            }

            IntPtr thread = IntPtr.Zero;
            bool completedThread = false;
            try
            {
                if (!WriteProcessMemory(processHandle, remotePath, bytes, (uint)bytes.Length, out _))
                {
                    throw new InvalidOperationException("WriteProcessMemory failed for DLL path.");
                }

                thread = CreateRemoteThread(processHandle, IntPtr.Zero, IntPtr.Zero, loadLibrary, remotePath, 0, out _);
                if (thread == IntPtr.Zero)
                {
                    throw new InvalidOperationException("CreateRemoteThread failed for DLL injection.");
                }

                uint waitResult = WaitForSingleObject(thread, InjectionTimeoutMs);
                if (waitResult == WaitTimeout)
                {
                    throw new TimeoutException("DLL injection thread timed out.");
                }

                if (waitResult != WaitObject0)
                {
                    throw new InvalidOperationException("DLL injection thread wait failed: " + waitResult);
                }

                completedThread = true;
                uint exitCode;
                if (!GetExitCodeThread(thread, out exitCode) || exitCode == 0)
                {
                    throw new InvalidOperationException("BLoader DllMain returned failure or module handle is zero.");
                }
            }
            finally
            {
                if (completedThread)
                {
                    VirtualFreeEx(processHandle, remotePath, 0, MemRelease);
                }

                if (thread != IntPtr.Zero)
                {
                    CloseHandle(thread);
                }
            }
        }

        private static IntPtr WaitForRemoteLoadLibrary(int processId, int timeoutMs)
        {
            IntPtr localKernel32 = GetModuleHandleW("kernel32.dll");
            IntPtr localLoadLibrary = GetProcAddress(localKernel32, "LoadLibraryW");
            if (localKernel32 == IntPtr.Zero || localLoadLibrary == IntPtr.Zero)
            {
                return IntPtr.Zero;
            }

            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (true)
            {
                IntPtr remoteKernel32 = GetRemoteModuleBase(processId, "kernel32.dll");
                if (remoteKernel32 != IntPtr.Zero)
                {
                    return new IntPtr(remoteKernel32.ToInt64() + (localLoadLibrary.ToInt64() - localKernel32.ToInt64()));
                }

                if (DateTime.UtcNow >= deadline)
                {
                    return IntPtr.Zero;
                }

                Thread.Sleep(1);
            }
        }

        private static IntPtr GetRemoteModuleBase(int processId, string moduleName)
        {
            IntPtr snapshot = CreateToolhelp32Snapshot(SnapModule | SnapModule32, (uint)processId);
            if (snapshot == InvalidHandleValue)
            {
                return IntPtr.Zero;
            }

            try
            {
                var entry = new MODULEENTRY32 { dwSize = (uint)Marshal.SizeOf(typeof(MODULEENTRY32)) };
                if (!Module32FirstW(snapshot, ref entry))
                {
                    return IntPtr.Zero;
                }

                do
                {
                    if (string.Equals(entry.szModule, moduleName, StringComparison.OrdinalIgnoreCase))
                    {
                        return entry.modBaseAddr;
                    }
                } while (Module32NextW(snapshot, ref entry));

                return IntPtr.Zero;
            }
            finally
            {
                CloseHandle(snapshot);
            }
        }

        private static void TerminateAndConfirm(IntPtr processHandle)
        {
            if (WaitForSingleObject(processHandle, 0) != WaitObject0)
            {
                TerminateProcess(processHandle, 1);
            }

            WaitForSingleObject(processHandle, 10000);
        }

        private static void AbortCreatedProcess(IntPtr processHandle)
        {
            if (WaitForSingleObject(processHandle, 0) != WaitObject0)
            {
                TerminateProcess(processHandle, 1);
                WaitForSingleObject(processHandle, 10000);
            }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFO
        {
            public int cb;
            public string lpReserved;
            public string lpDesktop;
            public string lpTitle;
            public int dwX;
            public int dwY;
            public int dwXSize;
            public int dwYSize;
            public int dwXCountChars;
            public int dwYCountChars;
            public int dwFillAttribute;
            public int dwFlags;
            public short wShowWindow;
            public short cbReserved2;
            public IntPtr lpReserved2;
            public IntPtr hStdInput;
            public IntPtr hStdOutput;
            public IntPtr hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_INFORMATION
        {
            public IntPtr hProcess;
            public IntPtr hThread;
            public uint dwProcessId;
            public uint dwThreadId;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct MODULEENTRY32
        {
            public uint dwSize;
            public uint th32ModuleID;
            public uint th32ProcessID;
            public uint GlblcntUsage;
            public uint ProccntUsage;
            public IntPtr modBaseAddr;
            public uint modBaseSize;
            public IntPtr hModule;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
            public string szModule;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szExePath;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CreateProcessW(string lpApplicationName, StringBuilder lpCommandLine,
            IntPtr lpProcessAttributes, IntPtr lpThreadAttributes, bool bInheritHandles, uint dwCreationFlags,
            IntPtr lpEnvironment, string lpCurrentDirectory, ref STARTUPINFO lpStartupInfo,
            out PROCESS_INFORMATION lpProcessInformation);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, int processId);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(IntPtr hProcess, uint flags, StringBuilder exeName, ref uint size);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr VirtualAllocEx(IntPtr hProcess, IntPtr lpAddress, uint dwSize, uint flAllocationType, uint flProtect);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool VirtualFreeEx(IntPtr hProcess, IntPtr lpAddress, uint dwSize, uint dwFreeType);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool WriteProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, uint nSize, out IntPtr lpNumberOfBytesWritten);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateRemoteThread(IntPtr hProcess, IntPtr lpThreadAttributes, IntPtr dwStackSize,
            IntPtr lpStartAddress, IntPtr lpParameter, uint dwCreationFlags, out IntPtr lpThreadId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetExitCodeThread(IntPtr hThread, out uint lpExitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool TerminateProcess(IntPtr hProcess, uint uExitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint ResumeThread(IntPtr hThread);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandleW(string lpModuleName);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Ansi)]
        private static extern IntPtr GetProcAddress(IntPtr hModule, string lpProcName);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool Module32FirstW(IntPtr hSnapshot, ref MODULEENTRY32 lpme);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool Module32NextW(IntPtr hSnapshot, ref MODULEENTRY32 lpme);
    }
}
