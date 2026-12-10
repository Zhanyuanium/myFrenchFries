using System.Buffers.Binary;
using System.IO.Pipes;

namespace MyFF.Core;

public enum BrokerOp : byte
{
    Snapshot = 1,
    SetMode = 2,
    SetStartup = 3,
}

/// <summary>
/// Fixed 10-byte binary response from MyFF.Broker:
/// [0] ok (0/1), [1..4] rc (uint32 LE), [5] mode (0xFF=unknown), [6] supportedMask,
/// [7] fanAlwaysOn (0/1/0xFF), [8] startupEnabled (0/1/0xFF), [9] reserved.
/// </summary>
public readonly record struct BrokerReply(
    bool Ok,
    uint ReturnCode,
    PerfMode? Mode,
    byte SupportedMask,
    bool? FanAlwaysOn,
    bool? StartupEnabled)
{
    public const string PipeName = "myff.broker";
    public const int RequestBytes = 2;
    public const int ReplyBytes = 10;
    public const uint TransportError = uint.MaxValue;

    public static BrokerReply Fail(uint rc = TransportError) => new(false, rc, null, 0, null, null);

    public void WriteTo(Span<byte> buf)
    {
        buf[0] = Ok ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteUInt32LittleEndian(buf[1..5], ReturnCode);
        buf[5] = Mode is { } m ? (byte)m : (byte)0xFF;
        buf[6] = SupportedMask;
        buf[7] = FanAlwaysOn is { } f ? (f ? (byte)1 : (byte)0) : (byte)0xFF;
        buf[8] = StartupEnabled is { } s ? (s ? (byte)1 : (byte)0) : (byte)0xFF;
        buf[9] = 0;
    }

    public static BrokerReply ReadFrom(ReadOnlySpan<byte> buf) => new(
        Ok: buf[0] != 0,
        ReturnCode: BinaryPrimitives.ReadUInt32LittleEndian(buf[1..5]),
        Mode: PerfModes.IsDefined(buf[5]) ? (PerfMode)buf[5] : null,
        SupportedMask: buf[6],
        FanAlwaysOn: buf[7] <= 1 ? buf[7] == 1 : null,
        StartupEnabled: buf[8] <= 1 ? buf[8] == 1 : null);
}

public static class BrokerClient
{
    public static BrokerReply GetSnapshot() => Call(BrokerOp.Snapshot, 0);
    public static BrokerReply SetMode(PerfMode mode) => Call(BrokerOp.SetMode, (byte)mode);
    public static BrokerReply SetStartup(bool enabled) => Call(BrokerOp.SetStartup, enabled ? (byte)1 : (byte)0);

    private static BrokerReply Call(BrokerOp op, byte arg)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", BrokerReply.PipeName, PipeDirection.InOut, PipeOptions.None);
            pipe.Connect(1500);

            Span<byte> req = [(byte)op, arg];
            pipe.Write(req);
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
