namespace NetSpeedTest.Models.Web;

/// <summary>
/// 开始测速命令的执行结果（FN-01）：调用方据此决定 HTTP 状态码，
/// 不能把「命令没执行」「UI 不可用」当成测速已启动。
/// </summary>
public enum WebTestStartOutcome
{
    /// <summary>命令已执行，测速正在进入运行态（仍需等待 IsTesting 翻转）。</summary>
    Started,

    /// <summary>已有测速在跑。</summary>
    AlreadyRunning,

    /// <summary>命令存在但未能执行（例如未选网卡/前置校验失败）。</summary>
    DidNotStart,

    /// <summary>UI 线程不可用或超时，命令没有机会执行。</summary>
    UiUnavailable,

    /// <summary>宿主已确认本次命令进入运行态；不再轮询可能属于下一次测速的全局状态。</summary>
    RunningConfirmed
}
