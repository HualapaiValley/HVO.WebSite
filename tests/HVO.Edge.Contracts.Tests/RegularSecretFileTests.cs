using System.Runtime.InteropServices;

namespace HVO.Edge.Contracts.Tests;

[TestClass]
public sealed class RegularSecretFileTests
{
    [TestMethod]
    public void OpenReadReadsRegularFile()
    {
        var directory = Directory.CreateTempSubdirectory("regular-secret-file-");
        try
        {
            var path = Path.Combine(directory.FullName, "secret");
            File.WriteAllText(path, "fixture-secret");
            using var reader = new StreamReader(RegularSecretFile.OpenRead(path));
            Assert.AreEqual("fixture-secret", reader.ReadToEnd());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [TestMethod]
    public void OpenReadFollowsFinalSymlinkOnlyWhenExplicitlyAllowed()
    {
        if (!OperatingSystem.IsLinux()) return;

        var directory = Directory.CreateTempSubdirectory("regular-secret-link-");
        try
        {
            var target = Path.Combine(directory.FullName, "secret");
            var link = Path.Combine(directory.FullName, "link");
            File.WriteAllText(target, "fixture-secret");
            File.CreateSymbolicLink(link, target);

            Assert.ThrowsExactly<IOException>(() => RegularSecretFile.OpenRead(link, allowSymbolicLinks: false).Dispose());
            using var reader = new StreamReader(RegularSecretFile.OpenRead(link, allowSymbolicLinks: true));
            Assert.AreEqual("fixture-secret", reader.ReadToEnd());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [TestMethod]
    public async Task OpenReadRejectsFifoWithoutBlocking()
    {
        if (!OperatingSystem.IsLinux()) return;

        var directory = Directory.CreateTempSubdirectory("regular-secret-fifo-");
        try
        {
            var path = Path.Combine(directory.FullName, "fifo");
            Assert.AreEqual(0, MakeFifo(path, 0x180));
            await Assert.ThrowsExactlyAsync<IOException>(() =>
                Task.Run(() => RegularSecretFile.OpenRead(path).Dispose()).WaitAsync(TimeSpan.FromSeconds(5)));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [DllImport("libc", EntryPoint = "mkfifo")]
    private static extern int MakeFifo([MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint mode);
}
