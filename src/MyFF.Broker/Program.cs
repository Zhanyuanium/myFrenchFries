using System.Runtime.InteropServices;
using MyFF.Core;

namespace MyFF.Broker;

internal static class Program
{
    private static NativeBrokerHost? _host;

    private static int Main()
    {
        CoInitializeEx(0, 0);
        CoInitializeSecurity(0, -1, 0, 0, 0, 3, 0, 0, 0);

        byte[] req = new byte[BrokerReply.RequestBytes], rep = new byte[BrokerReply.ReplyBytes];
        while (true)
        {
            try
            {
                using var pipe = NativeBrokerHost.CreatePipe(BrokerReply.PipeName);
                pipe.WaitForConnection();
                if (pipe.Read(req, 0, req.Length) == req.Length)
                {
                    Dispatch((BrokerOp)req[0], req[1]).WriteTo(rep);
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

    private static BrokerReply Dispatch(BrokerOp op, byte arg)
    {
        var host = _host ??= NativeBrokerHost.TryCreate();
        return op switch
        {
            BrokerOp.Snapshot when host is not null => Snapshot(host),
            BrokerOp.SetMode when host is not null && PerfModes.IsDefined(arg) => SetMode(host, (PerfMode)arg),
            BrokerOp.SetStartup => NativeBrokerHost.SetStartupEnabled(arg != 0)
                ? new BrokerReply(true, 0, null, 0, null, arg != 0)
                : BrokerReply.Fail(1),
            _ => BrokerReply.Fail(),
        };
    }

    private static BrokerReply Snapshot(NativeBrokerHost h)
    {
        var (ok, rc, mode) = h.ReadMode();
        return new(ok, rc, mode, h.ReadSupportedMask(), h.ReadFanAlwaysOn(), NativeBrokerHost.GetStartupEnabled());
    }

    private static BrokerReply SetMode(NativeBrokerHost h, PerfMode mode)
    {
        var (ok, rc) = h.SetMode(mode);
        return new(ok, rc, ok ? mode : null, 0, null, null);
    }

    [DllImport("ole32.dll")] private static extern int CoInitializeEx(IntPtr r, uint coInit);
    [DllImport("ole32.dll")] private static extern int CoInitializeSecurity(IntPtr sd, int c, IntPtr a, IntPtr r1, uint al, uint il, IntPtr list, uint cap, IntPtr r3);
}
