namespace NetSpeedTest.Models.Web;

/// <summary>局域网访问绑定（<c>/api/server</c> 的 bindings 元素，7 键）。</summary>
public sealed class WebServerBindingView
{
    public string AdapterName { get; init; } = "";

    public string Description { get; init; } = "";

    public string Ip { get; init; } = "";

    public string SubnetMask { get; init; } = "";

    public int PrefixLength { get; init; }

    public string Subnet { get; init; } = "";

    public string Url { get; init; } = "";
}

/// <summary>内置 Web 服务器状态（<c>/api/server</c>，11 键 + bindings）。</summary>
public sealed class WebServerInfoView
{
    public bool Enabled { get; init; }

    public string PortMode { get; init; } = "";

    public int CustomPort { get; init; }

    public int Port { get; init; }

    public string Url { get; init; } = "";

    public bool LanAccess { get; init; }

    public bool LanReady { get; init; }

    public bool AclReady { get; init; }

    public bool FirewallReady { get; init; }

    public string LanError { get; init; } = "";

    public WebServerBindingView[] Bindings { get; init; } = System.Array.Empty<WebServerBindingView>();
}
