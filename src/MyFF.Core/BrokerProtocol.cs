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
    GetAllBios = 6,
    SetBiosByName = 7,
}

[Flags]
public enum BrokerFlags : byte
{
    None = 0,
    SetupPasswordSet = 1 << 0,
    FanWritable = 1 << 1,
    BacklightWritable = 1 << 2,
}

[Flags]
public enum BiosEntryFlags : byte
{
    None = 0,
    ReadOnly = 1 << 0,
    RequiresPhysicalPresence = 1 << 1,
    HighSecurity = 1 << 2,
    HiddenInUi = 1 << 3,
}

public sealed record BiosEntry(
    string Name,
    string Path,
    string CurrentValue,
    string[] PossibleValues,
    BiosEntryFlags Flags)
{
    private static readonly string[] DangerKeywords =
    [
        "Clear", "Reset", "Permanent", "Manufacturing", "Secure Boot", "TPM",
        "Sure Start", "SureStart", "Password", "Rollback", "Policy", "Absolute",
        "Lock", "Boot Order", "Factory", "Custom Defaults", "Restrict", "OOBE",
        "PanelROM", "PIN Load", "Minimum BIOS", "Credential", "System Management",
        "Intrusion", "Administrator", "Authentication", "Pre-boot", "Update",
        "Recovery", "Provision", "Firmware", "Encryption", "DriveLock"
    ];

    public bool IsReadOnly => (Flags & BiosEntryFlags.ReadOnly) != 0;
    public bool RequiresPhysicalPresence => (Flags & BiosEntryFlags.RequiresPhysicalPresence) != 0;
    public bool IsHighSecurity => (Flags & BiosEntryFlags.HighSecurity) != 0;
    public bool IsHiddenInUi => (Flags & BiosEntryFlags.HiddenInUi) != 0;
    public bool IsDangerous => RequiresPhysicalPresence || IsHighSecurity || IsHiddenInUi || MatchesDanger(Name);

    public bool IsBooleanToggle =>
        PossibleValues.Length == 2 &&
        PossibleValues.Any(v => v.Equals("Enable", StringComparison.OrdinalIgnoreCase) || v.Equals("Enabled", StringComparison.OrdinalIgnoreCase)) &&
        PossibleValues.Any(v => v.Equals("Disable", StringComparison.OrdinalIgnoreCase) || v.Equals("Disabled", StringComparison.OrdinalIgnoreCase));

    private static bool MatchesDanger(string name)
    {
        foreach (var kw in DangerKeywords)
            if (name.Contains(kw, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public static byte[] SerializeList(IReadOnlyList<BiosEntry> items)
    {
        using var ms = new MemoryStream(Math.Max(256, items.Count * 96));
        using var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
        bw.Write((ushort)Math.Min(items.Count, ushort.MaxValue));
        foreach (var it in items)
        {
            bw.Write((byte)it.Flags);
            WriteStr(bw, it.Name);
            WriteStr(bw, it.Path);
            WriteStr(bw, it.CurrentValue);
            WriteStr(bw, string.Join('|', it.PossibleValues));
        }
        return ms.ToArray();
    }

    public static List<BiosEntry> DeserializeList(byte[] data)
    {
        var list = new List<BiosEntry>();
        if (data.Length < 2) return list;
        using var ms = new MemoryStream(data, writable: false);
        using var br = new BinaryReader(ms, Encoding.UTF8, leaveOpen: true);
        int count = br.ReadUInt16();
        for (int i = 0; i < count && ms.Position < ms.Length; i++)
        {
            var flags = (BiosEntryFlags)br.ReadByte();
            var name = ReadStr(br);
            var path = ReadStr(br);
            var cur = ReadStr(br);
            var rawPos = ReadStr(br);
            var pos = string.IsNullOrEmpty(rawPos) ? [] : rawPos.Split('|', StringSplitOptions.RemoveEmptyEntries);
            list.Add(new BiosEntry(name, path, cur, pos, flags));
        }
        return list;
    }

    private static void WriteStr(BinaryWriter bw, string s)
    {
        var bytes = string.IsNullOrEmpty(s) ? [] : Encoding.UTF8.GetBytes(s);
        bw.Write((ushort)Math.Min(bytes.Length, ushort.MaxValue));
        if (bytes.Length > 0) bw.Write(bytes, 0, Math.Min(bytes.Length, ushort.MaxValue));
    }

    private static string ReadStr(BinaryReader br)
    {
        int len = br.ReadUInt16();
        return len == 0 ? string.Empty : Encoding.UTF8.GetString(br.ReadBytes(len));
    }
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

    public static List<BiosEntry> GetAllBiosSettings()
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", BrokerReply.PipeName, PipeDirection.InOut, PipeOptions.None);
            pipe.Connect(3000);
            Span<byte> req = [(byte)BrokerOp.GetAllBios, 0];
            pipe.Write(req);
            pipe.Flush();

            Span<byte> lenBuf = stackalloc byte[4];
            pipe.ReadExactly(lenBuf);
            int len = BinaryPrimitives.ReadInt32LittleEndian(lenBuf);
            if (len <= 0 || len > 1 << 20) return [];

            var payload = new byte[len];
            pipe.ReadExactly(payload);
            return BiosEntry.DeserializeList(payload);
        }
        catch { return []; }
    }

    public static BrokerReply SetBiosByName(string name, string value, string? password)
    {
        try
        {
            var nBytes = Encoding.UTF8.GetBytes(name);
            var vBytes = Encoding.UTF8.GetBytes(value);
            var pwBytes = string.IsNullOrEmpty(password) ? [] : Encoding.UTF8.GetBytes(password);
            if (nBytes.Length > 512 || vBytes.Length > 512 || pwBytes.Length > BrokerReply.MaxPasswordBytes)
                return BrokerReply.Fail(5);

            using var pipe = new NamedPipeClientStream(".", BrokerReply.PipeName, PipeDirection.InOut, PipeOptions.None);
            pipe.Connect(3000);

            var req = new byte[2 + 2 + nBytes.Length + 2 + vBytes.Length + 1 + pwBytes.Length];
            int pos = 0;
            req[pos++] = (byte)BrokerOp.SetBiosByName;
            req[pos++] = 0;
            BinaryPrimitives.WriteUInt16LittleEndian(req.AsSpan(pos, 2), (ushort)nBytes.Length); pos += 2;
            nBytes.CopyTo(req, pos); pos += nBytes.Length;
            BinaryPrimitives.WriteUInt16LittleEndian(req.AsSpan(pos, 2), (ushort)vBytes.Length); pos += 2;
            vBytes.CopyTo(req, pos); pos += vBytes.Length;
            req[pos++] = (byte)pwBytes.Length;
            pwBytes.CopyTo(req, pos);

            pipe.Write(req);
            pipe.Flush();
            Array.Clear(req);
            Array.Clear(pwBytes);

            Span<byte> rep = stackalloc byte[BrokerReply.ReplyBytes];
            pipe.ReadExactly(rep);
            return BrokerReply.ReadFrom(rep);
        }
        catch { return BrokerReply.Fail(); }
    }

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
