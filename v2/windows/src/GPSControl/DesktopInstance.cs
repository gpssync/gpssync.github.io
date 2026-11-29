using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace GPSControl;

internal sealed class DesktopInstance : IDisposable
{
    private readonly Mutex _mutex;
    internal EventWaitHandle RestoreRequested { get; }
    internal bool IsFirst { get; }

    internal DesktopInstance(string? testSuffix = null)
    {
        using var identity = WindowsIdentity.GetCurrent();
        string sid = identity.User!.Value;
        string name = @"Local\GPSControl.V2." + sid + (testSuffix is null ? "" : "." + testSuffix);
        // The desktop may first be opened by elevated Setup. Medium integrity lets
        // a later ordinary launch by the same user signal it without granting other users access.
        string sddl = $"D:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;GA;;;{sid})S:(ML;;NW;;;ME)";
        if (!ConvertStringSecurityDescriptorToSecurityDescriptor(sddl, 1, out var descriptor, out _))
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        try
        {
            var attributes = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), Descriptor = descriptor };
            var mutexHandle = CreateMutexEx(ref attributes, name + ".Monitor", 1, 0x001F0001);
            int creationError = Marshal.GetLastPInvokeError();
            if (mutexHandle.IsInvalid) { mutexHandle.Dispose(); throw new Win32Exception(creationError); }
            _mutex = new Mutex();
            _mutex.SafeWaitHandle.Dispose();
            _mutex.SafeWaitHandle = mutexHandle;
            IsFirst = creationError != 183; // ERROR_ALREADY_EXISTS
            var eventHandle = CreateEventEx(ref attributes, name + ".RestoreWindow", 0, 0x001F0003);
            int eventError = Marshal.GetLastPInvokeError();
            if (eventHandle.IsInvalid)
            {
                eventHandle.Dispose();
                _mutex.Dispose();
                throw new Win32Exception(eventError);
            }
            RestoreRequested = new EventWaitHandle(false, EventResetMode.AutoReset);
            RestoreRequested.SafeWaitHandle.Dispose();
            RestoreRequested.SafeWaitHandle = eventHandle;
        }
        finally { LocalFree(descriptor); }
    }

    public void Dispose()
    {
        RestoreRequested.Dispose();
        _mutex.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        internal int Length;
        internal IntPtr Descriptor;
        [MarshalAs(UnmanagedType.Bool)] internal bool Inherit;
    }
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string sddl, uint revision, out IntPtr descriptor, out uint size);
    [DllImport("kernel32.dll", EntryPoint = "CreateMutexExW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeWaitHandle CreateMutexEx(ref SecurityAttributes attributes, string name, uint flags, uint access);
    [DllImport("kernel32.dll", EntryPoint = "CreateEventExW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeWaitHandle CreateEventEx(ref SecurityAttributes attributes, string name, uint flags, uint access);
    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
