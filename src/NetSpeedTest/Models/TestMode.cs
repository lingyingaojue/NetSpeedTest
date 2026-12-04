namespace NetSpeedTest.Models;

/// <summary>
/// 测速模式。三种表示必须分清（P2-4）：
/// <list type="bullet">
/// <item>线上值（REST <c>mode</c>）：<c>download</c> / <c>upload</c> / <c>full</c>；</item>
/// <item>持久化值（数据库 / CSV / 历史列表）：<c>下载</c> / <c>上传</c> / <c>双向</c>；</item>
/// <item>单条 URL 明细方向：<c>下载</c> / <c>上传</c>（双向拆成两条明细，各带一侧方向）。</item>
/// </list>
/// 调用方一律用枚举分支，不要再拿中文字符串做模式判断。
/// </summary>
public enum TestMode
{
    /// <summary>只测下载。</summary>
    Download,

    /// <summary>只测上传。</summary>
    Upload,

    /// <summary>下载 + 上传（双向）。</summary>
    Full
}

/// <summary><see cref="TestMode"/> 与线上值 / 持久化值 / 明细方向的互相映射。</summary>
public static class TestModeExtensions
{
    /// <summary>REST 线值：download / upload / full。</summary>
    public static string ToWire(this TestMode mode) => mode switch
    {
        TestMode.Upload => "upload",
        TestMode.Full => "full",
        _ => "download"
    };

    /// <summary>解析 REST 线值，大小写不敏感；未知值返回 false。</summary>
    public static bool TryParseWire(string? wire, out TestMode mode)
    {
        mode = TestMode.Download;
        if (string.IsNullOrWhiteSpace(wire)) return false;

        switch (wire.Trim().ToLowerInvariant())
        {
            case "download": mode = TestMode.Download; return true;
            case "upload": mode = TestMode.Upload; return true;
            case "full": mode = TestMode.Full; return true;
            default: return false;
        }
    }

    /// <summary>解析 REST 线值，未知/缺失一律按下载（与旧实现的默认语义一致）。</summary>
    public static TestMode FromWire(string? wire) => TryParseWire(wire, out var mode) ? mode : TestMode.Download;

    /// <summary>持久化值：下载 / 上传 / 双向。数据库、CSV、历史列表都存这一套。</summary>
    public static string ToTestType(this TestMode mode) => mode switch
    {
        TestMode.Upload => "上传",
        TestMode.Full => "双向",
        _ => "下载"
    };

    /// <summary>由持久化值还原模式；双向→Full、上传→Upload、其它（含空/未知）→Download。</summary>
    public static TestMode FromTestType(string? testType) => testType switch
    {
        "双向" => TestMode.Full,
        "上传" => TestMode.Upload,
        _ => TestMode.Download
    };

    /// <summary>单条 URL 明细方向：双向的两侧各算一侧，所以 Full 归到下载。</summary>
    public static string ToDirection(this TestMode mode) => mode == TestMode.Upload ? "上传" : "下载";

    /// <summary>由明细方向还原模式：只有上传算 Upload，其它按下载。</summary>
    public static TestMode FromDirection(string? direction)
        => direction == "上传" ? TestMode.Upload : TestMode.Download;

    /// <summary>界面显示用的语言资源键（托盘/状态栏需要本地化时使用）。</summary>
    public static string DisplayNameKey(this TestMode mode) => mode switch
    {
        TestMode.Upload => "Mode_Upload",
        TestMode.Full => "Mode_Full",
        _ => "Mode_Download"
    };
}
