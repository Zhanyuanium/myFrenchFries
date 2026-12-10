using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text;

namespace MyFF.Core;

public enum BrokerOp : byte
{
    Snapshot = 1,
    SetMode = 2,
    SetStartup = 3,
    SetFanAlwaysOn = 4,
    SetBacklightTimeout = 5,
}

[Flags]
public enum BrokerFlags : byte
{
    None = 0,
    SetupPasswordSet = 1 << 0,
    FanWritable = 1 << 1,
    BacklightWritable = 1 << 2,
}

/// <summary>
/// Fixed 11-byte binary response from MyFF.Broker:
/// [0] ok (0/1), [1..4] rc (uint32 LE), [5] mode (0xFF=unknown), [6] supportedMask,
/// [7] fanAlwaysOn (0/1/0xFF), [8] startupEnabled (0/1/0xFF), [9] BrokerFlags,
/// [10] backlightIndex (0..5, 0xFF=unknown).
/// </summary>
public readonly record struct BrokerReply(
    bool Ok,
    uint ReturnCode,
    PerfMode? Mode,
    byte SupportedMask,
    bool? FanAlwaysOn,
    bool? StartupEnabled,
    BrokerFlags Flags = BrokerFlags.None,
    byte? BacklightIndex = null)
{
    public const string PipeName = "myff.broker";
    public const int ReplyBytes = 11;
    public const int MaxPasswordBytes = 128;
    public const uint TransportError = uint.MaxValue;

    public static readonly (string Label, string FirmwareValue)[] BacklightTimeouts =
    [
        ("5 秒", "5 secs."),
        ("15 秒", "15 secs."),
        ("30 秒", "30 secs."),
        ("1 分钟", "1 min.."),
        ("5 分钟", "5 mins."),
        ("从不", "Never."),
    ];

    public bool SetupPasswordSet => (Flags & BrokerFlags.SetupPasswordSet) != 0;
    public bool FanWritable => (Flags & BrokerFlags.FanWritable) != 0;
    public bool BacklightWritable => (Flags & BrokerFlags.BacklightWritable) != 0;

    public static BrokerReply Fail(uint rc = TransportError) => new(false, rc, null, 0, null, null, BrokerFlags.None, null);

    public static byte? FindBacklightIndex(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        for (byte i = 0; i < BacklightTimeouts.Length; i++)
        {
            var fw = BacklightTimeouts[i].FirmwareValue;
            if (string.Equals(raw, fw, StringComparison.OrdinalIgnoreCase) ||
                raw.Contains("*" + fw, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return null;
    }

    public void WriteTo(Span<byte> buf)
    {
        buf[0] = Ok ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteUInt32LittleEndian(buf[1..5], ReturnCode);
        buf[5] = Mode is { } m ? (byte)m : (byte)0xFF;
        buf[6] = SupportedMask;
        buf[7] = FanAlwaysOn is { } f ? (f ? (byte)1 : (byte)0) : (byte)0xFF;
        buf[8] = StartupEnabled is { } s ? (s ? (byte)1 : (byte)0) : (byte)0xFF;
        buf[9] = (byte)Flags;
        buf[10] = BacklightIndex is { } b && b < BacklightTimeouts.Length ? b : (byte)0xFF;
    }

    public static BrokerReply ReadFrom(ReadOnlySpan<byte> buf) => new(
        Ok: buf[0] != 0,
        ReturnCode: BinaryPrimitives.ReadUInt32LittleEndian(buf[1..5]),
        Mode: PerfModes.IsDefined(buf[5]) ? (PerfMode)buf[5] : null,
        SupportedMask: buf[6],
        FanAlwaysOn: buf[7] <= 1 ? buf[7] == 1 : null,
        StartupEnabled: buf[8] <= 1 ? buf[8] == 1 : null,
        Flags: (BrokerFlags)buf[9],
        BacklightIndex: buf[10] < BacklightTimeouts.Length ? buf[10] : null);
}

public static class BrokerClient
{
    public static BrokerReply GetSnapshot() => Call(BrokerOp.Snapshot, 0);
    public static BrokerReply SetMode(PerfMode mode) => Call(BrokerOp.SetMode, (byte)mode);
    public static BrokerReply SetStartup(bool enabled) => Call(BrokerOp.SetStartup, enabled ? (byte)1 : (byte)0);
    public static BrokerReply SetFanAlwaysOn(bool enabled, string? password) => Call(BrokerOp.SetFanAlwaysOn, enabled ? (byte)1 : (byte)0, password);
    public static BrokerReply SetBacklightTimeout(byte index, string? password) => Call(BrokerOp.SetBacklightTimeout, index, password);

    private static BrokerReply Call(BrokerOp op, byte arg, string? password = null)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", BrokerReply.PipeName, PipeDirection.InOut, PipeOptions.None);
            pipe.Connect(1500);

            if (op is BrokerOp.SetFanAlwaysOn or BrokerOp.SetBacklightTimeout)
            {
                var pwBytes = string.IsNullOrEmpty(password) ? [] : Encoding.UTF8.GetBytes(password);
                if (pwBytes.Length > BrokerReply.MaxPasswordBytes)
                    return BrokerReply.Fail(5);

                var req = new byte[3 + pwBytes.Length];
                req[0] = (byte)op;
                req[1] = arg;
                req[2] = (byte)pwBytes.Length;
                pwBytes.CopyTo(req, 3);
                pipe.Write(req);
                Array.Clear(req);
                Array.Clear(pwBytes);
            }
            else
            {
                Span<byte> req = [(byte)op, arg];
                pipe.Write(req);
            }
            pipe.Flush();

            Span<byte> rep = stackalloc byte[BrokerReply.ReplyBytes];
            pipe.ReadExactly(rep);
            return BrokerReply.ReadFrom(rep);
        }
        catch
        {
            return BrokerReply.Fail();
        }
    }
}
