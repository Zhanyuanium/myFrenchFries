using System.Runtime.InteropServices;
using System.Text;
using MyFF.Core;

namespace MyFF.Broker;

internal static class Program
{
    private static NativeBrokerHost? _host;

    private static int Main()
    {
        CoInitializeEx(0, 0);
        CoInitializeSecurity(0, -1, 0, 0, 0, 3, 0, 0, 0);

        byte[] hdr = new byte[2], rep = new byte[BrokerReply.ReplyBytes];
        while (true)
        {
            try
            {
                using var pipe = NativeBrokerHost.CreatePipe(BrokerReply.PipeName);
                pipe.WaitForConnection();
                if (ReadExact(pipe, hdr))
                {
                    var op = (BrokerOp)hdr[0];
                    var pw = op is BrokerOp.SetFanAlwaysOn or BrokerOp.SetBacklightTimeout ? ReadPassword(pipe) : string.Empty;
                    Dispatch(op, hdr[1], pw).WriteTo(rep);
                    pipe.Write(rep);
                    pipe.Flush();
                }
            }
            catch
            {
                _host?.Dispose();
                _host = null;
                Thread.Sleep(250);
            }
        }
    }

    private static BrokerReply Dispatch(BrokerOp op, byte arg, string password)
    {
        var host = _host ??= NativeBrokerHost.TryCreate();
        return op switch
        {
            BrokerOp.Snapshot when host is not null => Snapshot(host),
            BrokerOp.SetMode when host is not null && PerfModes.IsDefined(arg) => SetMode(host, (PerfMode)arg),
            BrokerOp.SetStartup => NativeBrokerHost.SetStartupEnabled(arg != 0)
                ? new BrokerReply(true, 0, null, 0, null, arg != 0)
                : BrokerReply.Fail(1),
            BrokerOp.SetFanAlwaysOn when host is not null => SetFan(host, arg != 0, password),
            BrokerOp.SetBacklightTimeout when host is not null && arg < BrokerReply.BacklightTimeouts.Length => SetBacklight(host, arg, password),
            _ => BrokerReply.Fail(),
        };
    }

    private static BrokerReply Snapshot(NativeBrokerHost h)
    {
        var (ok, rc, mode) = h.ReadMode();
        var (fan, bl, flags) = h.ReadBiosSettingsState();
        return new(ok, rc, mode, h.ReadSupportedMask(), fan, NativeBrokerHost.GetStartupEnabled(), flags, bl);
    }

    private static BrokerReply SetMode(NativeBrokerHost h, PerfMode mode)
    {
        var (ok, rc) = h.SetMode(mode);
        return new(ok, rc, ok ? mode : null, 0, null, null);
    }

    private static BrokerReply SetFan(NativeBrokerHost h, bool enable, string password)
    {
        var (ok, rc) = h.SetBiosSetting("Fan Always On", enable ? "Enable" : "Disable", password);
        return new(ok, rc, null, 0, ok ? enable : null, null);
    }

    private static BrokerReply SetBacklight(NativeBrokerHost h, byte index, string password)
    {
        var (ok, rc) = h.SetBiosSetting("Keyboard Backlight Timeout", BrokerReply.BacklightTimeouts[index].FirmwareValue, password);
        return new(ok, rc, null, 0, null, null, BrokerFlags.None, ok ? index : null);
    }

    private static string ReadPassword(Stream s)
    {
        int len = s.ReadByte();
        if (len <= 0 || len > BrokerReply.MaxPasswordBytes) return string.Empty;
        var buf = new byte[len];
        if (!ReadExact(s, buf)) return string.Empty;
        var pw = Encoding.UTF8.GetString(buf);
        Array.Clear(buf);
        return pw;
    }

    private static bool ReadExact(Stream s, byte[] buf)
    {
        int read = 0;
        while (read < buf.Length)
        {
            int n = s.Read(buf, read, buf.Length - read);
            if (n <= 0) return false;
            read += n;
        }
        return true;
    }

    [DllImport("ole32.dll")] private static extern int CoInitializeEx(IntPtr r, uint coInit);
    [DllImport("ole32.dll")] private static extern int CoInitializeSecurity(IntPtr sd, int c, IntPtr a, IntPtr r1, uint al, uint il, IntPtr list, uint cap, IntPtr r3);
}
