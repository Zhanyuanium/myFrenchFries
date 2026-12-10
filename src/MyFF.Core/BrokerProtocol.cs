using System.Text.Json;
using System.Text.Json.Serialization;

namespace MyFF.Core;

/// <summary>Requests the broker accepts. Fixed set on purpose: no generic "run this WMI query".</summary>
public static class BrokerCommands
{
    public const string Ping = "ping";
    public const string GetMode = "getMode";
    public const string GetSupportedModes = "getSupportedModes";
    public const string SetMode = "setMode";
    public const string GetSettings = "getSettings";
    public const string SetSetting = "setSetting";
    public const string GetStartup = "getStartup";
    public const string SetStartup = "setStartup";
}

public sealed record BrokerRequest(
    [property: JsonPropertyName("command")] string Command,
    [property: JsonPropertyName("mode")] int? Mode = null,
    [property: JsonPropertyName("name")] string? Name = null,
    [property: JsonPropertyName("value")] string? Value = null,
    [property: JsonPropertyName("password")] string? Password = null,
    [property: JsonPropertyName("enabled")] bool? Enabled = null);

public sealed record BrokerSettingDto(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("current")] string? CurrentValue,
    [property: JsonPropertyName("possible")] string[] PossibleValues,
    [property: JsonPropertyName("readOnly")] bool IsReadOnly);

public sealed record BrokerResponse(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("returnCode")] uint ReturnCode = 0,
    [property: JsonPropertyName("error")] string? Error = null,
    [property: JsonPropertyName("mode")] int? Mode = null,
    [property: JsonPropertyName("supportedModes")] int[]? SupportedModes = null,
    [property: JsonPropertyName("settings")] BrokerSettingDto[]? Settings = null,
    [property: JsonPropertyName("startupEnabled")] bool? StartupEnabled = null)
{
    public static BrokerResponse Failure(string error, uint rc = RoundTripError) =>
        new(false, rc, error);

    /// <summary>Not a firmware code: the call never reached the firmware.</summary>
    public const uint RoundTripError = uint.MaxValue;
}

public static class BrokerJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public const string PipeName = "myff.broker";
    public const int MaxFrameBytes = 1 << 20;
}

/// <summary>Length-prefixed UTF-8 JSON frames. One request per pipe connection.</summary>
public static class BrokerFraming
{
    public static void WriteFrame(Stream stream, byte[] payload)
    {
        Span<byte> header = stackalloc byte[4];
        BitConverter.TryWriteBytes(header, payload.Length);
        stream.Write(header);
        stream.Write(payload);
        stream.Flush();
    }

    public static byte[]? ReadFrame(Stream stream)
    {
        var header = new byte[4];
        if (!ReadExactly(stream, header, 4))
            return null;

        var length = BitConverter.ToInt32(header);
        if (length <= 0 || length > BrokerJson.MaxFrameBytes)
            return null;

        var payload = new byte[length];
        return ReadExactly(stream, payload, length) ? payload : null;
    }

    private static bool ReadExactly(Stream stream, byte[] buffer, int count)
    {
        var read = 0;
        while (read < count)
        {
            var n = stream.Read(buffer, read, count - read);
            if (n <= 0)
                return false;
            read += n;
        }

        return true;
    }
}
