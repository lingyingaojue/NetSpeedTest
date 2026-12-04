using System.Collections.Generic;
using NetSpeedTest.Models;
using Xunit;

namespace NetSpeedTest.Tests;

/// <summary>
/// P2-4 回归：测速模式三种表示（REST 线值 / 持久化中文值 / 单条明细方向）必须一一对应。
/// 数据库、CSV、历史列表里仍然是 下载/上传/双向，不能因为改成枚举而变。
/// </summary>
public class TestModeTests
{
    public static IEnumerable<object[]> AllModes => new[]
    {
        new object[] { TestMode.Download },
        new object[] { TestMode.Upload },
        new object[] { TestMode.Full }
    };

    [Theory]
    [MemberData(nameof(AllModes))]
    public void Wire_roundtrips_for_all_modes(TestMode mode)
    {
        var wire = mode.ToWire();

        Assert.True(TestModeExtensions.TryParseWire(wire, out var parsed));
        Assert.Equal(mode, parsed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("fast")]
    [InlineData("downloads")]
    public void TryParseWire_rejects_unknown_and_empty(string? wire)
    {
        Assert.False(TestModeExtensions.TryParseWire(wire, out _));
    }

    [Theory]
    [InlineData("DOWNLOAD", TestMode.Download)]
    [InlineData("Upload", TestMode.Upload)]
    [InlineData("  full  ", TestMode.Full)]
    public void TryParseWire_is_case_insensitive_and_trims(string wire, TestMode expected)
    {
        Assert.True(TestModeExtensions.TryParseWire(wire, out var mode));
        Assert.Equal(expected, mode);
    }

    [Fact]
    public void ToTestType_keeps_persisted_chinese_values()
    {
        Assert.Equal("下载", TestMode.Download.ToTestType());
        Assert.Equal("上传", TestMode.Upload.ToTestType());
        Assert.Equal("双向", TestMode.Full.ToTestType());

        // 线上值不变，持久化值也不变。
        Assert.Equal("download", TestMode.Download.ToWire());
        Assert.Equal("upload", TestMode.Upload.ToWire());
        Assert.Equal("full", TestMode.Full.ToWire());
    }

    [Fact]
    public void FromTestType_maps_back_and_defaults_to_download()
    {
        Assert.Equal(TestMode.Full, TestModeExtensions.FromTestType("双向"));
        Assert.Equal(TestMode.Upload, TestModeExtensions.FromTestType("上传"));
        Assert.Equal(TestMode.Download, TestModeExtensions.FromTestType("下载"));

        Assert.Equal(TestMode.Download, TestModeExtensions.FromTestType(null));
        Assert.Equal(TestMode.Download, TestModeExtensions.FromTestType(""));
        Assert.Equal(TestMode.Download, TestModeExtensions.FromTestType("未知"));
    }

    [Fact]
    public void Direction_maps_to_single_side()
    {
        Assert.Equal("下载", TestMode.Download.ToDirection());
        Assert.Equal("上传", TestMode.Upload.ToDirection());
        // 双向拆成两条明细，Full 单独出现时按下载侧处理。
        Assert.Equal("下载", TestMode.Full.ToDirection());

        Assert.Equal(TestMode.Download, TestModeExtensions.FromDirection("下载"));
        Assert.Equal(TestMode.Upload, TestModeExtensions.FromDirection("上传"));
        Assert.Equal(TestMode.Download, TestModeExtensions.FromDirection(null));
        Assert.Equal(TestMode.Download, TestModeExtensions.FromDirection("bogus"));

        foreach (var mode in new[] { TestMode.Download, TestMode.Upload })
            Assert.Equal(mode, TestModeExtensions.FromDirection(mode.ToDirection()));
    }

    [Fact]
    public void FromWire_defaults_to_download_for_missing_or_unknown()
    {
        Assert.Equal(TestMode.Full, TestModeExtensions.FromWire("full"));
        Assert.Equal(TestMode.Upload, TestModeExtensions.FromWire("upload"));
        Assert.Equal(TestMode.Download, TestModeExtensions.FromWire(null));
        Assert.Equal(TestMode.Download, TestModeExtensions.FromWire("nope"));
    }

    [Fact]
    public void DisplayNameKey_is_distinct_per_mode()
    {
        var keys = new[]
        {
            TestMode.Download.DisplayNameKey(),
            TestMode.Upload.DisplayNameKey(),
            TestMode.Full.DisplayNameKey()
        };

        Assert.Equal(keys.Length, new HashSet<string>(keys).Count);
        Assert.All(keys, key => Assert.StartsWith("Mode_", key, System.StringComparison.Ordinal));
    }
}
