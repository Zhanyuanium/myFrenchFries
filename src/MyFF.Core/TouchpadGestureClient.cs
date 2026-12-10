using System.Runtime.InteropServices;

namespace MyFF.Core;

public readonly record struct TouchpadGestureResult<T>(bool Ok, T? Value, int Win32Error, string? Error)
{
    public static TouchpadGestureResult<T> Success(T value) => new(true, value, 0, null);
    public static TouchpadGestureResult<T> Failure(int win32Error, string error) => new(false, default, win32Error, error);
}

/// <summary>
/// Controls the HP haptic touchpad edge-scroll gesture (brightness / volume along left & right edges)
/// via direct DeviceIoControl on \\.\ETDPTP (ELAN) or \\.\SYNTP (Synaptics). Works unelevated.
/// </summary>
public static class TouchpadGestureClient
{
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint OpenExisting = 3;
    private const uint IoctlGetScrollState = 0x9C41204C;
    private const uint IoctlSetScrollState = 0x9C412050;

    private static readonly string[] DevicePaths = [@"\\.\ETDPTP", @"\\.\SYNTP"];

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        IntPtr hDevice,
        uint dwIoControlCode,
        byte[]? lpInBuffer,
        uint nInBufferSize,
        byte[]? lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    private static (IntPtr Handle, int LastError) OpenDevice()
    {
        var lastErr = 0;
        foreach (var path in DevicePaths)
        {
            var handle = CreateFileW(path, GenericRead | GenericWrite, 0, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
            if (handle != IntPtr.Zero && handle != new IntPtr(-1))
                return (handle, 0);
            lastErr = Marshal.GetLastWin32Error();
        }
        return (new IntPtr(-1), lastErr);
    }

    public static TouchpadGestureResult<bool> GetEnabled()
    {
        var (handle, openErr) = OpenDevice();
        if (handle == new IntPtr(-1))
            return TouchpadGestureResult<bool>.Failure(openErr, "未检测到支持边缘手势的触控板设备");

        try
        {
            var outBuf = new byte[1];
            if (!DeviceIoControl(handle, IoctlGetScrollState, null, 0, outBuf, 1, out _, IntPtr.Zero))
            {
                var err = Marshal.GetLastWin32Error();
                return TouchpadGestureResult<bool>.Failure(err, $"读取触控板边缘手势状态失败 (Win32={err})");
            }

            if (outBuf[0] >= 2)
                return TouchpadGestureResult<bool>.Failure(0, $"触控板驱动返回未知状态值 ({outBuf[0]})");

            return TouchpadGestureResult<bool>.Success(outBuf[0] == 1);
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    public static TouchpadGestureResult<bool> SetEnabled(bool enabled)
    {
        var (handle, openErr) = OpenDevice();
        if (handle == new IntPtr(-1))
            return TouchpadGestureResult<bool>.Failure(openErr, "未检测到支持边缘手势的触控板设备");

        try
        {
            var inBuf = new byte[] { enabled ? (byte)1 : (byte)0 };
            if (!DeviceIoControl(handle, IoctlSetScrollState, inBuf, 1, null, 0, out _, IntPtr.Zero))
            {
                var err = Marshal.GetLastWin32Error();
                return TouchpadGestureResult<bool>.Failure(err, $"写入触控板边缘手势状态失败 (Win32={err})");
            }

            return TouchpadGestureResult<bool>.Success(enabled);
        }
        finally
        {
            CloseHandle(handle);
        }
    }
}
