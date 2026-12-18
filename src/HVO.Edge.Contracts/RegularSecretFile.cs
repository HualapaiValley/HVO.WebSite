using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace HVO.Edge.Contracts;

/// <summary>Opens a secret only after checking that its underlying file is regular.</summary>
public static class RegularSecretFile
{
    public static FileStream OpenRead(string path, bool allowSymbolicLinks = false)
    {
        if (OperatingSystem.IsLinux())
        {
            // O_PATH pins the inode without opening it for I/O. A FIFO or device
            // therefore cannot block startup or be opened for reading.
            const int openPath = 0x200000;
            const int closeOnExec = 0x80000;
            const int atEmptyPath = 0x1000;
            const uint statType = 0x0001;
            const ushort fileTypeMask = 0xf000;
            const ushort regularFile = 0x8000;

            // Linux UAPI fcntl flags differ between the ARM and x86 ABIs.
            var noFollow = RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.Arm64 or Architecture.Arm => 0x8000,
                Architecture.X64 or Architecture.X86 => 0x20000,
                _ => throw new PlatformNotSupportedException()
            };

            // SafeFileHandle on Unix considers fd 0 valid.
            using var handle = new SafeFileHandle(Open(path, openPath | closeOnExec | (allowSymbolicLinks ? 0 : noFollow)), ownsHandle: true);
            if (handle.IsInvalid || Statx(handle, "", atEmptyPath, statType, out var status) != 0
                || (status.Mask & statType) == 0 || (status.Mode & fileTypeMask) != regularFile)
                throw new IOException();

            return File.OpenRead("/proc/self/fd/" + handle.DangerousGetHandle());
        }

        if (OperatingSystem.IsWindows())
        {
            var disallowedAttributes = FileAttributes.Directory | FileAttributes.Device;
            if (!allowSymbolicLinks)
                disallowedAttributes |= FileAttributes.ReparsePoint;
            if (path.StartsWith(@"\\.\", StringComparison.Ordinal)
                || (File.GetAttributes(path) & disallowedAttributes) != 0)
                throw new IOException();

            var stream = File.OpenRead(path);
            if (stream.CanSeek)
                return stream;

            stream.Dispose();
            throw new IOException();
        }

        throw new PlatformNotSupportedException();
    }

    // Linux statx has a fixed layout on both x64 and ARM64.
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct LinuxFileStatus
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(28)] public ushort Mode;
    }

    [DllImport("libc", EntryPoint = "open")]
    private static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport("libc", EntryPoint = "statx")]
    private static extern int Statx(SafeFileHandle descriptor, [MarshalAs(UnmanagedType.LPUTF8Str)] string path,
        int flags, uint mask, out LinuxFileStatus result);
}
