namespace MyFF.Core;

public enum PerfMode : byte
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
    public static readonly PerfMode[] All =
    [
        PerfMode.Performance, PerfMode.Balanced, PerfMode.Cool,
        PerfMode.Quiet, PerfMode.PowerSaver, PerfMode.Auto, PerfMode.Silent,
    ];

    public static int BitOf(PerfMode mode) => mode switch
    {
        PerfMode.Auto => 1,
        PerfMode.Balanced => 2,
        PerfMode.Performance => 3,
        PerfMode.Cool => 4,
        PerfMode.Quiet => 5,
        PerfMode.PowerSaver => 6,
        PerfMode.Silent => 7,
        _ => -1,
    };

    public static bool IsSupported(byte mask, PerfMode mode) =>
        (mask & 1) != 0 && (mask & (1 << BitOf(mode))) != 0;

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
