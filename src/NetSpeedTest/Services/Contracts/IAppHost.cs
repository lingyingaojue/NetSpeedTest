using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NetSpeedTest.Models;
using NetSpeedTest.Models.Web;

namespace NetSpeedTest.Services.Contracts;

/// <summary>
/// 网页层需要 UI 侧提供的全部能力（P1-2 / M4）。
/// 实现放在 ViewModels（宿主 ViewModel 显式实现），使 <see cref="Web.WebApiDispatcher"/>
/// 不再依赖 ServiceProvider 反向查找 UI 对象，也就能在没有 WPF Application 的单测里驱动。
/// </summary>
public interface IAppHost
{
    /// <summary>当前是否在测速（运行态）。</summary>
    bool IsTesting { get; }

    /// <summary>采集状态快照；UI 线程超时返回 null（调用方回退到降级快照）。</summary>
    WebStatusSnapshot? GetStatus(int port);

    /// <summary>网卡列表（含勾选状态）。</summary>
    IReadOnlyList<WebAdapterView> GetAdapters();

    /// <summary>应用网卡勾选；返回 false 表示 UI 线程不可用/超时。</summary>
    bool ApplyAdapterSelection(IReadOnlyList<string> ids);

    /// <summary>
    /// 发起一次测速（含 URL/网卡写入与命令执行）。有异步准备阶段的宿主应独立确认本次请求，
    /// 准备取消、超时或失败返回 DidNotStart；成功返回 RunningConfirmed。仅 Started 需要分派层轮询。
    /// </summary>
    Task<WebTestStartOutcome> StartTestAsync(TestMode mode, IReadOnlyList<string> adapterIds,
        IReadOnlyList<string> urls, CancellationToken ct);

    /// <summary>停止/取消测速；返回 false 表示 UI 线程不可用/超时。</summary>
    Task<bool> StopTestAsync(CancellationToken ct);

    /// <summary>复位未启动命令的 API 标记；不能影响其他正在准备或运行的请求。</summary>
    void ClearApiInitiatedTest();

    /// <summary>
    /// 应用主题/语言（REST 设置写入用）。实现方负责切到 UI 线程并持久化；
    /// 返回 false 表示 UI 线程不可用/超时。两个参数都为 null 时表示无需变更，返回 true。
    /// </summary>
    bool ApplyAppearance(ThemeMode? theme, LanguageMode? language);
}
