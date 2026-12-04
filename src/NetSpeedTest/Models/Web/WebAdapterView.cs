namespace NetSpeedTest.Models.Web;

/// <summary>网卡条目（<c>/api/adapters</c> 的元素，10 键）。</summary>
public sealed class WebAdapterView
{
    public string Id { get; init; } = "";

    public string Name { get; init; } = "";

    public string Description { get; init; } = "";

    public string? Ip { get; init; }

    public string? Gateway { get; init; }

    public string? Mac { get; init; }

    public string Type { get; init; } = "";

    public string Status { get; init; } = "";

    public long? LinkSpeedBps { get; init; }

    public bool Selected { get; init; }
}
