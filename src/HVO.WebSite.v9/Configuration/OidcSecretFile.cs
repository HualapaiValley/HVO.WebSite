using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace HVO.WebSite.v9.Configuration;

internal static class OidcSecretFile
{
    private const string InvalidFile = "Oidc:ClientSecretFile must refer to a readable, non-empty regular file.";

    public static string Read(string path)
    {
        string secret;
        try
        {
            using var stream = OpenRegularFile(Path.GetFullPath(path));
            using var reader = new StreamReader(stream);
            secret = reader.ReadToEnd().Trim();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or EntryPointNotFoundException)
        {
            // I/O exceptions can expose configuration values through paths or inner exceptions.
            throw new InvalidOperationException(InvalidFile);
        }

        return secret.Length > 0 ? secret : throw new InvalidOperationException(InvalidFile);
    }

    private static FileStream OpenRegularFile(string path)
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

            // SafeFileHandle on Unix considers fd 0 valid.
            using var handle = new SafeFileHandle(Open(path, openPath | closeOnExec), ownsHandle: true);
            if (handle.IsInvalid || Statx(handle, "", atEmptyPath, statType, out var status) != 0
                || (status.Mask & statType) == 0 || (status.Mode & fileTypeMask) != regularFile)
                throw new IOException();

            return File.OpenRead("/proc/self/fd/" + handle.DangerousGetHandle());
        }

        if (OperatingSystem.IsWindows())
        {
            if (path.StartsWith(@"\\.\", StringComparison.Ordinal)
                || (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.Device)) != 0)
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
