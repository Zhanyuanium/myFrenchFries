using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace MyFF.Broker;

/// <summary>
/// Creates the broker pipe with an explicit security descriptor.
/// The default descriptor of an elevated process carries a High mandatory label, which blocks
/// a medium-integrity client with "access denied" before a single byte is exchanged. The SACL below
/// relabels the object as Medium so the unelevated UI may write to it, while the DACL still limits
/// access to SYSTEM, Administrators and the owning user.
/// </summary>
internal static class PrivilegedPipe
{
    private const uint PipeAccessDuplex = 0x00000003;
    private const uint PipeTypeByte = 0x00000000;
    private const uint PipeReadModeByte = 0x00000000;
    private const uint PipeWait = 0x00000000;
    private const int BufferSize = 64 * 1024;
    private const uint SddlRevision1 = 1;

    private static readonly IntPtr InvalidHandle = new(-1);

    public static NamedPipeServerStream Create(string pipeName)
    {
        var userSid = WindowsIdentity.GetCurrent().User
                      ?? throw new InvalidOperationException("no user SID");

        // FA = FILE_ALL_ACCESS, ML/NW/ME = mandatory label Medium with no-write-up.
        var sddl = $"D:(A;;FA;;;SY)(A;;FA;;;BA)(A;;FA;;;{userSid.Value})S:(ML;;NW;;;ME)";

        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, SddlRevision1, out var descriptor, out _))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "ConvertStringSecurityDescriptor failed");

        try
        {
            var attributes = new SecurityAttributes
            {
                Length = Marshal.SizeOf<SecurityAttributes>(),
                SecurityDescriptor = descriptor,
                InheritHandle = false,
            };

            var handle = CreateNamedPipeW(
                $@"\\.\pipe\{pipeName}",
                PipeAccessDuplex,
                PipeTypeByte | PipeReadModeByte | PipeWait,
                1,
                BufferSize,
                BufferSize,
                0,
                ref attributes);

            if (handle == InvalidHandle || handle == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateNamedPipe failed");

            return new NamedPipeServerStream(
                PipeDirection.InOut,
                isAsync: false,
                isConnected: false,
                new SafePipeHandle(handle, ownsHandle: true));
        }
        finally
        {
            LocalFree(descriptor);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public IntPtr SecurityDescriptor;
        [MarshalAs(UnmanagedType.Bool)] public bool InheritHandle;
    }

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(
        string stringSecurityDescriptor, uint stringSdRevision, out IntPtr securityDescriptor, out uint size);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateNamedPipeW(
        string name, uint openMode, uint pipeMode, uint maxInstances,
        int outBufferSize, int inBufferSize, int defaultTimeout, ref SecurityAttributes securityAttributes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr handle);
}
