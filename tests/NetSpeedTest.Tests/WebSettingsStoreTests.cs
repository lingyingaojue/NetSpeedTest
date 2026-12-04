using System.IO;
using System.Text.Json.Nodes;
using NetSpeedTest.Models;
using NetSpeedTest.Services;
using NetSpeedTest.Storage;
using NetSpeedTest.Tests.Support;
using Xunit;

namespace NetSpeedTest.Tests;

/// <summary>
/// <c>web.json</c> 的读写契约：字段名与大小写保持原样（Enabled/AllowLanAccess/PortMode/
/// CustomPort/LastActualPort），未知字段不丢，损坏文件先备份再退回默认值。
/// </summary>
public sealed class WebSettingsStoreTests : IDisposable
{
    private readonly TempDirectory _tempDir;
    private readonly AppPaths _paths;
    private readonly WebSettingsStore _store;

    public WebSettingsStoreTests()
    {
        _tempDir = TestPaths.CreateTempDirectory("nst-web-");
        _paths = new AppPaths(_tempDir.Path);
        _store = new WebSettingsStore(_paths);
    }

    public void Dispose() => _tempDir.Dispose();

    [Fact]
    public void Save_then_Load_roundtrips_all_fields_with_original_casing()
    {
        var saved = new WebSettings
        {
            Enabled = true,
            AllowLanAccess = false,
            PortMode = WebServerPortMode.Custom,
            CustomPort = 9090,
            LastActualPort = 9091
        };

        Assert.True(_store.Save(saved));

        var root = JsonNode.Parse(File.ReadAllText(_paths.WebSettingsPath))!.AsObject();
        Assert.True((bool)root["Enabled"]!);
        Assert.False((bool)root["AllowLanAccess"]!);
        Assert.Equal("Custom", (string)root["PortMode"]!);
        Assert.Equal(9090, (int)root["CustomPort"]!);
        Assert.Equal(9091, (int)root["LastActualPort"]!);

        var loaded = _store.Load();
        Assert.True(loaded.Enabled);
        Assert.False(loaded.AllowLanAccess);
        Assert.Equal(WebServerPortMode.Custom, loaded.PortMode);
        Assert.Equal(9090, loaded.CustomPort);
        Assert.Equal(9091, loaded.LastActualPort);
        Assert.Equal(_paths.WebSettingsPath, _store.SettingsPath);
    }

    [Fact]
    public void Save_preserves_unknown_fields()
    {
        File.WriteAllText(_paths.WebSettingsPath, """
        { "Extra": "keep-me", "Nested": { "A": 1 }, "Enabled": false }
        """);

        Assert.True(_store.Save(new WebSettings { Enabled = true, LastActualPort = 8181 }));

        var root = JsonNode.Parse(File.ReadAllText(_paths.WebSettingsPath))!.AsObject();
        Assert.Equal("keep-me", (string)root["Extra"]!);
        Assert.Equal(1, (int)root["Nested"]!["A"]!);
        Assert.True((bool)root["Enabled"]!);
        Assert.Equal(8181, (int)root["LastActualPort"]!);
    }

    [Fact]
    public void Load_tolerates_missing_corrupt_and_out_of_range_values()
    {
        // 文件缺失：返回默认值（允许局域网访问、Auto 端口）。
        var missing = _store.Load();
        Assert.False(missing.Enabled);
        Assert.True(missing.AllowLanAccess);
        Assert.Equal(WebServerPortMode.Auto, missing.PortMode);
        Assert.Equal(PortHelper.DefaultPort, missing.CustomPort);
        Assert.Equal(PortHelper.DefaultPort, missing.LastActualPort);

        // 旧文件里的非法端口必须被夹回合法区间，不能带进 HttpListener。
        File.WriteAllText(_paths.WebSettingsPath, """
        { "Enabled": true, "CustomPort": 80, "LastActualPort": 70000 }
        """);
        var clamped = _store.Load();
        Assert.True(clamped.Enabled);
        Assert.Equal(PortHelper.MinPort, clamped.CustomPort);
        Assert.Equal(PortHelper.MaxPort, clamped.LastActualPort);

        // 损坏文件：备份后退回默认值，不抛异常。
        File.WriteAllText(_paths.WebSettingsPath, "{ \"Enabled\": tru");
        var corrupt = _store.Load();
        Assert.False(corrupt.Enabled);
        Assert.True(corrupt.AllowLanAccess);
        Assert.Equal(WebServerPortMode.Auto, corrupt.PortMode);
        Assert.Single(Directory.GetFiles(_tempDir.Path, "web.json.corrupt-*"));
    }
}
