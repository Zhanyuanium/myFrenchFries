using System.IO.Pipes;
using System.Text.Json;
using MyFF.Core;

namespace MyFF.Broker;

/// <summary>
/// The privileged half of myFF: serves a fixed command set over a named pipe.
/// Started at logon by a scheduled task with highest privileges, no window, no tray.
/// See docs/architecture.md.
/// </summary>
internal static class Program
{
    private static readonly string LogDirectory =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "myFF");

    private static IFirmwareGateway? _gateway;

    private static int Main()
    {
        try
        {
            Directory.CreateDirectory(LogDirectory);
            Directory.CreateDirectory(LogDirectory); // idempotent, keeps the intent obvious
        }
        catch
        {
            // A missing log directory must not stop the service.
        }

        Log($"broker start, pid={Environment.ProcessId}, user={Environment.UserDomainName}\\{Environment.UserName}");

        while (true)
        {
            try
            {
                using var server = PrivilegedPipe.Create(BrokerJson.PipeName);

                server.WaitForConnection();
                Handle(server);
            }
            catch (Exception ex)
            {
                Log("loop: " + ex);
                Thread.Sleep(500);
            }
        }
    }

    private static void Handle(Stream stream)
    {
        byte[]? payload;
        try
        {
            payload = BrokerFraming.ReadFrame(stream);
        }
        catch (Exception ex)
        {
            Log("read: " + ex.Message);
            return;
        }

        if (payload is null)
            return;

        BrokerRequest? request;
        try
        {
            request = JsonSerializer.Deserialize<BrokerRequest>(payload, BrokerJson.Options);
        }
        catch (JsonException ex)
        {
            WriteResponse(stream, BrokerResponse.Failure("bad request: " + ex.Message));
            return;
        }

        if (request is null)
        {
            WriteResponse(stream, BrokerResponse.Failure("empty request"));
            return;
        }

        var response = Dispatch(request);
        WriteResponse(stream, response);
    }

    private static BrokerResponse Dispatch(BrokerRequest request)
    {
        var gateway = _gateway ??= DirectFirmwareGateway.TryCreate()!;
        if (gateway is null)
        {
            _gateway = null;
            return BrokerResponse.Failure("firmware channel unavailable");
        }

        try
        {
            switch (request.Command)
            {
                case BrokerCommands.Ping:
                    return new BrokerResponse(true);

                case BrokerCommands.GetMode:
                {
                    var result = gateway.ReadMode();
                    return result.Ok
                        ? new BrokerResponse(true, Mode: (int)result.Value!)
                        : BrokerResponse.Failure(result.Error ?? "read mode failed", result.ReturnCode);
                }

                case BrokerCommands.GetSupportedModes:
                {
                    var result = gateway.ReadSupportedModes();
                    return result.Ok
                        ? new BrokerResponse(true, SupportedModes: result.Value!.Select(m => (int)m).ToArray())
                        : BrokerResponse.Failure(result.Error ?? "read supported modes failed", result.ReturnCode);
                }

                case BrokerCommands.SetMode:
                {
                    if (request.Mode is not { } raw || !PerfModes.IsDefined(raw))
                        return BrokerResponse.Failure("invalid mode");

                    var result = gateway.SetMode((PerfMode)raw);
                    return result.Ok
                        ? new BrokerResponse(true)
                        : BrokerResponse.Failure(result.Error ?? "set mode failed", result.ReturnCode);
                }

                case BrokerCommands.GetSettings:
                {
                    var settings = gateway.GetSettings()
                        .Select(s => new BrokerSettingDto(s.Name, s.CurrentValue, s.PossibleValues, s.IsReadOnly))
                        .ToArray();
                    return new BrokerResponse(true, Settings: settings);
                }

                case BrokerCommands.SetSetting:
                {
                    if (string.IsNullOrWhiteSpace(request.Name) || request.Value is null)
                        return BrokerResponse.Failure("missing name or value");

                    var result = gateway.SetSetting(request.Name, request.Value, request.Password);
                    return result.Ok
                        ? new BrokerResponse(true)
                        : BrokerResponse.Failure(result.Error ?? "set setting failed", result.ReturnCode);
                }

                case BrokerCommands.GetStartup:
                    return new BrokerResponse(true, StartupEnabled: gateway.GetStartupEnabled());

                case BrokerCommands.SetStartup:
                {
                    if (request.Enabled is not { } enabled)
                        return BrokerResponse.Failure("missing enabled");

                    var result = gateway.SetStartupEnabled(enabled);
                    return result.Ok
                        ? new BrokerResponse(true, StartupEnabled: enabled)
                        : BrokerResponse.Failure(result.Error ?? "set startup failed", result.ReturnCode);
                }

                default:
                    return BrokerResponse.Failure("unknown command");
            }
        }
        catch (Exception ex)
        {
            Log($"{request.Command}: {ex}");
            _gateway = null;
            return BrokerResponse.Failure(ex.Message);
        }
    }

    private static void WriteResponse(Stream stream, BrokerResponse response)
    {
        try
        {
            var payload = JsonSerializer.SerializeToUtf8Bytes(response, BrokerJson.Options);
            BrokerFraming.WriteFrame(stream, payload);
        }
        catch (Exception ex)
        {
            Log("write: " + ex.Message);
        }
    }

    private static void Log(string message)
    {
        try
        {
            File.AppendAllText(
                Path.Combine(LogDirectory, "broker.log"),
                $"[{DateTime.Now:O}] {message}{Environment.NewLine}");
        }
        catch
        {
            // Logging is best effort; never fail the request because of it.
        }
    }
}
