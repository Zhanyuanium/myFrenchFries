using System.IO.Pipes;
using System.Text.Json;

namespace MyFF.Core;

/// <summary>
/// Client side of the broker pipe. One request per connection: cheap enough (a few ms) and it leaves
/// no state to get out of sync.
/// </summary>
public sealed class BrokerFirmwareGateway : IFirmwareGateway
{
    private readonly TimeSpan _timeout;

    public BrokerFirmwareGateway(TimeSpan? timeout = null) =>
        _timeout = timeout ?? TimeSpan.FromSeconds(5);

    /// <summary>True when a broker is listening and answered the ping.</summary>
    public static bool IsAvailable()
    {
        try
        {
            var response = new BrokerFirmwareGateway(TimeSpan.FromSeconds(2))
                .Call(new BrokerRequest(BrokerCommands.Ping));
            return response is { Ok: true };
        }
        catch (Exception)
        {
            return false;
        }
    }

    public FirmwareResult<PerfMode> ReadMode()
    {
        var response = Call(new BrokerRequest(BrokerCommands.GetMode));
        return response is { Ok: true, Mode: { } value } && PerfModes.IsDefined(value)
            ? FirmwareResult<PerfMode>.Success((PerfMode)value)
            : FirmwareResult<PerfMode>.Failure(response?.ReturnCode ?? BrokerResponse.RoundTripError, response?.Error);
    }

    public FirmwareResult<PerfMode[]> ReadSupportedModes()
    {
        var response = Call(new BrokerRequest(BrokerCommands.GetSupportedModes));
        if (response is not { Ok: true })
            return FirmwareResult<PerfMode[]>.Failure(response?.ReturnCode ?? BrokerResponse.RoundTripError, response?.Error);

        var modes = (response.SupportedModes ?? [])
            .Where(PerfModes.IsDefined)
            .Select(v => (PerfMode)v)
            .ToArray();
        return FirmwareResult<PerfMode[]>.Success(modes);
    }

    public FirmwareResult<bool> SetMode(PerfMode mode)
    {
        var response = Call(new BrokerRequest(BrokerCommands.SetMode, (int)mode));
        return response is { Ok: true }
            ? FirmwareResult<bool>.Success(true)
            : FirmwareResult<bool>.Failure(response?.ReturnCode ?? BrokerResponse.RoundTripError, response?.Error);
    }

    public IReadOnlyList<FirmwareSetting> GetSettings()
    {
        var response = Call(new BrokerRequest(BrokerCommands.GetSettings));
        if (response is not { Ok: true, Settings: { } settings })
            return [];

        return settings
            .Select(s => new FirmwareSetting(
                s.Name,
                s.CurrentValue,
                s.PossibleValues,
                string.Empty,
                s.IsReadOnly,
                RequiresPhysicalPresence: false))
            .ToArray();
    }

    public FirmwareResult<bool> SetSetting(string name, string value, string? password = null)
    {
        var response = Call(new BrokerRequest(BrokerCommands.SetSetting, Name: name, Value: value, Password: password));
        return response is { Ok: true }
            ? FirmwareResult<bool>.Success(true)
            : FirmwareResult<bool>.Failure(response?.ReturnCode ?? BrokerResponse.RoundTripError, response?.Error);
    }

    public bool? GetStartupEnabled()
    {
        var response = Call(new BrokerRequest(BrokerCommands.GetStartup));
        return response is { Ok: true } ? response.StartupEnabled : null;
    }

    public FirmwareResult<bool> SetStartupEnabled(bool enabled)
    {
        var response = Call(new BrokerRequest(BrokerCommands.SetStartup, Enabled: enabled));
        return response is { Ok: true }
            ? FirmwareResult<bool>.Success(enabled)
            : FirmwareResult<bool>.Failure(response?.ReturnCode ?? BrokerResponse.RoundTripError, response?.Error);
    }

    private BrokerResponse? Call(BrokerRequest request)
    {
        using var pipe = new NamedPipeClientStream(".", BrokerJson.PipeName, PipeDirection.InOut, PipeOptions.None);
        pipe.Connect((int)_timeout.TotalMilliseconds);

        var payload = JsonSerializer.SerializeToUtf8Bytes(request, BrokerJson.Options);
        BrokerFraming.WriteFrame(pipe, payload);

        var response = BrokerFraming.ReadFrame(pipe);
        return response is null
            ? null
            : JsonSerializer.Deserialize<BrokerResponse>(response, BrokerJson.Options);
    }
}
