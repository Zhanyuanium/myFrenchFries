using System.Management;

namespace MyFF.Core;

public sealed record DeviceInfo(
    string Model,
    string BiosVersion,
    string SerialNumber,
    string Cpu,
    uint TotalMemoryMb);

/// <summary>Facts any user token can read; the firmware client adds the rest when elevated.</summary>
public static class DeviceInfoReader
{
    public static DeviceInfo Read()
    {
        string model = string.Empty, bios = string.Empty, serial = string.Empty, cpu = string.Empty;
        uint memory = 0;

        try
        {
            using var cs = new ManagementObjectSearcher("SELECT Model FROM Win32_ComputerSystem");
            foreach (ManagementObject o in cs.Get())
            {
                using (o) { model = o["Model"] as string ?? string.Empty; break; }
            }

            using var b = new ManagementObjectSearcher("SELECT SMBIOSBIOSVersion, SerialNumber FROM Win32_BIOS");
            foreach (ManagementObject o in b.Get())
            {
                using (o)
                {
                    bios = o["SMBIOSBIOSVersion"] as string ?? string.Empty;
                    serial = (o["SerialNumber"] as string ?? string.Empty).Trim();
                    break;
                }
            }

            using var p = new ManagementObjectSearcher("SELECT Name FROM Win32_Processor");
            foreach (ManagementObject o in p.Get())
            {
                using (o) { cpu = (o["Name"] as string ?? string.Empty).Trim(); break; }
            }

            using var m = new ManagementObjectSearcher("SELECT TotalPhysicalMemory FROM Win32_ComputerSystem");
            foreach (ManagementObject o in m.Get())
            {
                using (o)
                {
                    memory = (uint)Math.Round(Convert.ToUInt64(o["TotalPhysicalMemory"] ?? 0UL) / 1024.0 / 1024.0);
                    break;
                }
            }
        }
        catch (ManagementException)
        {
            // Best effort only: the window must still open without WMI.
        }

        return new DeviceInfo(model, bios, MaskSerial(serial), cpu, memory);
    }

    /// <summary>Keep the first four and last three characters; a support agent can still match it.</summary>
    public static string MaskSerial(string serial) =>
        serial.Length <= 8 ? serial : $"{serial[..4]}•••{serial[^3..]}";
}
