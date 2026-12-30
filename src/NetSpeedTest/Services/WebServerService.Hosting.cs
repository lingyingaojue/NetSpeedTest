using System.Diagnostics;
using System.IO;
using System.Collections.ObjectModel;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;
using NetSpeedTest.Helpers;
using NetSpeedTest.Models;
using NetSpeedTest.Models.Web;
using NetSpeedTest.Services.Contracts;
using NetSpeedTest.Services.Web;
using NetSpeedTest.Storage;

namespace NetSpeedTest.Services;

public partial class WebServerService
{
    private IEnumerable<int> GetPortCandidates()
    {
        var seen = new HashSet<int>();
        if (PortMode == WebServerPortMode.Custom)
        {
            if (PortHelper.IsValidPort(CustomPort)) yield return CustomPort;
            yield break;
        }

        var preferred = PortHelper.IsValidPort(CurrentPort) ? CurrentPort : PortHelper.DefaultPort;
        foreach (var port in PortHelper.GetCandidates(preferred))
        {
            if (seen.Add(port)) yield return port;
        }
    }

    private bool TryStartAtPort(int port, out Exception? error)
    {
        error = null;
        try
        {
            _bindings = BuildAdapterBindings(port);
            _bindingsBuiltAtUtc = DateTime.UtcNow;

            // 在部分 Windows 环境中 HTTP.sys 无法初始化，端口避让无法解决该错误。
            if (!HttpListener.IsSupported || UseKestrel)
            {
                StartKestrel(port);
                _enabled = true;
                return true;
            }

            var loopback = StartListener($"http://127.0.0.1:{port}/", $"http://localhost:{port}/");
            if (loopback == null)
            {
                error = new InvalidOperationException($"无法监听 127.0.0.1:{port}");
                return false;
            }

            _listeners.Add(loopback);

            if (_allowLanAccess)
                StartLanListeners(port);

            _enabled = true;
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            foreach (var listener in _listeners.ToArray())
            {
                var current = listener;
                _ = Task.Run(() => ListenLoopAsync(current, ct));
            }

            return true;
        }
        catch (Exception ex)
        {
            error = ex;
            CleanupListeners();
            _enabled = false;
            _lanReady = false;
            return false;
        }
    }
    public void Stop()
    {
        lock (_gate)
        {
            try { _cts?.Cancel(); } catch { }
            CleanupListeners();
            _enabled = false;
            _lanReady = false;
            LastError = "";
            Logger.Log("Web server stopped");
        }
        StateChanged?.Invoke();
    }

    private void CleanupListeners()
    {
        foreach (var l in _listeners)
        {
            try { l.Stop(); } catch { }
            try { l.Close(); } catch { }
        }
        _listeners.Clear();
        _cts?.Dispose();
        _cts = null;
        StopKestrel();
    }

    private void StartLanListeners(int port)
    {
        if (_bindings.Count == 0)
        {
            _lanError = LocalizationService.Get("WebServer_NoBindings");
            return;
        }
        _usingWildcardListener = false;

        try
        {
            EnsureUrlAcl(port);
        }
        catch (Exception ex)
        {
            _lanError = ex.Message;
            Logger.Log($"URL ACL setup failed: {ex.Message}");
        }

        ConfigureFirewall(port);

        // 优先通配符监听：网卡/网段变化后无需重设 ACL
        var wildcard = StartListener($"http://+:{port}/");
        if (wildcard != null)
        {
            _listeners.Add(wildcard);
            _usingWildcardListener = true;
            _lanReady = true;
            _aclReady = true;
            _lanError = "";
            return;
        }

        // 回退：逐网卡监听其本机 IP
        var lanCount = 0;
        foreach (var binding in _bindings)
        {
            var listener = StartListener($"http://{binding.IPAddress}:{port}/");
            if (listener == null) continue;
            _listeners.Add(listener);
            lanCount++;
        }
        _lanReady = lanCount > 0;
        _aclReady = _lanReady;
        if (!_lanReady && string.IsNullOrWhiteSpace(_lanError))
            _lanError = LocalizationService.Get("WebServer_LanNeedAdmin");
    }

    private void ConfigureFirewall(int port)
    {
        try
        {
            // BUG-FW-006：就绪状态必须反映真实探测结果，不再无条件置 true。
            _firewallReady = EnsureFirewallRule(port);
            if (!_firewallReady && string.IsNullOrWhiteSpace(_lanError))
                _lanError = LocalizationService.Get("WebServer_LanNeedAdmin");
        }
        catch (Exception ex)
        {
            _firewallReady = false;
            if (string.IsNullOrWhiteSpace(_lanError)) _lanError = ex.Message;
            Logger.Log($"Firewall rule setup failed: {ex.Message}");
        }
    }

