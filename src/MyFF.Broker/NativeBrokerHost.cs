using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using MyFF.Core;

namespace MyFF.Broker;

/// <summary>
/// NativeAOT-safe COM helpers: WMI (root\WMI:hpqBIntM &amp; root\HP\InstrumentedBIOS),
/// Task Scheduler 2.0 (ITaskService), and Medium-IL named pipe creation.
/// </summary>
internal sealed unsafe class NativeBrokerHost : IDisposable
{
    private static readonly Guid ClsidWbem = new("4590F811-1D3A-11D0-891F-00AA004B2E24");
    private static readonly Guid IidWbem = new("DC12A687-737F-11CF-884D-00AA004B2E24");
    private static readonly Guid ClsidTask = new("0F87369F-A4E5-4CFC-BD3E-73E6154572DD");
    private static readonly Guid IidTask = new("2FABA4C7-4DA9-4013-9697-20CC3FD40F85");
    private static readonly byte[] Sign = "SECU"u8.ToArray();

    private void* _wmi, _hpBios;
    private string? _intmPath, _settingIfacePath;
    private byte? _mask;
    private BrokerFlags _flags;
    private bool _flagsLoaded;

    public static NativeBrokerHost? TryCreate()
    {
        var h = new NativeBrokerHost { _wmi = ConnectWmi(@"ROOT\WMI"), _hpBios = ConnectWmi(@"ROOT\HP\InstrumentedBIOS") };
        if (h._wmi is null || string.IsNullOrEmpty(h._intmPath = QueryProp(h._wmi, "SELECT __RELPATH FROM hpqBIntM", "__RELPATH")))
        {
            h.Dispose();
            return null;
        }
        return h;
    }

    public (bool Ok, uint Rc, PerfMode? Mode) ReadMode()
    {
        var (ok, rc, d) = ExecBios(1, 76, null, "hpqBIOSInt128");
        return ok && d is { Length: >= 1 } && PerfModes.IsDefined(d[0]) ? (true, 0, (PerfMode)d[0]) : (false, rc, null);
    }

    public byte ReadSupportedMask()
    {
        if (_mask is { } m) return m;
        var (ok, _, d) = ExecBios(1, 13, null, "hpqBIOSInt128");
        return ok && d is { Length: >= 7 } ? (_mask = d[6]).Value : (byte)0;
    }

    public (bool Ok, uint Rc) SetMode(PerfMode mode)
    {
        var (ok, rc, _) = ExecBios(2, 76, [(byte)mode, 0, 0, 0], "hpqBIOSInt4");
        return (ok, rc);
    }

    public (bool? FanAlwaysOn, byte? BacklightIndex, BrokerFlags Flags) ReadBiosSettingsState()
    {
        if (_hpBios is null) return (null, null, BrokerFlags.None);

        if (!_flagsLoaded)
        {
            _flagsLoaded = true;
            var flags = BrokerFlags.None;
            if (QueryUInt(_hpBios, "SELECT * FROM HP_BIOSPassword WHERE Name='Setup Password'", "IsSet", 0) == 1)
                flags |= BrokerFlags.SetupPasswordSet;
            if (QueryUInt(_hpBios, "SELECT * FROM HP_BIOSSetting WHERE Name='Fan Always On'", "IsReadOnly", 1) == 0)
                flags |= BrokerFlags.FanWritable;
            if (QueryUInt(_hpBios, "SELECT * FROM HP_BIOSSetting WHERE Name='Keyboard Backlight Timeout'", "IsReadOnly", 1) == 0)
                flags |= BrokerFlags.BacklightWritable;
            _flags = flags;
        }

        bool? fan = null;
        var fanVal = QueryProp(_hpBios, "SELECT * FROM HP_BIOSSetting WHERE Name='Fan Always On'", "CurrentValue")
                  ?? QueryProp(_hpBios, "SELECT * FROM HP_BIOSSetting WHERE Name='Fan Always On'", "Value");
        if (fanVal is not null)
        {
            if (fanVal.Contains("*Enable", StringComparison.OrdinalIgnoreCase) || string.Equals(fanVal, "Enable", StringComparison.OrdinalIgnoreCase))
                fan = true;
            else if (fanVal.Contains("*Disable", StringComparison.OrdinalIgnoreCase) || string.Equals(fanVal, "Disable", StringComparison.OrdinalIgnoreCase))
                fan = false;
        }

        var blVal = QueryProp(_hpBios, "SELECT * FROM HP_BIOSSetting WHERE Name='Keyboard Backlight Timeout'", "CurrentValue")
                 ?? QueryProp(_hpBios, "SELECT * FROM HP_BIOSSetting WHERE Name='Keyboard Backlight Timeout'", "Value");
        var blIdx = BrokerReply.FindBacklightIndex(blVal);

        return (fan, blIdx, _flags);
    }

