using NetSpeedTest.Services;

namespace NetSpeedTest.Helpers;

/// <summary>
/// 托盘菜单条目的语义类型。启用/禁用状态必须按 Kind 判断，
/// 不能再靠比较中文字符串（语言切换后字符串会变，判断就会失效）。
/// </summary>
public enum TrayEntryKind
{
    /// <summary>普通条目（显示主窗口、退出等），始终可用。</summary>
    Normal,

    /// <summary>开始下载测速：测速进行中禁用。</summary>
    StartDownload,

    /// <summary>开始上传测速：测速进行中禁用。</summary>
    StartUpload,

    /// <summary>开始双向测速：测速进行中禁用。</summary>
    StartFull,

    /// <summary>取消测速：仅测速进行中可用。</summary>
    Cancel,

    /// <summary>分隔线。</summary>
    Separator
}

/// <summary>一个托盘菜单条目：标签文本 + 点击动作 + 语义类型。</summary>
public sealed record TrayMenuEntry(string Label, Action? Action, TrayEntryKind Kind);

/// <summary>
/// 托盘菜单工厂：标签统一走 <see cref="LocalizationService"/>，
/// 语言切换后由 <see cref="TrayIcon.RebuildMenu"/> 重新构建。
/// </summary>
public static class TrayMenuFactory
{
    /// <summary>
    /// 按固定顺序构建菜单：显示主窗口、开始下载、开始上传、开始双向、
    /// 分隔线、取消测速、分隔线、退出。
    /// </summary>
    public static IReadOnlyList<TrayMenuEntry> Create(
        Action show,
        Action startDownload,
        Action startUpload,
        Action startFull,
        Action cancel,
        Action exit)
    {
        return new[]
        {
            new TrayMenuEntry(LocalizationService.Get("Tray_Show"), show, TrayEntryKind.Normal),
            new TrayMenuEntry(LocalizationService.Get("Tray_StartDownload"), startDownload, TrayEntryKind.StartDownload),
            new TrayMenuEntry(LocalizationService.Get("Tray_StartUpload"), startUpload, TrayEntryKind.StartUpload),
            new TrayMenuEntry(LocalizationService.Get("Tray_StartFull"), startFull, TrayEntryKind.StartFull),
            new TrayMenuEntry(string.Empty, null, TrayEntryKind.Separator),
            new TrayMenuEntry(LocalizationService.Get("Tray_Cancel"), cancel, TrayEntryKind.Cancel),
            new TrayMenuEntry(string.Empty, null, TrayEntryKind.Separator),
            new TrayMenuEntry(LocalizationService.Get("Tray_Exit"), exit, TrayEntryKind.Normal)
        };
    }
}
