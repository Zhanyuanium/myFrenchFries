using System.Management;

namespace MyFF.Core;

public sealed record BatterySnapshot(
    int? Percent,
    uint? RemainingMWh,
    uint? FullChargeMWh,
    uint? DesignMWh,
    int? CycleCount,
    bool OnAc,
    int? VoltageMv)
{
    public double? HealthPercent =>
        DesignMWh is > 0 && FullChargeMWh is not null
            ? Math.Round(100.0 * FullChargeMWh.Value / DesignMWh.Value, 0)
            : null;
}

/// <summary>
/// Battery facts a normal user token can read. Design capacity needs an elevated token, so it is
/// allowed to be null — callers must render "unknown" rather than invent a health figure.
/// </summary>
public static class BatteryInfo
{
    public static BatterySnapshot Read()
    {
        uint? full = null, remaining = null, design = null;
        int? cycles = null, voltage = null;
        var onAc = false;
        int? percent = null;

        try
        {
            using var fullSearcher = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM BatteryFullChargedCapacity");
            foreach (ManagementObject o in fullSearcher.Get())
            {
                using (o)
                {
                    full = ToUInt(o["FullChargedCapacity"]);
                    break;
                }
            }

            using var statusSearcher = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM BatteryStatus");
            foreach (ManagementObject o in statusSearcher.Get())
            {
                using (o)
                {
                    remaining = ToUInt(o["RemainingCapacity"]);
                    voltage = (int?)ToUInt(o["Voltage"]);
                    onAc = Convert.ToBoolean(o["PowerOnline"] ?? false);
                    break;
                }
            }

            using var cycleSearcher = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM BatteryCycleCount");
            foreach (ManagementObject o in cycleSearcher.Get())
            {
                using (o)
                {
                    cycles = (int?)ToUInt(o["CycleCount"]);
                    break;
                }
            }

            // Elevation-only on most machines; null is a legitimate answer here.
            using var staticSearcher = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM BatteryStaticData");
            foreach (ManagementObject o in staticSearcher.Get())
            {
                using (o)
                {
                    design = ToUInt(o["DesignedCapacity"]);
                    break;
                }
            }
        }
        catch (ManagementException)
        {
            // WMI is absent or blocked; fall through with whatever we have.
        }

        if (full is > 0 && remaining is not null)
            percent = (int)Math.Round(100.0 * remaining.Value / full.Value);

        return new BatterySnapshot(percent, remaining, full, design, cycles, onAc, voltage);
    }

    private static uint? ToUInt(object? value)
    {
        try
        {
            return value is null ? null : Convert.ToUInt32(value);
        }
        catch (Exception)
        {
            return null;
        }
    }
}