    public List<BiosEntry> ReadAllBiosSettings()
    {
        var list = new List<BiosEntry>(180);
        if (_hpBios is null) return list;

        var bl = SysAllocString("WQL");
        var bq = SysAllocString("SELECT * FROM HP_BIOSSetting");
        void* en = null;
        try
        {
            if (((delegate* unmanaged[Stdcall]<void*, IntPtr, IntPtr, int, void*, void**, int>)VT(_hpBios)[20])(_hpBios, bl, bq, 0x30, null, &en) < 0 || en is null)
                return list;

            var fnNext = (delegate* unmanaged[Stdcall]<void*, int, uint, void**, uint*, int>)VT(en)[4];
            while (true)
            {
                void* obj = null;
                uint ret = 0;
                int hr = fnNext(en, -1, 1, &obj, &ret);
                if (hr < 0 || ret == 0 || obj is null) break;
                try
                {
                    var name = GetStr(obj, "Name");
                    if (string.IsNullOrWhiteSpace(name)) continue;

                    var path = GetStr(obj, "Path") ?? string.Empty;
                    var rawVal = GetStr(obj, "Value") ?? string.Empty;
                    var cur = GetStr(obj, "CurrentValue");

                    string[] options = [];
                    if (rawVal.Contains(','))
                    {
                        var parts = rawVal.Split(',', StringSplitOptions.RemoveEmptyEntries);
                        options = new string[parts.Length];
                        for (int i = 0; i < parts.Length; i++)
                        {
                            var p = parts[i];
                            if (p.StartsWith('*'))
                            {
                                p = p[1..];
                                if (string.IsNullOrEmpty(cur)) cur = p;
                            }
                            options[i] = p;
                        }
                    }

                    cur ??= rawVal;
                    var flags = BiosEntryFlags.None;
                    if (GetUInt(obj, "IsReadOnly", 0) != 0) flags |= BiosEntryFlags.ReadOnly;
                    if (GetUInt(obj, "RequiresPhysicalPresence", 0) != 0) flags |= BiosEntryFlags.RequiresPhysicalPresence;
                    if (GetUInt(obj, "SecurityLevel", 0) != 0) flags |= BiosEntryFlags.HighSecurity;
                    if (GetUInt(obj, "DisplayInUI", 1) == 0) flags |= BiosEntryFlags.HiddenInUi;

                    list.Add(new BiosEntry(name, path, cur, options, flags));
                }
                finally { Rel(obj); }
            }
        }
        finally { Rel(en); SysFreeString(bq); SysFreeString(bl); }
        return list;
    }

    private static string? GetStr(void* obj, string prop)
    {
        var v = Get(obj, prop);
        try { return v.Vt == 8 && v.P != IntPtr.Zero ? Marshal.PtrToStringBSTR(v.P) : null; }
        finally { VariantClear(&v); }
    }

    private static uint GetUInt(void* obj, string prop, uint fallback)
    {
        var v = Get(obj, prop);
        try { return v.Vt is 3 or 19 or 17 or 2 or 18 ? v.U : v.Vt == 11 ? (v.S != 0 ? 1u : 0u) : fallback; }
        finally { VariantClear(&v); }
    }

