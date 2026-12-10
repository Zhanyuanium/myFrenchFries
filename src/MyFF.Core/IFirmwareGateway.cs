namespace MyFF.Core;

/// <summary>
/// Everything the UI needs from the firmware, regardless of who is allowed to ask.
/// Two implementations: in-process when the app happens to be elevated, and over the pipe otherwise.
/// </summary>
public interface IFirmwareGateway
{
    FirmwareResult<PerfMode> ReadMode();
    FirmwareResult<PerfMode[]> ReadSupportedModes();
    FirmwareResult<bool> SetMode(PerfMode mode);
    IReadOnlyList<FirmwareSetting> GetSettings();
    FirmwareResult<bool> SetSetting(string name, string value, string? password = null);
    bool? GetStartupEnabled();
    FirmwareResult<bool> SetStartupEnabled(bool enabled);
}

/// <summary>Direct WMI access. Only usable with an administrator token.</summary>
public sealed class DirectFirmwareGateway : IFirmwareGateway, IDisposable
{
    private readonly HpBiosCommandClient _bios;
    private readonly HpFirmwareClient _firmware;
    private Dictionary<string, FirmwareSetting> _settings = new(StringComparer.OrdinalIgnoreCase);

    private DirectFirmwareGateway(HpBiosCommandClient bios, HpFirmwareClient firmware)
    {
        _bios = bios;
        _firmware = firmware;
    }

    public static DirectFirmwareGateway? TryCreate()
    {
        var bios = HpBiosCommandClient.TryCreate();
        if (bios is null)
            return null;

        var firmware = HpFirmwareClient.TryCreate();
        if (firmware is null)
        {
            bios.Dispose();
            return null;
        }

        return new DirectFirmwareGateway(bios, firmware);
    }

    public FirmwareResult<PerfMode> ReadMode() => _bios.ReadMode();

    public FirmwareResult<PerfMode[]> ReadSupportedModes() => _bios.ReadSupportedModes();

    public FirmwareResult<bool> SetMode(PerfMode mode) => _bios.SetMode(mode);

    public IReadOnlyList<FirmwareSetting> GetSettings()
    {
        var list = _firmware.Enumerate();
        _settings = list.ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);
        return list;
    }

    public FirmwareResult<bool> SetSetting(string name, string value, string? password = null)
    {
        var result = _firmware.Set(name, value, password);
        if (result.Ok && _settings.TryGetValue(name, out var existing))
            _settings[name] = existing with { CurrentValue = value };
        return result;
    }

    public bool? GetStartupEnabled() => BrokerStartupTask.GetEnabled();

    public FirmwareResult<bool> SetStartupEnabled(bool enabled) => BrokerStartupTask.SetEnabled(enabled);

    public void Dispose()
    {
        _bios.Dispose();
        _firmware.Dispose();
    }
}
