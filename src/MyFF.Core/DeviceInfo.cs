using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace MyFF.Core;

public readonly record struct DeviceInfo(
    string Model,
    string BiosVersion,
    string SerialNumber,
    string RawSerialNumber,
    string Cpu,
    uint TotalMemoryMb);

/// <summary>Zero-WMI device identity via registry, GlobalMemoryStatusEx and raw SMBIOS table (&lt;1 ms).</summary>
public static class DeviceInfoReader
{
    private const uint RsmbSignature = 0x52534D42; // 'RSMB'

    public static DeviceInfo Read()
    {
        var model = ReadReg(@"HARDWARE\DESCRIPTION\System\BIOS", "SystemProductName");
        var bios = ReadReg(@"HARDWARE\DESCRIPTION\System\BIOS", "BIOSVersion");
        var cpu = ReadReg(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString");
        var serial = ReadSmbiosSerial();

        var mem = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        uint memMb = GlobalMemoryStatusEx(ref mem) ? (uint)Math.Round(mem.TotalPhys / 1048576.0) : 0;

        return new DeviceInfo(model, bios, MaskSerial(serial), serial, cpu, memMb);
    }

    public static string MaskSerial(string serial) =>
        serial.Length <= 8 ? serial : $"{serial[..4]}•••{serial[^3..]}";

    private static string ReadReg(string subKey, string valueName)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(subKey);
            return (key?.GetValue(valueName) as string ?? string.Empty).Trim();
        }
        catch { return string.Empty; }
    }

    private static string ReadSmbiosSerial()
    {
        uint size = GetSystemFirmwareTable(RsmbSignature, 0, null, 0);
        if (size <= 8) return string.Empty;

        var buf = new byte[size];
        if (GetSystemFirmwareTable(RsmbSignature, 0, buf, size) <= 8) return string.Empty;

        int i = 8; // skip RawSMBIOSData 8-byte header
        while (i + 4 <= buf.Length)
        {
            byte type = buf[i];
            byte len = buf[i + 1];
            if (len < 4 || i + len > buf.Length) break;

            if (type == 1 && len > 7)
                return GetSmbiosString(buf, i + len, buf[i + 7]);

            i += len;
            while (i + 1 < buf.Length && !(buf[i] == 0 && buf[i + 1] == 0)) i++;
            i += 2;
        }
        return string.Empty;
    }

    private static string GetSmbiosString(byte[] buf, int offset, int index)
    {
        if (index <= 0) return string.Empty;
        int cur = 1, pos = offset;
        while (pos < buf.Length && buf[pos] != 0)
        {
            int end = Array.IndexOf(buf, (byte)0, pos);
            if (end < 0) break;
            if (cur == index) return Encoding.ASCII.GetString(buf, pos, end - pos).Trim();
            cur++;
            pos = end + 1;
        }
        return string.Empty;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetSystemFirmwareTable(uint provider, uint tableId, byte[]? buffer, uint bufferSize);
}
