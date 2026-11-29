using System.Runtime.InteropServices;
using System.Security.Principal;

namespace GPSControl;

internal static class ServiceClockPermission
{
    public static int Change(bool? grant)
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return 5;
        var attributes = new LsaObjectAttributes { Length = (uint)Marshal.SizeOf<LsaObjectAttributes>() };
        uint status = LsaOpenPolicy(IntPtr.Zero, ref attributes, 0x00000810, out IntPtr policy);
        if (status != 0) return (int)LsaNtStatusToWinError(status);
        IntPtr text = Marshal.StringToHGlobalUni("SeSystemtimePrivilege");
        try
        {
            var sid = new SecurityIdentifier(GpsWindowsService.AccountSid);
            byte[] binarySid = new byte[sid.BinaryLength];
            sid.GetBinaryForm(binarySid, 0);
            var right = new LsaUnicodeString
            {
                Length = (ushort)("SeSystemtimePrivilege".Length * 2),
                MaximumLength = (ushort)(("SeSystemtimePrivilege".Length + 1) * 2),
                Buffer = text
            };
            if (grant is null)
            {
                status = LsaEnumerateAccountRights(policy, binarySid, out IntPtr rights, out uint count);
                if (status != 0) return (int)LsaNtStatusToWinError(status) == 2 ? 1314 : (int)LsaNtStatusToWinError(status);
                try
                {
                    for (int i = 0; i < count; i++)
                    {
                        var item = Marshal.PtrToStructure<LsaUnicodeString>(rights + i * Marshal.SizeOf<LsaUnicodeString>());
                        if (Marshal.PtrToStringUni(item.Buffer, item.Length / 2) == "SeSystemtimePrivilege") return 0;
                    }
                    return 1314;
                }
                finally { LsaFreeMemory(rights); }
            }
            status = grant.Value ? LsaAddAccountRights(policy, binarySid, new[] { right }, 1)
                : LsaRemoveAccountRights(policy, binarySid, false, new[] { right }, 1);
            int error = (int)LsaNtStatusToWinError(status);
            return grant == false && error == 2 ? 0 : error;
        }
        finally { Marshal.FreeHGlobal(text); LsaClose(policy); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LsaObjectAttributes
    {
        public uint Length;
        public IntPtr RootDirectory, ObjectName;
        public uint Attributes;
        public IntPtr SecurityDescriptor, SecurityQualityOfService;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct LsaUnicodeString { public ushort Length, MaximumLength; public IntPtr Buffer; }
    [DllImport("advapi32.dll")] private static extern uint LsaOpenPolicy(IntPtr system,
        ref LsaObjectAttributes attributes, uint access, out IntPtr handle);
    [DllImport("advapi32.dll")] private static extern uint LsaAddAccountRights(IntPtr handle,
        byte[] sid, LsaUnicodeString[] rights, uint count);
    [DllImport("advapi32.dll")] private static extern uint LsaRemoveAccountRights(IntPtr handle,
        byte[] sid, [MarshalAs(UnmanagedType.Bool)] bool all, LsaUnicodeString[] rights, uint count);
    [DllImport("advapi32.dll")] private static extern uint LsaEnumerateAccountRights(IntPtr handle,
        byte[] sid, out IntPtr rights, out uint count);
    [DllImport("advapi32.dll")] private static extern uint LsaFreeMemory(IntPtr buffer);
    [DllImport("advapi32.dll")] private static extern uint LsaNtStatusToWinError(uint status);
    [DllImport("advapi32.dll")] private static extern uint LsaClose(IntPtr handle);
}
