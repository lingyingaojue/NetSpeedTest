using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace NetSpeedTest.Helpers;

/// <summary>
/// UI 线程编组助手（P1-2）：把「在 UI 线程上做点事」从 WebServerService 里抽出来，
/// 让服务层与网页层不必各自持有一份实现。
/// 语义与原 <c>WebServerService.TryRunOnUiThread</c> 一致：<see cref="Application.Current"/> 缺失、
/// Dispatcher 已关闭或等待超时都返回 false / default，调用方必须按失败处理，
/// 不能把没有真正执行的操作当成功返回。
/// </summary>
internal static class UiThread
{
    /// <summary>默认等待上限（沿用原 WebServerService.DispatcherWaitTimeout 的 2 秒）。</summary>
    internal static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(2);

    /// <summary>在 UI 线程执行操作；返回 false 表示 UI 线程不可用、已关闭或超时。</summary>
    public static bool Invoke(Action action, TimeSpan? timeout = null)
        => Invoke(action, CancellationToken.None, timeout);

    /// <summary>
    /// 在 UI 线程执行操作，并在请求取消或等待超时时撤销尚未开始的 Dispatcher 队列项。
    /// 这样 Web 请求返回 503 后，迟到的 UI 操作不会再改变应用状态。
    /// </summary>
    public static bool Invoke(Action action, CancellationToken cancellationToken, TimeSpan? timeout = null)
        => InvokeOn(Application.Current?.Dispatcher, action, cancellationToken, timeout ?? DefaultTimeout);

    internal static bool InvokeOn(Dispatcher? dispatcher, Action action, CancellationToken cancellationToken, TimeSpan wait)
    {
        ArgumentNullException.ThrowIfNull(action);

        if (dispatcher == null) return false;
        if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished) return false;
        if (cancellationToken.IsCancellationRequested) return false;

        if (dispatcher.CheckAccess())
        {
            action();
            return true;
        }

        try
        {
            var task = dispatcher.InvokeAsync(action, DispatcherPriority.Normal, cancellationToken);
            if (!task.Task.Wait(wait))
            {
                task.Abort();
                return false;
            }
            return task.Task.IsCompletedSuccessfully;
        }
        catch (AggregateException)
        {
            return false;
        }
        catch (TaskCanceledException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            // Dispatcher 正在关闭：按不可用处理，不要抛出把请求线程带崩。
            return false;
        }
    }

    /// <summary>在 UI 线程执行并取回结果；超时或不可用返回 default。</summary>
    public static T? Invoke<T>(Func<T> func, TimeSpan? timeout = null) where T : class
    {
        ArgumentNullException.ThrowIfNull(func);

        T? result = null;
        var ok = Invoke(() => { result = func(); }, timeout);
        return ok ? result : null;
    }
}
