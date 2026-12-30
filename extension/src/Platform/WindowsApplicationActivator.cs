using System;
using MoonLauncher.Core.Platform;
using System.Runtime.InteropServices;

namespace MoonLauncher.BedrockExtension.Platform
{
    public static class WindowsApplicationActivator
    {
        private static readonly Guid ManagerClsid = new Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C");

        public static int Activate(string packageFamilyName, string applicationId)
        {
            if (!PlatformInfo.IsWindows) throw new PlatformNotSupportedException();
            string aumid = packageFamilyName + "!" + applicationId;
            Type type = Type.GetTypeFromCLSID(ManagerClsid);
            object instance = type == null ? null : Activator.CreateInstance(type);
            if (instance == null) throw new InvalidOperationException("ApplicationActivationManager unavailable");
            try
            {
                IApplicationActivationManager manager = (IApplicationActivationManager)instance;
                uint pid;
                int hr = manager.ActivateApplication(aumid, null, 0, out pid);
                if (hr < 0)
                {
                    throw new InvalidOperationException("ActivateApplication failed HRESULT 0x" + hr.ToString("X8"));
                }

                return (int)pid;
            }
            finally
            {
                try { Marshal.FinalReleaseComObject(instance); } catch (Exception) { }
            }
        }

        [ComImport]
        [Guid("2e941141-7f97-4756-ba1d-9decde894a3d")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IApplicationActivationManager
        {
            [PreserveSig]
            int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId, [MarshalAs(UnmanagedType.LPWStr)] string arguments, int options, out uint processId);
        }
    }
}
