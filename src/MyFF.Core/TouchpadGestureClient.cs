using System.Runtime.InteropServices;

namespace MyFF.Core;

/// <summary>Direct unelevated DeviceIoControl for HP haptic touchpad edge gestures (\\.\ETDPTP or \\.\SYNTP).</summary>
public static unsafe class TouchpadGestureClient
{
    private const uint IoctlGet = 0x9C41204C;
    private const uint IoctlSet = 0x9C412050;
    private static readonly string[] Paths = [@"\\.\ETDPTP", @"\\.\SYNTP"];

    public static bool? GetEnabled()
    {
        var h = Open();
        if (h == new IntPtr(-1)) return null;
        try
        {
            byte val = 0;
            return DeviceIoControl(h, IoctlGet, null, 0, &val, 1, out _, IntPtr.Zero) && val <= 1
                ? val == 1
                : null;
        }
        finally { CloseHandle(h); }
    }

    public static int SetEnabled(bool enabled)
    {
        var h = Open();
        if (h == new IntPtr(-1)) return Marshal.GetLastWin32Error();
        try
        {
            byte val = enabled ? (byte)1 : (byte)0;
            return DeviceIoControl(h, IoctlSet, &val, 1, null, 0, out _, IntPtr.Zero)
                ? 0
                : Marshal.GetLastWin32Error();
        }
        finally { CloseHandle(h); }
    }

    private static IntPtr Open()
    {
        foreach (var p in Paths)
        {
            var h = CreateFileW(p, 0xC0000000u, 0, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (h != IntPtr.Zero && h != new IntPtr(-1)) return h;
        }
        return new IntPtr(-1);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr sa, uint disp, uint flags, IntPtr tmpl);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeviceIoControl(IntPtr h, uint code, void* inBuf, uint inSize, void* outBuf, uint outSize, out uint ret, IntPtr ov);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseHandle(IntPtr h);
}