    private HttpListener? StartListener(params string[] prefixes)
    {
        var listener = new HttpListener();
        try
        {
            foreach (var prefix in prefixes) listener.Prefixes.Add(prefix);
            listener.Start();
            return listener;
        }
        catch (Exception ex)
        {
            Logger.Log($"Listener start failed for {string.Join(", ", prefixes)}: {ex.Message}");
            try { listener.Close(); } catch { }
            return null;
        }
    }

    private void EnsureUrlAcl(int port)
    {
        var user = $"{Environment.UserDomainName}\\{Environment.UserName}";
        _ = RunNetsh($"http add urlacl url=http://+:{port}/ user=\"{user}\"");
    }

    internal const string FirewallRuleName = "NetSpeedTest Web Server";

    private bool EnsureFirewallRule(int port) => EnsureFirewallRule(port, RunNetsh);

    /// <summary>
    /// 同名规则幂等地重建为放行本端口的入站规则，并在 add 后真实探测确认（BUG-FW-006 / 决策 D8①）。
    /// 进程经 app.manifest 强制管理员运行；netsh 无权限时 add 抛异常（调用方据此置 FirewallReady=false），
    /// 不再吞掉异常后无条件报就绪。netsh 调用抽象为委托，便于单测注入「无权限 / show 无匹配 / 端口漂移」等情形。
    /// </summary>

    internal static bool EnsureFirewallRule(int port, Func<string, string> runNetsh)
    {
        // 先 delete 清理同名旧规则（可能本就不存在，容忍失败），再 add，端口漂移也能被修正；规则长期驻留、停止服务不删。
        try { runNetsh($"advfirewall firewall delete rule name=\"{FirewallRuleName}\""); } catch { /* 规则可能本就不存在 */ }

        // 无管理员权限时这里会抛，绝不静默成功。
        runNetsh($"advfirewall firewall add rule name=\"{FirewallRuleName}\" dir=in action=allow protocol=TCP localport={port} profile=any");

        var showOutput = runNetsh($"advfirewall firewall show rule name=\"{FirewallRuleName}\"");
        return ParseFirewallRulePresent(showOutput, port);
    }

    /// <summary>
    /// 解析 `netsh advfirewall firewall show rule` 输出，判定本产品规则是否存在且放行指定端口。
    /// netsh 字段名/枚举在中文系统会本地化，故只依赖固定 ASCII 规则名与不本地化的端口数字，并兼容中英文「无匹配 / Block」提示。
    /// </summary>

    internal static bool ParseFirewallRulePresent(string? netshOutput, int port)
    {
        if (string.IsNullOrWhiteSpace(netshOutput)) return false;
        if (netshOutput.Contains("No rules match", StringComparison.OrdinalIgnoreCase) ||
            netshOutput.Contains("没有与指定标准匹配", StringComparison.Ordinal))
            return false;
        if (!netshOutput.Contains(FirewallRuleName, StringComparison.Ordinal)) return false;
        // 我们只创建 allow 规则；若输出显示 Block/阻止则不放行。
        if (netshOutput.Contains("Block", StringComparison.OrdinalIgnoreCase) ||
            netshOutput.Contains("阻止", StringComparison.Ordinal))
            return false;
        // 端口数字独立出现（LocalPort 字段本地化，但数字本身不本地化），避免 8080 误匹配 80800。
        return System.Text.RegularExpressions.Regex.IsMatch(netshOutput, $@"(?<![0-9]){port}(?![0-9])");
    }

    private static string RunNetsh(string arguments)
    {
        var psi = new ProcessStartInfo("netsh.exe", arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var process = Process.Start(psi);
        if (process == null) throw new InvalidOperationException("无法启动 netsh");
        process.WaitForExit(10000);
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        if (process.ExitCode != 0)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? output.Trim() : error.Trim());
        return string.IsNullOrWhiteSpace(error) ? output : output + Environment.NewLine + error;
    }

    /// <summary>
    /// 读取 Web 服务器状态。持久化实现集中在 <see cref="WebSettingsStore"/>（唯一读写点）。
    /// </summary>

    private WebSettings LoadSettings() => _webSettingsStore.Load();

    private void SaveSettings(bool? enabled = null)
    {
        var target = enabled ?? _enabled;
        _webSettingsStore.Save(new WebSettings
        {
            Enabled = target,
            AllowLanAccess = _allowLanAccess,
            PortMode = PortMode,
            CustomPort = CustomPort,
            LastActualPort = CurrentPort
        });
    }