    /// <summary>
    /// Single-shot HPBIOS_BIOSSettingInterface.SetBIOSSetting call. Never retries on error
    /// (3 failed password attempts lock WMI auth until power cycle).
    /// </summary>
    public (bool Ok, uint Rc) SetBiosSetting(string name, string value, string password)
    {
        if (_hpBios is null) return (false, BrokerReply.TransportError);

        _settingIfacePath ??= QueryProp(_hpBios, "SELECT __RELPATH FROM HPBIOS_BIOSSettingInterface", "__RELPATH");
        if (string.IsNullOrEmpty(_settingIfacePath)) return (false, BrokerReply.TransportError);

        void* cls = null, sig = null, inP = null, outP = null;
        try
        {
            if (GetObj(_hpBios, "HPBIOS_BIOSSettingInterface", &cls) < 0 || cls is null) return (false, BrokerReply.TransportError);
            fixed (char* pm = "SetBIOSSetting")
                if (((delegate* unmanaged[Stdcall]<void*, char*, int, void**, void**, int>)VT(cls)[19])(cls, pm, 0, &sig, null) < 0 || sig is null)
                    return (false, BrokerReply.TransportError);
            if (Spawn(sig, &inP) < 0 || inP is null) return (false, BrokerReply.TransportError);

            // HP requires "<utf-16/>" prefix even when no password is set (per HPCMSL).
            PutBstr(inP, "Name", name);
            PutBstr(inP, "Value", value);
            PutBstr(inP, "Password", "<utf-16/>" + password);

            var bp = SysAllocString(_settingIfacePath);
            var bm = SysAllocString("SetBIOSSetting");
            int hr;
            try { hr = ((delegate* unmanaged[Stdcall]<void*, IntPtr, IntPtr, int, void*, void*, void**, void**, int>)VT(_hpBios)[24])(_hpBios, bp, bm, 0, null, inP, &outP, null); }
            finally { SysFreeString(bm); SysFreeString(bp); }
            if (hr < 0 || outP is null) return (false, BrokerReply.TransportError);

            var vRc = Get(outP, "Return");
            uint rc = vRc.Vt is 3 or 19 or 17 or 2 or 18 ? vRc.U : BrokerReply.TransportError;
            VariantClear(&vRc);

            return (rc == 0, rc);
        }
        finally { Rel(outP); Rel(inP); Rel(sig); Rel(cls); }
    }

    public static bool? GetStartupEnabled()
    {
        var t = OpenTask();
        if (t is null) return null;
        try { short en = 0; return ((delegate* unmanaged[Stdcall]<void*, short*, int>)VT(t)[10])(t, &en) >= 0 ? en != 0 : null; }
        finally { Rel(t); }
    }

    public static bool SetStartupEnabled(bool enabled)
    {
        var t = OpenTask();
        if (t is null) return false;
        try { return ((delegate* unmanaged[Stdcall]<void*, short, int>)VT(t)[11])(t, enabled ? (short)-1 : (short)0) >= 0; }
        finally { Rel(t); }
    }

