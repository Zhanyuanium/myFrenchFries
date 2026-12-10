namespace MyFF.Core;

/// <summary>
/// Thermal / performance mode as understood by the HP BIOS system-control interface.
/// The numbering is fixed by the firmware, not by us: never reorder.
/// </summary>
public enum PerfMode
{
    Performance = 0,
    Balanced = 1,
    Cool = 2,
    Quiet = 3,
    PowerSaver = 4,
    Auto = 5,
    Silent = 6,
}

public static class PerfModes
{
    /// <summary>All modes, always — availability is a per-machine fact, not an enum fact.</summary>
    public static readonly PerfMode[] All =
    [
        PerfMode.Performance,
        PerfMode.Balanced,
        PerfMode.Cool,
        PerfMode.Quiet,
        PerfMode.PowerSaver,
        PerfMode.Auto,
        PerfMode.Silent,
    ];

    /// <summary>Bit index inside the supported-mode bitmap (byte 6 of the 0x0D response).</summary>
    public static int BitOf(PerfMode mode) => mode switch
    {
        PerfMode.Performance => 3,
        PerfMode.Balanced => 2,
        PerfMode.Cool => 4,
        PerfMode.Quiet => 5,
        PerfMode.PowerSaver => 6,
        PerfMode.Auto => 1,
        PerfMode.Silent => 7,
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };

    /// <summary>bit 1..7 → mode, per SystemControlCoreBase's modeOrderMap.</summary>
    public static PerfMode? FromBit(int bit) => bit switch
    {
        1 => PerfMode.Auto,
        2 => PerfMode.Balanced,
        3 => PerfMode.Performance,
        4 => PerfMode.Cool,
        5 => PerfMode.Quiet,
        6 => PerfMode.PowerSaver,
        7 => PerfMode.Silent,
        _ => null,
    };

    public static string DisplayName(PerfMode mode) => mode switch
    {
        PerfMode.Performance => "性能",
        PerfMode.Balanced => "均衡",
        PerfMode.Cool => "凉爽",
        PerfMode.Quiet => "安静",
        PerfMode.PowerSaver => "节能",
        PerfMode.Auto => "智能感应",
        PerfMode.Silent => "静音",
        _ => mode.ToString(),
    };

    public static bool IsDefined(int value) => value is >= 0 and <= 6;
}
