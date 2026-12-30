using System;
using System.Threading;
using System.Threading.Tasks;
using NetSpeedTest.Helpers;
using System.Windows.Threading;
using NetSpeedTest.Models.Web;
using NetSpeedTest.Services;
using NetSpeedTest.Services.Web;
using Xunit;

namespace NetSpeedTest.Tests;

/// <summary>
/// B3 (FN-01) 回归测试：Web API 报“已启动”之前，必须确认测速真的进入运行态。
/// 命令内部有前置准备阶段（最长 15s 的 URL 预探测），因此 200 不能抢跑。
/// </summary>
public class TestStartConfirmationTests
{
    [Fact]
    public async Task Confirmed_command_does_not_wait_for_another_global_running_state()
    {
        using var ctx = new WebApiTestContext();
        ctx.Host.StartOutcome = WebTestStartOutcome.RunningConfirmed;
        ctx.Dispatcher.ConfirmationTimeout = TimeSpan.Zero;
        Assert.Equal(200, (await ctx.DispatchAsync("POST", "/api/test/start", "{}")).Status);
        Assert.Equal(400, (await ctx.DispatchAsync("POST", "/api/test/start", "{")).Status);
        Assert.Equal(0, ctx.Host.ClearApiInitiatedCalls);
    }

    [Fact]
    public async Task WaitForTestRunning_returns_immediately_when_already_running()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var ok = await WebApiDispatcher.WaitForTestRunningAsync(() => true, CancellationToken.None, TimeSpan.FromSeconds(5));
        sw.Stop();

        Assert.True(ok);
        Assert.True(sw.ElapsedMilliseconds < 500, $"should not wait when already running (took {sw.ElapsedMilliseconds}ms)");
    }

    [Fact]
    public async Task WaitForTestRunning_observes_a_late_transition()
    {
        // 模拟命令内部的前置准备阶段：稍后才进入运行态。
        var running = false;
        _ = Task.Run(async () =>
        {
            await Task.Delay(700);
            Volatile.Write(ref running, true);
        });

        var ok = await WebApiDispatcher.WaitForTestRunningAsync(
            () => Volatile.Read(ref running), CancellationToken.None, TimeSpan.FromSeconds(10));

        Assert.True(ok);
    }

    [Fact]
    public async Task WaitForTestRunning_times_out_when_test_never_starts()
    {
        // 命令执行了但内部校验失败（例如未选网卡）：必须汇报失败，不能假成功。
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var ok = await WebApiDispatcher.WaitForTestRunningAsync(
            () => false, CancellationToken.None, TimeSpan.FromMilliseconds(400));
        sw.Stop();

        Assert.False(ok);
        Assert.True(sw.ElapsedMilliseconds >= 300, $"should have waited for the timeout (took {sw.ElapsedMilliseconds}ms)");
    }

    [Fact]
    public async Task WaitForTestRunning_honours_client_cancellation()
    {
        using var cts = new CancellationTokenSource(150);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var ok = await WebApiDispatcher.WaitForTestRunningAsync(() => false, cts.Token, TimeSpan.FromSeconds(30));
        sw.Stop();

        Assert.False(ok);
        Assert.True(sw.ElapsedMilliseconds < 5000, $"cancellation should short-circuit (took {sw.ElapsedMilliseconds}ms)");
    }

    [Fact]
    public void TestStartConfirmationTimeout_exceeds_the_internal_preparation_budget()
    {
        // 命令内部 URL 预探测上限为 15s；确认窗口必须更长，否则正常启动会被误判为失败。
        Assert.True(WebApiDispatcher.TestStartConfirmationTimeout > TimeSpan.FromSeconds(15),
            $"confirmation timeout is {WebApiDispatcher.TestStartConfirmationTimeout}");
    }
}

/// <summary>
/// B2 (F-09) 回归测试：Dispatcher 辅助方法在 UI 线程不可用/超时时必须返回失败，
/// 而不是无限等待或假装成功。实现已从 WebServerService 迁到 <see cref="UiThread"/>。
/// </summary>
public class UiDispatchGuardTests
{
    [Fact]
    public async Task Timed_out_dispatch_does_not_execute_when_the_queue_resumes()
    {
        var ran = false;
        var ready = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            ready.SetResult(dispatcher);
            resume.Wait();
            dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try
        {
            var dispatcher = await ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(UiThread.InvokeOn(dispatcher, () => ran = true, default, TimeSpan.FromMilliseconds(80)));
        }
        finally { resume.Set(); }
        Assert.True(thread.Join(TimeSpan.FromSeconds(5)));
        Assert.False(ran);
    }

    [Fact]
    public void Invoke_returns_false_when_no_application_exists()
    {
        // 单元测试进程没有 Application.Current：必须安全失败。
        var ran = false;
        var ok = UiThread.Invoke(() => ran = true, TimeSpan.FromMilliseconds(200));

        Assert.False(ok);
        Assert.False(ran);

        var result = UiThread.Invoke<string>(() => "value", TimeSpan.FromMilliseconds(200));
        Assert.Null(result);
    }

    [Fact]
    public void Invoke_honours_cancellation_before_dispatching()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var ran = false;

        Assert.False(UiThread.Invoke(() => ran = true, cts.Token, TimeSpan.FromMilliseconds(200)));
        Assert.False(ran);
    }
}

/// <summary>
/// B2 (FN-06 / FN-07) 回归测试：错误响应文案固定，不泄露内部细节。
/// </summary>
public class ErrorPayloadTests
{
    [Theory]
    [InlineData(400, "Bad Request")]
    [InlineData(401, "Unauthorized")]
    [InlineData(403, "Forbidden")]
    [InlineData(500, "Internal Server Error")]
    public void ErrorPayload_uses_stable_classification(int status, string expected)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(WebSecurity.ErrorPayload(status));
        Assert.Contains(expected, json, StringComparison.Ordinal);
    }

    [Fact]
    public void ErrorPayload_403_matches_the_token_rejection_message()
    {
        // 令牌缺失与网段拒绝共用同一 403 文案（FN-07）。
        var json = System.Text.Json.JsonSerializer.Serialize(WebSecurity.ErrorPayload(403));
        Assert.Contains("Forbidden", json, StringComparison.Ordinal);
        Assert.DoesNotContain("netsh", json, StringComparison.OrdinalIgnoreCase);
    }
}