    public static NamedPipeServerStream CreatePipe(string name)
    {
        var sid = WindowsIdentity.GetCurrent().User?.Value ?? throw new InvalidOperationException("no SID");
        var sddl = $"D:(A;;FA;;;SY)(A;;FA;;;BA)(A;;FA;;;{sid})S:(ML;;NW;;;ME)";
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, 1, out var sd, out _))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var sa = new SecAttr { Len = sizeof(SecAttr), Sd = sd };
            var h = CreateNamedPipeW($@"\\.\pipe\{name}", 3, 0, 1, 4096, 4096, 0, ref sa);
            if (h == IntPtr.Zero || h == new IntPtr(-1)) throw new Win32Exception(Marshal.GetLastWin32Error());
            return new NamedPipeServerStream(PipeDirection.InOut, false, false, new SafePipeHandle(h, true));
        }
        finally { LocalFree(sd); }
    }

    private (bool Ok, uint Rc, byte[]? Data) ExecBios(byte cmd, uint cmdType, byte[]? payload, string method)
    {
        if (_wmi is null || _intmPath is null) return (false, BrokerReply.TransportError, null);
        void* cIntm = null, cIn = null, sig = null, inP = null, inD = null, outP = null;
        try
        {
            if (GetObj(_wmi, "hpqBIntM", &cIntm) < 0 || cIntm is null) return (false, BrokerReply.TransportError, null);
            fixed (char* pm = method) if (((delegate* unmanaged[Stdcall]<void*, char*, int, void**, void**, int>)VT(cIntm)[19])(cIntm, pm, 0, &sig, null) < 0 || sig is null) return (false, BrokerReply.TransportError, null);
            if (Spawn(sig, &inP) < 0 || inP is null) return (false, BrokerReply.TransportError, null);
            if (GetObj(_wmi, "hpqBDataIn", &cIn) < 0 || cIn is null || Spawn(cIn, &inD) < 0 || inD is null) return (false, BrokerReply.TransportError, null);

            Put(inD, "Command", new Var { Vt = 3, U = cmd });
            Put(inD, "CommandType", new Var { Vt = 3, U = cmdType });
            Put(inD, "Size", new Var { Vt = 3, U = (uint)(payload?.Length ?? 0) });
            PutBytes(inD, "hpqBData", payload ?? []);
            PutBytes(inD, "Sign", Sign);
            Put(inD, "Active", new Var { Vt = 11, S = -1 });
            Put(inP, "InData", new Var { Vt = 13, P = (IntPtr)inD });

            var bp = SysAllocString(_intmPath); var bm = SysAllocString(method);
            int hr;
            try { hr = ((delegate* unmanaged[Stdcall]<void*, IntPtr, IntPtr, int, void*, void*, void**, void**, int>)VT(_wmi)[24])(_wmi, bp, bm, 0, null, inP, &outP, null); }
            finally { SysFreeString(bm); SysFreeString(bp); }
            if (hr < 0 || outP is null) return (false, BrokerReply.TransportError, null);

            var vOut = Get(outP, "OutData");
            if (vOut.Vt != 13 || vOut.P == IntPtr.Zero) { VariantClear(&vOut); return (false, BrokerReply.TransportError, null); }
            var outD = (void*)vOut.P;
            try
            {
                var vRc = Get(outD, "rwReturnCode");
                uint rc = vRc.Vt is 3 or 19 or 17 or 2 or 18 ? vRc.U : BrokerReply.TransportError;
                VariantClear(&vRc);
                return (rc == 0, rc, GetBytes(outD, "Data"));
            }
            finally { Rel(outD); }
        }
        finally { Rel(outP); Rel(inD); Rel(cIn); Rel(inP); Rel(sig); Rel(cIntm); }
    }

    private static void* ConnectWmi(string ns)
    {
        var clsid = ClsidWbem; var iid = IidWbem;
        if (CoCreateInstance(ref clsid, null, 1, ref iid, out void* loc) < 0 || loc is null) return null;
        var b = SysAllocString(ns);
        try
        {
            void* svc = null;
            if (((delegate* unmanaged[Stdcall]<void*, IntPtr, IntPtr, IntPtr, IntPtr, int, IntPtr, void*, void**, int>)VT(loc)[3])(loc, b, 0, 0, 0, 0, 0, null, &svc) < 0 || svc is null) return null;
            CoSetProxyBlanket(svc, 10, 0, 0, 3, 3, 0, 0);
            return svc;
        }
        finally { SysFreeString(b); Rel(loc); }
    }

    private static string? QueryProp(void* svc, string wql, string prop)
    {
        var v = QueryVar(svc, wql, prop);
        try { return v.Vt == 8 && v.P != IntPtr.Zero ? Marshal.PtrToStringBSTR(v.P) : null; }
        finally { VariantClear(&v); }
    }

    private static uint QueryUInt(void* svc, string wql, string prop, uint fallback)
    {
        var v = QueryVar(svc, wql, prop);
        try { return v.Vt is 3 or 19 or 17 or 2 or 18 ? v.U : v.Vt == 11 ? (v.S != 0 ? 1u : 0u) : fallback; }
        finally { VariantClear(&v); }
    }

    private static Var QueryVar(void* svc, string wql, string prop)
    {
        var bl = SysAllocString("WQL"); var bq = SysAllocString(wql);
        void* en = null;
        try
        {
            if (((delegate* unmanaged[Stdcall]<void*, IntPtr, IntPtr, int, void*, void**, int>)VT(svc)[20])(svc, bl, bq, 0x30, null, &en) < 0 || en is null) return default;
            void* obj = null; uint ret = 0;
            if (((delegate* unmanaged[Stdcall]<void*, int, uint, void**, uint*, int>)VT(en)[4])(en, -1, 1, &obj, &ret) < 0 || ret == 0 || obj is null) return default;
            try { return Get(obj, prop); }
            finally { Rel(obj); }
        }
        finally { Rel(en); SysFreeString(bq); SysFreeString(bl); }
    }

    private static void* OpenTask()
    {
        var clsid = ClsidTask; var iid = IidTask;
        if (CoCreateInstance(ref clsid, null, 1, ref iid, out void* svc) < 0 || svc is null) return null;
        void* folder = null;
        try
        {
            Var e = default;
            if (((delegate* unmanaged[Stdcall]<void*, Var*, Var*, Var*, Var*, int>)VT(svc)[10])(svc, &e, &e, &e, &e) < 0) return null;
            var bf = SysAllocString(@"\myFF");
            try { if (((delegate* unmanaged[Stdcall]<void*, IntPtr, void**, int>)VT(svc)[7])(svc, bf, &folder) < 0 || folder is null) return null; }
            finally { SysFreeString(bf); }
            var bt = SysAllocString("myFF Broker");
            try { void* t = null; return ((delegate* unmanaged[Stdcall]<void*, IntPtr, void**, int>)VT(folder)[13])(folder, bt, &t) >= 0 ? t : null; }
            finally { SysFreeString(bt); }
        }
        finally { Rel(folder); Rel(svc); }
    }

    private static int GetObj(void* svc, string p, void** o) { var b = SysAllocString(p); try { return ((delegate* unmanaged[Stdcall]<void*, IntPtr, int, void*, void**, void**, int>)VT(svc)[6])(svc, b, 0, null, o, null); } finally { SysFreeString(b); } }
    private static int Spawn(void* c, void** i) => ((delegate* unmanaged[Stdcall]<void*, int, void**, int>)VT(c)[15])(c, 0, i);
    private static void Put(void* o, string n, Var v) { fixed (char* p = n) ((delegate* unmanaged[Stdcall]<void*, char*, int, Var*, int, int>)VT(o)[5])(o, p, 0, &v, 0); }
    private static void PutBstr(void* o, string n, string s) { var b = SysAllocString(s); try { Put(o, n, new Var { Vt = 8, P = b }); } finally { SysFreeString(b); } }
    private static Var Get(void* o, string n) { Var v = default; fixed (char* p = n) ((delegate* unmanaged[Stdcall]<void*, char*, int, Var*, int*, int*, int>)VT(o)[4])(o, p, 0, &v, null, null); return v; }
    private static void PutBytes(void* o, string n, byte[] b)
    {
        var psa = SafeArrayCreateVector(17, 0, (uint)b.Length);
        if (psa == IntPtr.Zero) return;
        if (b.Length > 0 && SafeArrayAccessData(psa, out byte* d) == 0) { fixed (byte* s = b) Buffer.MemoryCopy(s, d, b.Length, b.Length); SafeArrayUnaccessData(psa); }
        var v = new Var { Vt = 0x2011, P = psa }; Put(o, n, v); VariantClear(&v);
    }
    private static byte[]? GetBytes(void* o, string n)
    {
        var v = Get(o, n);
        try
        {
            if (v.Vt != 0x2011 || v.P == IntPtr.Zero || SafeArrayGetLBound(v.P, 1, out int lo) < 0 || SafeArrayGetUBound(v.P, 1, out int hi) < 0) return null;
            int len = hi - lo + 1;
            var res = new byte[Math.Max(0, len)];
            if (len > 0 && SafeArrayAccessData(v.P, out byte* d) == 0) { fixed (byte* dst = res) Buffer.MemoryCopy(d, dst, len, len); SafeArrayUnaccessData(v.P); }
            return res;
        }
        finally { VariantClear(&v); }
    }

    private static void** VT(void* p) => *(void***)p;
    private static void Rel(void* p) { if (p is not null) ((delegate* unmanaged[Stdcall]<void*, uint>)VT(p)[2])(p); }
    public void Dispose() { Rel(_hpBios); _hpBios = null; Rel(_wmi); _wmi = null; }

    [StructLayout(LayoutKind.Explicit, Size = 24)] private struct Var { [FieldOffset(0)] public ushort Vt; [FieldOffset(8)] public short S; [FieldOffset(8)] public uint U; [FieldOffset(8)] public IntPtr P; }
    [StructLayout(LayoutKind.Sequential)] private struct SecAttr { public int Len; public IntPtr Sd; [MarshalAs(UnmanagedType.Bool)] public bool Inherit; }

    [DllImport("ole32.dll")] private static extern int CoCreateInstance(ref Guid c, void* o, uint ctx, ref Guid i, out void* p);
    [DllImport("ole32.dll")] private static extern int CoSetProxyBlanket(void* p, uint a, uint z, IntPtr sp, uint al, uint il, IntPtr ai, uint cap);
    [DllImport("oleaut32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SysAllocString(string s);
    [DllImport("oleaut32.dll")] private static extern void SysFreeString(IntPtr b);
    [DllImport("oleaut32.dll")] private static extern int VariantClear(Var* v);
    [DllImport("oleaut32.dll")] private static extern IntPtr SafeArrayCreateVector(ushort vt, int lb, uint n);
    [DllImport("oleaut32.dll")] private static extern int SafeArrayAccessData(IntPtr psa, out byte* d);
    [DllImport("oleaut32.dll")] private static extern int SafeArrayUnaccessData(IntPtr psa);
    [DllImport("oleaut32.dll")] private static extern int SafeArrayGetLBound(IntPtr psa, uint dim, out int lb);
    [DllImport("oleaut32.dll")] private static extern int SafeArrayGetUBound(IntPtr psa, uint dim, out int ub);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string s, uint rev, out IntPtr sd, out uint sz);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern IntPtr CreateNamedPipeW(string n, uint om, uint pm, uint mi, int ob, int ib, int to, ref SecAttr sa);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr LocalFree(IntPtr h);
}
