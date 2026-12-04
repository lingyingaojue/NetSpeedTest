using System.Collections.Generic;
using NetSpeedTest.Models;
using NetSpeedTest.Models.Web;

namespace NetSpeedTest.Services.Contracts;

/// <summary>
/// 网页层需要的「内置 Web 服务器」状态与控制面（P1-2）。
/// 由 <see cref="WebServerService"/> 实现，<see cref="Web.WebApiDispatcher"/> 只依赖这个接口。
/// </summary>
public interface IWebServerControl
{
    bool Enabled { get; }

    int CurrentPort { get; }

    WebServerPortMode PortMode { get; }

    int CustomPort { get; }

    bool AllowLanAccess { get; }

    bool LanReady { get; }

    bool AclReady { get; }

    bool FirewallReady { get; }

    string LanError { get; }

    IReadOnlyList<WebServerBindingView> Bindings { get; }

    /// <summary>启动服务器并保存启用状态；返回 false 表示 UI 线程不可用/超时（调用方回 503）。</summary>
    bool Enable();

    /// <summary>请求在响应写出之后再停止服务器（F-11）。</summary>
    void DisableAfterResponse();

    /// <summary>绑定信息超过阈值时重新采集（<c>/api/server</c> 前调用）。</summary>
    void RefreshBindingsIfStale();
}
