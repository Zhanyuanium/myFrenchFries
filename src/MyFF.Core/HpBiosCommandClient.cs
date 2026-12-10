using System.Management;

namespace MyFF.Core;

/// <summary>Outcome of one firmware call. The raw return code always travels with it.</summary>
public readonly record struct FirmwareResult<T>(bool Ok, T? Value, uint ReturnCode, string? Error)
{
    public static FirmwareResult<T> Success(T value) => new(true, value, 0, null);
    public static FirmwareResult<T> Failure(uint rc, string? error = null) => new(false, default, rc, error);
    public override string ToString() => Ok ? "ok" : $"failed (rc={ReturnCode}{ (Error is null ? "" : $", {Error}") })";
}

/// <summary>
/// The HP BIOS command channel in <c>root\WMI</c>. Needs an administrator token; that is exactly why
/// it lives in the broker. Protocol notes: docs/bios-protocol.md.
/// </summary>
public sealed class HpBiosCommandClient : IDisposable
{
    private const string Scope = @"root\WMI";
    private const byte CommandRead = 1;
    private const byte CommandWrite = 2;
    private const uint TypeSupportedModes = 13;   // 0x0D
    private const uint TypeSystemControl = 76;    // 0x4C
    private const int ReadBufferSize = 128;

    private static readonly byte[] Signature = "SECU"u8.ToArray();

    private readonly ManagementObject _interface;
    private readonly ManagementClass _inDataClass;

    private HpBiosCommandClient(ManagementObject iface, ManagementClass inDataClass)
    {
        _interface = iface;
        _inDataClass = inDataClass;
    }

    /// <summary>Why the last <see cref="TryCreate"/> returned null; null when it succeeded.</summary>
    public static string? LastInitError { get; private set; }

    /// <summary>Last low-level invoke failure, for the startup log.</summary>
    public static string? LastInvokeError { get; private set; }

    /// <summary>Returns null when the channel cannot actually be exercised (typically: not elevated).</summary>
    public static HpBiosCommandClient? TryCreate()
    {
        LastInitError = null;
        HpBiosCommandClient? client = null;
        try
        {
            var scope = new ManagementScope($@"\\.\{Scope}");
            scope.Connect();

            using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM hpqBIntM"));
            var instance = searcher.Get().Cast<ManagementObject>().FirstOrDefault();
            if (instance is null)
            {
                LastInitError = "hpqBIntM instance not found";
                return null;
            }

            var inDataClass = new ManagementClass(scope, new ManagementPath("hpqBDataIn"), null);
            client = new HpBiosCommandClient(instance, inDataClass);

            // A class that exists is not the same as a channel we may use: probe it once.
            var probe = client.ReadMode();
            if (!probe.Ok && probe.ReturnCode == uint.MaxValue)
            {
                LastInitError = "probe failed: channel unreachable (not elevated?)";
                client.Dispose();
                return null;
            }

            return client;
        }
        catch (Exception ex)
        {
            LastInitError = ex.GetType().Name + ": " + ex.Message;
            client?.Dispose();
            return null;
        }
    }

    public FirmwareResult<PerfMode> ReadMode()
    {
        var (ok, rc, data) = Invoke(CommandRead, TypeSystemControl, null, ReadBufferSize);
        if (!ok || data.Length < 1)
            return FirmwareResult<PerfMode>.Failure(rc);

        var mode = data[0];
        return PerfModes.IsDefined(mode)
            ? FirmwareResult<PerfMode>.Success((PerfMode)mode)
            : FirmwareResult<PerfMode>.Failure(rc, $"firmware reported unknown mode {mode}");
    }

    public FirmwareResult<PerfMode[]> ReadSupportedModes()
    {
        var (ok, rc, data) = Invoke(CommandRead, TypeSupportedModes, null, ReadBufferSize);
        if (!ok || data.Length < 7)
            return FirmwareResult<PerfMode[]>.Failure(rc);

        var mask = data[6];
        if ((mask & 1) == 0)
            return FirmwareResult<PerfMode[]>.Success([]);   // no validity marker: nothing advertised

        var supported = PerfModes.All.Where(m => (mask & (1 << PerfModes.BitOf(m))) != 0).ToArray();
        return FirmwareResult<PerfMode[]>.Success(supported);
    }

    public FirmwareResult<bool> SetMode(PerfMode mode)
    {
        var payload = new byte[4];
        payload[0] = (byte)mode;
        var (ok, rc, _) = Invoke(CommandWrite, TypeSystemControl, payload, 4);
        return ok ? FirmwareResult<bool>.Success(true) : FirmwareResult<bool>.Failure(rc);
    }

    private (bool Ok, uint ReturnCode, byte[] Data) Invoke(byte command, uint commandType, byte[]? payload, int returnSize)
    {
        using var inData = _inDataClass.CreateInstance();
        inData["Command"] = command;
        inData["CommandType"] = commandType;
        inData["Size"] = (uint)(payload?.Length ?? 0);
        inData["hpqBData"] = payload ?? Array.Empty<byte>();
        inData["Sign"] = Signature;
        inData["Active"] = true;

        var method = returnSize switch
        {
            0 => "hpqBIOSInt0",
            4 => "hpqBIOSInt4",
            128 => "hpqBIOSInt128",
            _ => throw new ArgumentOutOfRangeException(nameof(returnSize)),
        };

        ManagementBaseObject? outParams;
        try
        {
            // Typed in/out parameters. The legacy object[] overload returns only the bool result,
            // which is where the first attempt lost OutData.
            using var inParams = _interface.GetMethodParameters(method);
            inParams["InData"] = inData;
            outParams = _interface.InvokeMethod(method, inParams, null);
        }
        catch (Exception ex)
        {
            // No elevation, no class, no channel: report as unreachable rather than throwing.
            LastInvokeError = ex.GetType().Name + ": " + ex.Message;
            return (false, uint.MaxValue, Array.Empty<byte>());
        }

        if (outParams?["OutData"] is not ManagementBaseObject outData)
        {
            outParams?.Dispose();
            LastInvokeError = "call returned no OutData";
            return (false, uint.MaxValue, Array.Empty<byte>());
        }

        var rc = Convert.ToUInt32(outData["rwReturnCode"]);
        var data = outData["Data"] as byte[] ?? Array.Empty<byte>();
        outParams.Dispose();
        return (rc == 0, rc, data);
    }

    public void Dispose()
    {
        _inDataClass.Dispose();
        _interface.Dispose();
    }
}
