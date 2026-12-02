using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MechrevoLite.Hardware;

internal enum IntelXtuState
{
    Stopped,
    Running,
    Unknown
}

internal static class IntelTuningConflict
{
    private const uint ScManagerConnect = 0x0001;
    private const uint ServiceQueryStatus = 0x0004;
    private const uint ServiceStopped = 1;
    private const int ServiceDoesNotExist = 1060;
    private static readonly string[] XtuServiceNames = ["XTU3SERVICE", "XTUService"];
    private static readonly string[] XtuProcessNames = ["XtuService", "XtuUi", "XtuUiLauncher"];

    internal static IntelXtuState Check(out string detail)
    {
        string? processCheckError = null;
        try
        {
            foreach (string name in XtuProcessNames)
            {
                Process[] matches = Process.GetProcessesByName(name);
                foreach (Process process in matches)
                {
                    process.Dispose();
                }
                if (matches.Length > 0)
                {
                    detail = $"Intel XTU process is running: {name}.";
                    return IntelXtuState.Running;
                }
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            processCheckError = "Could not check Intel XTU processes: " + ex.Message;
        }

        IntelXtuState serviceState = CheckServices(out detail);
        if (serviceState == IntelXtuState.Stopped && processCheckError != null)
        {
            detail = processCheckError;
            return IntelXtuState.Unknown;
        }
        return serviceState;
    }

    private static IntelXtuState CheckServices(out string detail)
    {
        detail = string.Empty;
        IntPtr manager = OpenSCManager(null, null, ScManagerConnect);
        if (manager == IntPtr.Zero)
        {
            detail = $"Could not query Intel XTU services (Win32 error {Marshal.GetLastWin32Error()}).";
            return IntelXtuState.Unknown;
        }
        try
        {
            foreach (string name in XtuServiceNames)
            {
                IntPtr service = OpenService(manager, name, ServiceQueryStatus);
                if (service == IntPtr.Zero)
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error == ServiceDoesNotExist)
                    {
                        continue;
                    }
                    detail = $"Could not open Intel XTU service {name} (Win32 error {error}).";
                    continue;
                }
                try
                {
                    if (!QueryServiceStatus(service, out ServiceStatus status))
                    {
                        detail = $"Could not query Intel XTU service {name} (Win32 error {Marshal.GetLastWin32Error()}).";
                        continue;
                    }
                    if (status.CurrentState != ServiceStopped)
                    {
                        detail = $"Intel XTU service is active: {name}.";
                        return IntelXtuState.Running;
                    }
                }
                finally
                {
                    CloseServiceHandle(service);
                }
            }
            return detail.Length == 0 ? IntelXtuState.Stopped : IntelXtuState.Unknown;
        }
        finally
        {
            CloseServiceHandle(manager);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public uint ServiceType;
        public uint CurrentState;
        public uint ControlsAccepted;
        public uint Win32ExitCode;
        public uint ServiceSpecificExitCode;
        public uint CheckPoint;
        public uint WaitHint;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManager(string? machineName, string? databaseName, uint access);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenService(IntPtr manager, string name, uint access);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceStatus(IntPtr service, out ServiceStatus status);

    [DllImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr handle);
}
