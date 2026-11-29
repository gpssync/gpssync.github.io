using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace GPSControl;

internal static class WindowsClock
{
    public static bool HasSystemTimePrivilege
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            if (!LookupPrivilegeValue(null, "SeSystemtimePrivilege", out Luid wanted)) return false;
            GetTokenInformation(identity.AccessToken, 3, null, 0, out uint size);
            if (size == 0) return false;
            byte[] privileges = new byte[size];
            if (!GetTokenInformation(identity.AccessToken, 3, privileges, size, out _)) return false;
            int count = BitConverter.ToInt32(privileges, 0);
            for (int i = 0; i < count; i++)
            {
                int offset = 4 + i * 12;
                if (BitConverter.ToUInt32(privileges, offset) == wanted.Low &&
                    BitConverter.ToInt32(privileges, offset + 4) == wanted.High)
                    return true;
            }
            return false;
        }
    }

    public static int SetUtc(DateTimeOffset utc)
    {
        if (utc.Offset != TimeSpan.Zero)
            throw new ArgumentException("A Windows clock correction requires a UTC timestamp.", nameof(utc));

        var time = new SystemTime
        {
            Year = (ushort)utc.Year,
            Month = (ushort)utc.Month,
            Day = (ushort)utc.Day,
            Hour = (ushort)utc.Hour,
            Minute = (ushort)utc.Minute,
            Second = (ushort)utc.Second,
            Milliseconds = (ushort)utc.Millisecond
        };

        if (SetSystemTime(in time))
            return 0;
        int error = Marshal.GetLastPInvokeError();
        return error == 0 ? 31 : error; // ERROR_GEN_FAILURE when the API supplies no error.
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid { public uint Low; public int High; }
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LookupPrivilegeValue(string? system, string name, out Luid luid);
    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int kind,
        byte[]? buffer, uint length, out uint required);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetSystemTime(in SystemTime time);

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemTime
    {
        public ushort Year;
        public ushort Month;
        public ushort DayOfWeek;
        public ushort Day;
        public ushort Hour;
        public ushort Minute;
        public ushort Second;
        public ushort Milliseconds;
    }
}
