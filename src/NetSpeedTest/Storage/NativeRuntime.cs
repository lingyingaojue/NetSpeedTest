using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using NetSpeedTest.Services;

namespace NetSpeedTest.Storage;

internal sealed record NativeAsset(string Name, string Sha256, Func<Stream> Open);

/// <summary>在 WPF 和 SQLite 首次调用原生代码前，准备单文件版内嵌的 win-x64 运行库。</summary>
internal static class NativeRuntime
{
    private const string Prefix = "NetSpeedTest.Native.";

    internal static void Initialize(LogFile log)
    {
        var assembly = typeof(NativeRuntime).Assembly;
        var assets = assembly.GetManifestResourceNames()
            .Where(n => n.StartsWith(Prefix, StringComparison.Ordinal))
            .Select(n =>
            {
                var parts = n[Prefix.Length..].Split('.', 2);
                if (parts.Length != 2) throw new InvalidDataException("内嵌运行库名称无效。");
                return new NativeAsset(parts[1], parts[0], () => assembly.GetManifestResourceStream(n)
                    ?? throw new InvalidDataException($"缺少内嵌运行库 {parts[1]}。"));
            }).ToArray();

        if (assets.Length == 0)
        {
#if EMBED_NATIVE_RUNTIME
            throw new InvalidDataException("单文件版缺少内嵌运行库。");
#else
            return; // 文件夹版本沿用 SDK 的加载路径。
#endif
        }

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var directory = Prepare(assets,
            [Path.Combine(local, "NetSpeedTest.Runtime"), Path.Combine(AppContext.BaseDirectory, ".NetSpeedTest.Runtime")],
            log, load: true);
        log.Write($"Native runtime ready: {assets.Length} files in {directory}");
    }

    internal static string Prepare(NativeAsset[] assets, string[] roots, LogFile log, bool load = false)
    {
        var ordered = assets.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var asset in ordered)
        {
            if (asset.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                !asset.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || !names.Add(asset.Name) ||
                asset.Sha256.Length != 64 || !asset.Sha256.All(char.IsAsciiHexDigit))
                throw new InvalidDataException("内嵌运行库文件名或校验值无效。");
        }

        var manifest = string.Join('\n', ordered.Select(a => $"{a.Name}:{a.Sha256}"));
        var version = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(manifest)));
        Exception? lastError = null;
        foreach (var root in roots)
        {
            if (!Path.IsPathFullyQualified(root)) continue;
            var directory = Path.Combine(root, version);
            try
            {
                PrepareCache(root, directory, ordered, load);
                return directory;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or Win32Exception or NotSupportedException)
            {
                lastError = ex;
                log.Write($"Native runtime failed in {directory}: {ex}");
            }
        }
        var message = lastError is Win32Exception
            ? "运行库加载失败，请检查程序完整性和系统兼容性。"
            : "无法准备运行库，请检查本地应用数据目录或程序目录的写入权限及磁盘空间。";
        throw new IOException(message, lastError);
    }

    private static void PrepareCache(string root, string directory, NativeAsset[] ordered, bool load)
    {
        // 同一缓存可能被多个桌面会话使用。原子重命名期间 Windows 也可能拒绝其他实例的只读打开。
        var key = Path.GetFullPath(directory).ToUpperInvariant();
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        using var gate = new Mutex(false, @"Global\NetSpeedTest.Runtime." + id);
        try
        {
            if (!gate.WaitOne(TimeSpan.FromSeconds(15)))
                throw new IOException("等待其他实例准备运行库超时。");
        }
        catch (AbandonedMutexException)
        {
            // 已取得所有权。上个实例可能在写入中途退出，仍须逐个验证文件。
        }

        var verified = new List<FileStream>();
        try
        {
            EnsurePrivateDirectory(root);
            EnsurePrivateDirectory(directory);
            foreach (var asset in ordered)
                verified.Add(PrepareFile(Path.Combine(directory, asset.Name), asset));

            // 所有文件校验成功后才加载；持有只读句柄，禁止在校验与加载之间改写或删除。
            if (load)
                foreach (var file in verified) Load(file.Name);
        }
        finally
        {
            foreach (var file in verified) file.Dispose();
            gate.ReleaseMutex();
        }
    }

    private static void EnsurePrivateDirectory(string path)
    {
        // 提权运行时仅允许管理员和 SYSTEM 写入。拒绝预先放置的共享目录或链接，不修改其权限。
        using var identity = WindowsIdentity.GetCurrent();
        var admin = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var owner = new WindowsPrincipal(identity).IsInRole(admin) ? admin : identity.User!;
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var dir = new DirectoryInfo(path);
        if (!dir.Exists)
        {
            if (File.Exists(path)) throw new IOException($"运行库目录已被同名文件占用：{path}");
            var security = new DirectorySecurity();
            security.SetOwner(owner);
            security.SetAccessRuleProtection(true, false);
            foreach (var sid in new[] { owner, system })
                security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            dir.Create(security);
            dir.Refresh();
        }

        if ((dir.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"运行库目录不能是链接：{path}");
        var acl = dir.GetAccessControl();
        var allowed = acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
            .Where(r => r.AccessControlType == AccessControlType.Allow).Select(r => r.IdentityReference).ToArray();
        if (!acl.AreAccessRulesProtected || !owner.Equals(acl.GetOwner(typeof(SecurityIdentifier))) ||
            !allowed.Contains(owner) || allowed.Any(sid => !sid.Equals(owner) && !sid.Equals(system)))
            throw new UnauthorizedAccessException($"运行库目录权限不安全：{path}");
    }

    private static FileStream PrepareFile(string path, NativeAsset asset)
    {
        if (OpenVerified(path, asset) is { } existing) return existing;
        var staging = Path.Combine(Path.GetDirectoryName(path)!, $"{Guid.NewGuid():N}.tmp");
        try
        {
            using (var output = new FileStream(staging, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            using (var input = asset.Open())
            {
                input.CopyTo(output);
                output.Position = 0;
                if (!Matches(output, asset)) throw new IOException($"内嵌运行库校验失败：{asset.Name}");
            }

            File.Move(staging, path, overwrite: true);
            return OpenVerified(path, asset) ?? throw new IOException($"运行库校验失败：{asset.Name}");
        }
        finally { File.Delete(staging); }
    }

    private static FileStream? OpenVerified(string path, NativeAsset asset)
    {
        if (!File.Exists(path)) return null;
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"运行库文件不能是链接：{path}");
        var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (Matches(stream, asset)) return stream;
        }
        catch { stream.Dispose(); throw; }
        stream.Dispose();
        return null;
    }

    private static bool Matches(Stream stream, NativeAsset asset) =>
        Convert.ToHexString(SHA256.HashData(stream)).Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase);

    private static void Load(string path)
    {
        // 按名称排序使 D3DCompiler 先于 wpfgfx 加载。其他依赖仅从系统目录解析，句柄保留至进程退出。
        const uint LoadLibrarySearchSystem32 = 0x800;
        if (LoadLibraryExW(path, IntPtr.Zero, LoadLibrarySearchSystem32) == IntPtr.Zero)
        {
            var error = new Win32Exception(Marshal.GetLastWin32Error());
            throw new Win32Exception(error.NativeErrorCode, $"加载运行库 {Path.GetFileName(path)} 失败：{error.Message}");
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr LoadLibraryExW(string fileName, IntPtr file, uint flags);
}
