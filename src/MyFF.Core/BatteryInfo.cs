using System.Runtime.InteropServices;

namespace MyFF.Core;

public readonly record struct BatterySnapshot(
    int? Percent,
    uint? RemainingMWh,
    uint? FullChargeMWh,
    uint? DesignMWh,
    int? CycleCount,
    bool OnAc)
{
    public double? HealthPercent =>
        DesignMWh is > 0 && FullChargeMWh is not null
            ? Math.Round(100.0 * FullChargeMWh.Value / DesignMWh.Value, 0)
            : null;
}

/// <summary>Zero-WMI battery reader via SetupDi + IOCTL_BATTERY_* (&lt;2 ms, works unelevated).</summary>
public static unsafe class BatteryInfo
{
    private static readonly Guid GuidDevInterfaceBattery = new("72631E54-78A4-11D0-BCF7-00AA00B7B32A");
    private const uint DigcfPresent = 0x02, DigcfDeviceInterface = 0x10;
    private const uint IoctlBatteryQueryTag = 0x294040;
    private const uint IoctlBatteryQueryInformation = 0x294044;
    private const uint IoctlBatteryQueryStatus = 0x29404C;

    public static BatterySnapshot Read()
    {
        bool onAc = GetSystemPowerStatus(out var sps) && sps.ACLineStatus == 1;
        int? percent = sps.BatteryLifePercent <= 100 ? sps.BatteryLifePercent : null;

        uint? full = null, design = null, remaining = null;
        int? cycles = null;

        var guid = GuidDevInterfaceBattery;
        var hDevInfo = SetupDiGetClassDevsW(ref guid, null, IntPtr.Zero, DigcfPresent | DigcfDeviceInterface);
        if (hDevInfo != IntPtr.Zero && hDevInfo != new IntPtr(-1))
        {
            try
            {
                var ifData = new SpDeviceInterfaceData { CbSize = (uint)sizeof(SpDeviceInterfaceData) };
                if (SetupDiEnumDeviceInterfaces(hDevInfo, IntPtr.Zero, ref guid, 0, ref ifData))
                {
                    SetupDiGetDeviceInterfaceDetailW(hDevInfo, ref ifData, IntPtr.Zero, 0, out uint reqSize, IntPtr.Zero);
                    if (reqSize > 4 && reqSize <= 2048)
                    {
                        byte* detail = stackalloc byte[(int)reqSize];
                        *(uint*)detail = IntPtr.Size == 8 ? 8u : 6u; // SP_DEVICE_INTERFACE_DETAIL_DATA_W.cbSize
                        if (SetupDiGetDeviceInterfaceDetailW(hDevInfo, ref ifData, (IntPtr)detail, reqSize, out _, IntPtr.Zero))
                        {
                            var path = Marshal.PtrToStringUni((IntPtr)(detail + 4));
                            if (!string.IsNullOrEmpty(path))
                                ReadFromDevice(path, ref full, ref design, ref remaining, ref cycles, ref onAc);
                        }
                    }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(hDevInfo); }
        }

        if (full is > 0 && remaining is not null)
            percent = (int)Math.Round(100.0 * remaining.Value / full.Value);

        return new BatterySnapshot(percent, remaining, full, design, cycles, onAc);
    }

    private static void ReadFromDevice(string path, ref uint? full, ref uint? design, ref uint? remaining, ref int? cycles, ref bool onAc)
    {
        var h = CreateFileW(path, 0xC0000000u, 3, IntPtr.Zero, 3, 0x80, IntPtr.Zero);
        if (h == IntPtr.Zero || h == new IntPtr(-1)) return;
        try
        {
            uint wait = 0, tag = 0, ret = 0;
            if (!DeviceIoControl(h, IoctlBatteryQueryTag, &wait, 4, &tag, 4, out ret, IntPtr.Zero) || tag == 0)
                return;

            var qInfo = new BatteryQueryInformation { BatteryTag = tag, InformationLevel = 0 };
            BatteryInformation info = default;
            if (DeviceIoControl(h, IoctlBatteryQueryInformation, &qInfo, (uint)sizeof(BatteryQueryInformation),
                &info, (uint)sizeof(BatteryInformation), out ret, IntPtr.Zero))
            {
                if (info.DesignedCapacity > 0) design = info.DesignedCapacity;
                if (info.FullChargedCapacity > 0) full = info.FullChargedCapacity;
                if (info.CycleCount > 0) cycles = (int)info.CycleCount;
            }

            var wStatus = new BatteryWaitStatus { BatteryTag = tag };
            BatteryStatus status = default;
            if (DeviceIoControl(h, IoctlBatteryQueryStatus, &wStatus, (uint)sizeof(BatteryWaitStatus),
                &status, (uint)sizeof(BatteryStatus), out ret, IntPtr.Zero))
            {
                if (status.Capacity != 0xFFFFFFFF) remaining = status.Capacity;
                onAc = (status.PowerState & 1) != 0;
            }
        }
        finally { CloseHandle(h); }
    }

    [StructLayout(LayoutKind.Sequential)] private struct SystemPowerStatus { public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag; public uint BatteryLifeTime, BatteryFullLifeTime; }
    [StructLayout(LayoutKind.Sequential)] private struct SpDeviceInterfaceData { public uint CbSize; public Guid InterfaceClassGuid; public uint Flags; public nuint Reserved; }
    [StructLayout(LayoutKind.Sequential)] private struct BatteryQueryInformation { public uint BatteryTag, InformationLevel, AtRate; }
    [StructLayout(LayoutKind.Sequential)] private struct BatteryInformation { public uint Capabilities; public byte Technology, R0, R1, R2; public uint Chemistry, DesignedCapacity, FullChargedCapacity, DefaultAlert1, DefaultAlert2, CriticalBias, CycleCount; }
    [StructLayout(LayoutKind.Sequential)] private struct BatteryWaitStatus { public uint BatteryTag, Timeout, PowerState, LowCapacity, HighCapacity; }
    [StructLayout(LayoutKind.Sequential)] private struct BatteryStatus { public uint PowerState, Capacity, Voltage; public int Rate; }

    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetSystemPowerStatus(out SystemPowerStatus sps);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, string? enumerator, IntPtr hwndParent, uint flags);
    [DllImport("setupapi.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetupDiEnumDeviceInterfaces(IntPtr hDevInfo, IntPtr devInfoData, ref Guid interfaceClassGuid, uint memberIndex, ref SpDeviceInterfaceData data);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr hDevInfo, ref SpDeviceInterfaceData data, IntPtr detail, uint detailSize, out uint requiredSize, IntPtr devInfoData);
    [DllImport("setupapi.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr hDevInfo);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr sa, uint disp, uint flags, IntPtr tmpl);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeviceIoControl(IntPtr h, uint code, void* inBuf, uint inSize, void* outBuf, uint outSize, out uint ret, IntPtr ov);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseHandle(IntPtr h);
}