    private List<AdapterAccessBinding> BuildAdapterBindings(int port)
    {
        var result = new List<AdapterAccessBinding>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback
                    || nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;

                foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    if (IPAddress.IsLoopback(unicast.Address)) continue;
                    var mask = unicast.IPv4Mask;
                    if (mask == null) continue;

                    var ipBytes = unicast.Address.GetAddressBytes();
                    var maskBytes = mask.GetAddressBytes();
                    if (ipBytes.Length != 4 || maskBytes.Length != 4) continue;
                    // 跳过 APIPA 链路本地地址（169.254.x.x），不是有效局域网段
                    if (ipBytes[0] == 169 && ipBytes[1] == 254) continue;

                    var networkBytes = new byte[4];
                    var prefixLength = 0;
                    for (var i = 0; i < 4; i++)
                    {
                        networkBytes[i] = (byte)(ipBytes[i] & maskBytes[i]);
                        prefixLength += CountBits(maskBytes[i]);
                    }

                    var subnet = new IPAddress(networkBytes);
                    result.Add(new AdapterAccessBinding
                    {
                        AdapterName = nic.Name,
                        Description = nic.Description,
                        IPAddress = unicast.Address.ToString(),
                        SubnetMask = mask.ToString(),
                        PrefixLength = prefixLength,
                        Subnet = $"{subnet}/{prefixLength}",
                        Url = $"http://{unicast.Address}:{port}/"
                    });
                }
            }
        }
        catch (Exception ex) { Logger.Log($"Build adapter bindings failed: {ex.Message}"); }

        return result
            .OrderByDescending(b => b.Subnet.StartsWith("192.168.") || b.Subnet.StartsWith("10."))
            .ThenByDescending(b => b.Subnet.StartsWith("172."))
            .ThenBy(b => b.AdapterName)
            .ToList();
    }

    private static int CountBits(byte value)
    {
        var count = 0;
        for (var i = 0; i < 8; i++)
            if ((value & (1 << i)) != 0) count++;
        return count;
    }

    /// <summary>
    /// 取绑定列表快照。集合会被网络变化事件整体替换，读取方必须在锁内取快照再使用。
    /// </summary>

    private List<AdapterAccessBinding> BindingsSnapshot()
    {
        lock (_bindingsGate) { return _bindings.ToList(); }
    }

    private void RefreshBindings(bool force = false)
    {
        lock (_bindingsGate)
        {
            var oldSignature = string.Join("|", _bindings.Select(b => $"{b.IPAddress}/{b.Subnet}"));
            if (!force && (DateTime.UtcNow - _bindingsBuiltAtUtc).TotalSeconds < 5) return;
            _bindings = BuildAdapterBindings(CurrentPort);
            var newSignature = string.Join("|", _bindings.Select(b => $"{b.IPAddress}/{b.Subnet}"));
            _bindingsBuiltAtUtc = DateTime.UtcNow;
            if (!string.Equals(oldSignature, newSignature, StringComparison.Ordinal))
                BindingsChanged?.Invoke();


        }
    }

    private void OnNetworkChanged()
    {
        try
        {
            RefreshBindings(force: true);

            // 通配符监听不依赖具体 IP；回退逐 IP 模式需要重新建立监听器。
            if (_enabled && _allowLanAccess && !_usingWildcardListener)
            {
                try
                {
                    Stop();
                    Start();
                }
                catch (Exception ex)
                {
                    Logger.Log($"Web server rebind failed: {ex.Message}");
                }
            }
            else
            {
                StateChanged?.Invoke();
            }
        }
        catch (Exception ex)
        {
            Logger.Log($"Web server network refresh failed: {ex.Message}");
        }
    }

    private bool IsRemoteAllowed(IPEndPoint? endpoint)
    {
        if (endpoint == null) return false;
        var remote = endpoint.Address;
        if (IPAddress.IsLoopback(remote)) return true;
        if (remote.IsIPv4MappedToIPv6) remote = remote.MapToIPv4();
        if (remote.AddressFamily != AddressFamily.InterNetwork) return false;
        if (!_allowLanAccess) return false;
        RefreshBindings();

        var remoteBytes = remote.GetAddressBytes();
        foreach (var binding in BindingsSnapshot())
        {
            if (!IPAddress.TryParse(binding.IPAddress, out var local)) continue;
            if (!IPAddress.TryParse(binding.SubnetMask, out var mask)) continue;
            var localBytes = local.GetAddressBytes();
            var maskBytes = mask.GetAddressBytes();
            if (localBytes.Length != 4 || maskBytes.Length != 4) continue;

            var same = true;
            for (var i = 0; i < 4; i++)
            {
                if ((remoteBytes[i] & maskBytes[i]) == (localBytes[i] & maskBytes[i])) continue;
                same = false;
                break;
            }
            if (same) return true;
        }
        return false;
    }
}
