using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using LiveChartsCore.SkiaSharpView.WPF;
using NetSpeedTest.ViewModels;
using SkiaSharp;
using Xunit;

namespace NetSpeedTest.Tests;

public partial class ThemeIntegrationTests
{
    [Fact]
    public void Showcase_has_six_distinct_bilingual_desktop_views_per_theme_and_two_live_curves()
    {
        _wpf.Run(() =>
        {
            var unique = new HashSet<string>();
            foreach (var (theme, _) in MetricsThemes)
            foreach (var language in new[] { "zh", "en" })
            foreach (var page in new[] { "home", "running", "history", "settings", "tools", "server" })
            {
                var path = $"docs/assets/screenshots/{page}-{language}-{theme}.png";
                var bytes = ReadmeAssertions.SourceFileBytes(path);
                Assert.True(unique.Add(Convert.ToHexString(SHA256.HashData(bytes))), $"重复截图 {path}");
                using var stream = new MemoryStream(bytes);
                var image = new PngBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
                Assert.Equal((1280, 720), (image.PixelWidth, image.PixelHeight));
                var bitmap = new FormatConvertedBitmap(image, PixelFormats.Pbgra32, null, 0);
                var corner = new byte[4];
                bitmap.CopyPixels(new Int32Rect(10, 10, 1, 1), corner, 4, 0);
                Assert.Equal(theme == "dark", corner[0] < 128);
                if (page != "running") continue;
                var dark = theme == "dark";
                var download = dark ? Color.FromRgb(0x4C, 0xC2, 0xFF) : Color.FromRgb(0x00, 0x67, 0xB8);
                var upload = dark ? Color.FromRgb(0xFF, 0x7A, 0xC3) : Color.FromRgb(0xB8, 0x2D, 0x71);
                Assert.True(HasCurve(bitmap, new Rect(245, 305, 480, 280), download), path);
                Assert.True(HasCurve(bitmap, new Rect(765, 305, 480, 280), upload), path);
            }
        });
    }

    private static RenderTargetBitmap RenderPreview(MetricsPreviewHost host)
    {
        var bitmap = new RenderTargetBitmap((int)host.Host.Width, (int)host.Host.Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(host.Host);
        return bitmap;
    }

    // 仅显式生成截图时挂载到不激活的离屏宿主。LiveCharts 需要 Loaded 和渲染循环。
    // 宿主不使用生产 App、托盘、测速服务或用户配置。两张示例网卡的读数之和与最后一个采样点一致。
    private static RenderTargetBitmap RenderLivePreview(MetricsPreviewHost host)
    {
        var vm = host.Stub;
        var colors = ExpectedPalette(host.Root);
        var ethernet = Assert.IsType<AdapterRateItem>(Assert.Single(vm.AllAdapterRates));
        ethernet.DownloadMbps = 198.2;
        ethernet.UploadMbps = 32.4;
        ethernet.PacketLossPercent = 0;
        vm.ChartAdapterOptions.Add("Wi-Fi");
        vm.AllAdapterRates.Add(new AdapterRateItem
        {
            Name = "Wi-Fi", IpAddress = "192.0.2.12", StatusText = vm.StatusText,
            DownloadMbps = 88.2, UploadMbps = 10.3,
            LatencyMs = 24, WanLatencyMs = 33, JitterMs = 3, PacketLossPercent = 0
        });
        vm.DownloadChartSeries[0] = SampleCurve(colors.Download,
            [0, 16, 42, 78, 115, 128, 168, 179, 174, 204, 232, 247, 244, 260, 278, 272, 284, 281, 276, 264, 272, 283,
             292, 287, 290, 275, 269, 265, 273, 285, 275, 280, 278, 284, 292, 286, 290, 282, 288, 278, 281, 286.4]);
        vm.UploadChartSeries[0] = SampleCurve(colors.Upload,
            [0, 1, 2, 5, 8, 15, 19, 22, 21, 27, 33, 35, 32, 31, 34, 38, 36, 39, 41, 40, 39, 42, 40,
             37, 38, 39, 40, 42, 41, 43, 42, 40, 41, 38, 40, 42, 44, 42, 43, 41, 42, 42.7]);
        foreach (var axis in vm.XAxes.Concat(vm.YAxes))
        {
            axis.TextSize = 12;
            axis.LabelsPaint = new SolidColorPaint(new SKColor(colors.Muted.R, colors.Muted.G, colors.Muted.B));
        }
        var charts = FindVisualChildren<CartesianChart>(host.Root).ToArray();
        Assert.Equal(2, charts.Length);
        foreach (var chart in charts) chart.AnimationsSpeed = TimeSpan.Zero;
        var shell = new Window
        {
            ShowInTaskbar = false, ShowActivated = false, WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize, Left = -32000, Top = -32000,
            Width = host.Host.Width, Height = host.Host.Height, Content = host.Host
        };
        try
        {
            shell.Show();
            host.Layout();
            var timeout = Stopwatch.StartNew();
            do
            {
                var frame = new DispatcherFrame();
                var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
                timer.Tick += (_, _) => frame.Continue = false;
                timer.Start();
                try { Dispatcher.PushFrame(frame); }
                finally { timer.Stop(); }
                var bitmap = RenderPreview(host);
                if (HasCurve(bitmap, BoundsInRoot(charts[0], host.Host), colors.Download) &&
                    HasCurve(bitmap, BoundsInRoot(charts[1], host.Host), colors.Upload))
                    return bitmap;
            } while (timeout.Elapsed < TimeSpan.FromSeconds(5));
            throw new InvalidOperationException("未绘制完整的下载和上传曲线，拒绝保存空白图表。");
        }
        finally
        {
            shell.Content = null;
            shell.Close();
        }

        static LineSeries<ObservablePoint> SampleCurve(Color color, double[] samples) => new()
        {
            Values = samples.Select((v, i) => new ObservablePoint(i * 0.3, v)).ToArray(),
            Stroke = new SolidColorPaint(new SKColor(color.R, color.G, color.B), 2),
            Fill = null, GeometrySize = 0, LineSmoothness = 0.3
        };
    }

    private static bool HasCurve(BitmapSource bitmap, Rect area, Color color)
    {
        var bounds = new Int32Rect((int)area.X, (int)area.Y, (int)area.Width, (int)area.Height);
        var stride = bounds.Width * 4;
        var pixels = new byte[stride * bounds.Height];
        bitmap.CopyPixels(bounds, pixels, stride, 0);
        var columns = 0;
        for (var x = 0; x < bounds.Width; x++)
        for (var i = x * 4; i < pixels.Length; i += stride)
        {
            if (Math.Abs(pixels[i] - color.B) > 20 || Math.Abs(pixels[i + 1] - color.G) > 20 ||
                Math.Abs(pixels[i + 2] - color.R) > 20) continue;
            columns++;
            break;
        }
        return columns > 0.55 * bounds.Width;
    }
}
