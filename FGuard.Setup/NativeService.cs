using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace FGuard.Setup;

internal static class NativeService
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Status
    {
        public uint Type, State, Controls, Win32Exit, ServiceExit, Checkpoint, WaitHint;
    }
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManager(string? machine, string? database, uint access);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenService(IntPtr manager, string name, uint access);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateService(IntPtr manager, string name, string display, uint access,
        uint type, uint start, uint error, string binary, string? group, IntPtr tag,
        string? dependencies, string? account, string? password);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool CloseServiceHandle(IntPtr handle);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool ControlService(IntPtr service, uint control, out Status status);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool QueryServiceStatus(IntPtr service, out Status status);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool DeleteService(IntPtr service);
    private static IntPtr Manager(uint access)
    {
        var handle = OpenSCManager(null, null, access);
        return handle != IntPtr.Zero ? handle : throw new Win32Exception(Marshal.GetLastWin32Error());
    }
    public static bool Exists()
    {
        var manager = Manager(1);
        try
        {
            var service = OpenService(manager, "FGuard", 4);
            if (service != IntPtr.Zero) { CloseServiceHandle(service); return true; }
            int error = Marshal.GetLastWin32Error();
            return error == 1060 ? false : throw new Win32Exception(error);
        }
        finally { CloseServiceHandle(manager); }
    }
    public static void Create(string binary)
    {
        var manager = Manager(3);
        try
        {
            // Manual start and LocalSystem match the existing lab installation script.
            var service = CreateService(manager, "FGuard", "FGuard", 4, 0x10, 3, 1,
                "\"" + binary + "\"", null, IntPtr.Zero, null, null, null);
            if (service == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            CloseServiceHandle(service);
        }
        finally { CloseServiceHandle(manager); }
    }
    public static void StopAndDelete(string expectedBinary)
    {
        string? image = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\FGuard", "ImagePath", null) as string;
        if (!string.Equals(image, "\"" + expectedBinary + "\"", StringComparison.OrdinalIgnoreCase))
            throw new IOException("O caminho do serviço não corresponde a esta instalação.");
        var manager = Manager(1);
        try
        {
            var service = OpenService(manager, "FGuard", 0x10000 | 0x20 | 4);
            if (service == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                if (!QueryServiceStatus(service, out var status)) throw new Win32Exception(Marshal.GetLastWin32Error());
                if (status.State != 1)
                {
                    if (status.State != 3 && !ControlService(service, 1, out status))
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                    var until = DateTime.UtcNow.AddSeconds(25);
                    while (status.State != 1 && DateTime.UtcNow < until)
                    {
                        Thread.Sleep(250);
                        if (!QueryServiceStatus(service, out status)) throw new Win32Exception(Marshal.GetLastWin32Error());
                    }
                    if (status.State != 1) throw new IOException("O serviço não parou no prazo.");
                }
                if (!DeleteService(service)) throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            finally { CloseServiceHandle(service); }
        }
        finally { CloseServiceHandle(manager); }
    }
}
