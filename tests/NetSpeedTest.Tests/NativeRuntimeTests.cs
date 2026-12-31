using System.IO;
using System.Security.Cryptography;
using NetSpeedTest.Services;
using NetSpeedTest.Storage;
using NetSpeedTest.Tests.Support;
using Xunit;

namespace NetSpeedTest.Tests;

public sealed class NativeRuntimeTests
{
    private static NativeAsset Asset(string name, byte[] bytes) =>
        new(name, Convert.ToHexString(SHA256.HashData(bytes)), () => new MemoryStream(bytes));

    private static string Prepare(string root, params NativeAsset[] assets) =>
        NativeRuntime.Prepare(assets, [root], new LogFile("startup.log"));

    [Fact]
    public void Folder_build_has_no_embedded_native_payload_and_leaves_startup_untouched()
    {
        NativeRuntime.Initialize(new LogFile("unexpected.log", () => throw new InvalidOperationException()));
        Assert.DoesNotContain(typeof(Program).Assembly.GetManifestResourceNames(), n => n.StartsWith("NetSpeedTest.Native."));
    }

    [Fact]
    public void Warm_start_verifies_bytes_without_rewriting_or_reading_the_payload_again()
    {
        using var temp = TestPaths.CreateTempDirectory();
        var root = Path.Combine(temp.Path, "缓存 目录");
        var asset = Asset("test.dll", [1, 2, 3]);
        var path = Prepare(root, asset);
        var file = Path.Combine(path, asset.Name);
        var lastWrite = File.GetLastWriteTimeUtc(file);
        var cached = asset with { Open = () => throw new InvalidOperationException("already cached") };

        Assert.Equal(path, Prepare(root, cached));
        Assert.Equal(lastWrite, File.GetLastWriteTimeUtc(file));
        Assert.True(new DirectoryInfo(path).GetAccessControl().AreAccessRulesProtected);
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(file));
    }

    [Fact]
    public void Corrupt_or_missing_files_are_repaired_and_updates_have_separate_directories()
    {
        using var temp = TestPaths.CreateTempDirectory();
        var root = Path.Combine(temp.Path, "cache");
        var a = Asset("one.dll", [1, 2]);
        var b = Asset("two.dll", [3, 4]);
        var first = Prepare(root, a, b);
        File.WriteAllBytes(Path.Combine(first, a.Name), [9, 9]);
        File.Delete(Path.Combine(first, b.Name));
        Assert.Equal(first, Prepare(root, b, a));
        var second = Prepare(root, Asset("one.dll", [4, 5]), b);

        Assert.NotEqual(first, second);
        Assert.Equal(new byte[] { 1, 2 }, File.ReadAllBytes(Path.Combine(first, a.Name)));
        Assert.Equal(new byte[] { 3, 4 }, File.ReadAllBytes(Path.Combine(first, b.Name)));
        Assert.Equal(new byte[] { 4, 5 }, File.ReadAllBytes(Path.Combine(second, a.Name)));
        Assert.Empty(Directory.EnumerateFiles(root, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public void Blocked_primary_uses_next_location_and_keeps_diagnostics()
    {
        using var temp = TestPaths.CreateTempDirectory();
        var blocked = Path.Combine(temp.Path, "blocked");
        File.WriteAllText(blocked, "do not replace");
        var other = Path.Combine(temp.Path, "other");
        var log = new LogFile("startup.log", () => temp.Path);
        var path = NativeRuntime.Prepare([Asset("a.dll", [42])], [blocked, other], log);

        Assert.Equal(other, Path.GetDirectoryName(path));
        Assert.Contains(blocked, File.ReadAllText(Path.Combine(temp.Path, "startup.log")));
        Assert.Equal("do not replace", File.ReadAllText(blocked));
    }

    [Fact]
    public void Preexisting_unprotected_cache_is_left_alone()
    {
        using var temp = TestPaths.CreateTempDirectory();
        var untrusted = Directory.CreateDirectory(Path.Combine(temp.Path, "public"));
        var other = Path.Combine(temp.Path, "private");
        var path = NativeRuntime.Prepare([Asset("one.dll", [1])], [untrusted.FullName, other], new LogFile("startup.log"));

        Assert.Equal(other, Path.GetDirectoryName(path));
        Assert.Empty(untrusted.EnumerateFileSystemInfos());
    }

    [Theory]
    [InlineData(@"..\outside.dll")]
    [InlineData("wrong.exe")]
    [InlineData("data:stream.dll")]
    public void Payload_must_be_a_plain_dll_name(string name)
    {
        using var temp = TestPaths.CreateTempDirectory();
        Assert.Throws<InvalidDataException>(() => Prepare(Path.Combine(temp.Path, "cache"), Asset(name, [1])));
        Assert.Empty(Directory.EnumerateFileSystemEntries(temp.Path));
    }

    [Fact]
    public void Ambiguous_or_invalid_manifest_is_rejected_before_creating_the_cache()
    {
        using var temp = TestPaths.CreateTempDirectory();
        var root = Path.Combine(temp.Path, "cache");
        var original = Asset("one.dll", [1]);
        Assert.Throws<InvalidDataException>(() => Prepare(root, original, Asset("ONE.dll", [2])));
        Assert.Throws<InvalidDataException>(() => Prepare(root, original with { Sha256 = "bad" }));
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public void Invalid_native_image_reports_the_library_name_before_desktop_start()
    {
        using var temp = TestPaths.CreateTempDirectory();
        var log = new LogFile("startup.log", () => temp.Path);
        var errors = new List<string>();
        var code = Program.Run(() =>
        {
            NativeRuntime.Prepare([Asset("invalid.dll", [1, 2, 3])], [Path.Combine(temp.Path, "cache")], log, load: true);
            return 0;
        }, errors.Add, log);

        Assert.Equal(1, code);
        Assert.Contains("invalid.dll", Assert.Single(errors));
        Assert.Contains("invalid.dll", File.ReadAllText(Path.Combine(temp.Path, "startup.log")));
    }

    [Fact]
    public void Locked_corrupt_cache_can_fall_back_without_replacing_a_file_in_use()
    {
        using var temp = TestPaths.CreateTempDirectory();
        var root = Path.Combine(temp.Path, "cache");
        var asset = Asset("one.dll", [1, 2]);
        var file = Path.Combine(Prepare(root, asset), asset.Name);
        File.WriteAllBytes(file, [9]);
        using var locked = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        var other = Path.Combine(temp.Path, "other");

        var dir = NativeRuntime.Prepare([asset], [root, other], new LogFile("startup.log"));

        Assert.Equal(other, Path.GetDirectoryName(dir));
        Assert.Equal(9, locked.ReadByte());
        Assert.Equal(new byte[] { 1, 2 }, File.ReadAllBytes(Path.Combine(dir, asset.Name)));
        Assert.Empty(Directory.EnumerateFiles(root, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public void No_writable_directory_reaches_the_guarded_entry_before_WPF()
    {
        using var temp = TestPaths.CreateTempDirectory();
        var log = new LogFile("startup.log", () => temp.Path);
        var bad = Path.Combine(temp.Path, "invalid");
        File.WriteAllText(bad, "file");
        var errors = new List<string>();
        var code = Program.Run(() =>
        {
            NativeRuntime.Prepare([Asset("a.dll", [42])], [bad], log);
            return 0;
        }, errors.Add, log);

        Assert.Equal(1, code);
        var error = Assert.Single(errors);
        Assert.Contains("运行库", error);
        Assert.Contains(Path.Combine(temp.Path, "startup.log"), error);
        Assert.Contains(bad, File.ReadAllText(Path.Combine(temp.Path, "startup.log")));
    }

    [Fact]
    public void Invalid_resource_never_replaces_a_file_or_leaves_temporary_data()
    {
        using var temp = TestPaths.CreateTempDirectory();
        var root = Path.Combine(temp.Path, "cache");
        var real = Asset("one.dll", [1, 2]);
        var dir = Prepare(root, real);
        var path = Path.Combine(dir, real.Name);
        File.WriteAllBytes(path, [7, 8]);
        var broken = real with { Open = () => new MemoryStream([8, 7]) };
        Assert.ThrowsAny<IOException>(() => Prepare(root, broken));
        Assert.Equal(new byte[] { 7, 8 }, File.ReadAllBytes(path));
        Assert.Single(Directory.GetFileSystemEntries(dir));
    }

    [Fact]
    public async Task A_second_instance_waits_for_the_first_to_publish_instead_of_replacing_its_file()
    {
        using var temp = TestPaths.CreateTempDirectory();
        var root = Path.Combine(temp.Path, "cache");
        using var firstReading = new ManualResetEventSlim();
        using var secondStarted = new ManualResetEventSlim();
        using var duplicateRead = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var reads = 0;
        var source = Asset("test.dll", [1, 2, 3]);
        var asset = source with
        {
            Open = () =>
            {
                if (Interlocked.Increment(ref reads) == 1)
                {
                    firstReading.Set();
                    if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
                }
                else duplicateRead.Set();
                return source.Open();
            }
        };

        var first = Task.Run(() => Prepare(root, asset));
        Assert.True(firstReading.Wait(TimeSpan.FromSeconds(5)));
        var second = Task.Run(() =>
        {
            secondStarted.Set();
            return Prepare(root, asset);
        });
        try
        {
            Assert.True(secondStarted.Wait(TimeSpan.FromSeconds(5)));
            duplicateRead.Wait(TimeSpan.FromMilliseconds(500));
        }
        finally { release.Set(); }

        var paths = await Task.WhenAll(first, second);
        Assert.Equal(paths[0], paths[1]);
        Assert.Equal(1, reads);
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(Assert.Single(Directory.GetFiles(paths[0]))));
    }

    [Fact]
    public async Task Simultaneous_cold_starts_publish_only_verified_files()
    {
        using var temp = TestPaths.CreateTempDirectory();
        var root = Path.Combine(temp.Path, "cache");
        var bytes = new byte[128 * 1024];
        new Random(101).NextBytes(bytes);
        var asset = Asset("native.dll", bytes);
        var tasks = Enumerable.Range(0, 8).Select(_ => Task.Run(() => Prepare(root, asset))).ToArray();
        var dirs = await Task.WhenAll(tasks);
        var dir = Assert.Single(dirs.Distinct());
        var path = Assert.Single(Directory.GetFiles(dir));
        Assert.Equal(asset.Name, Path.GetFileName(path));
        Assert.Equal(bytes, File.ReadAllBytes(path));
    }
}
