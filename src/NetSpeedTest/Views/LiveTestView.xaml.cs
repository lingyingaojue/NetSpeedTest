using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using NetSpeedTest.Helpers;
using NetSpeedTest.Models;

namespace NetSpeedTest.Views;

public partial class LiveTestView : UserControl
{
    public LiveTestView() => InitializeComponent();

    private void OnHorizontalMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ScrollViewer { ScrollableWidth: > 0 } viewer) return;
        viewer.ScrollToHorizontalOffset(viewer.HorizontalOffset - e.Delta);
        e.Handled = true;
    }

    /// <summary>单向测速占满图表区，双向或结束时恢复均分；拖动时两侧都要留有可读空间。</summary>
    public void SetChartFocus(TestMode? mode)
    {
        Dispatcher.Invoke(() =>
        {
            var download = new GridLength(mode == TestMode.Upload ? 0 : 1, GridUnitType.Star);
            var upload = new GridLength(mode == TestMode.Download ? 0 : 1, GridUnitType.Star);
            var fromDownload = DlCol.Width;
            var fromUpload = UlCol.Width;

            // 先写入最终基值。动画结束后必须释放 Width，否则 HoldEnd 会覆盖 GridSplitter 的拖动结果。
            DlCol.BeginAnimation(ColumnDefinition.WidthProperty, null);
            UlCol.BeginAnimation(ColumnDefinition.WidthProperty, null);
            DlCol.MinWidth = UlCol.MinWidth = mode == TestMode.Full ? 220 : 0;
            DlCol.Width = download;
            UlCol.Width = upload;
            if (!IsVisible || !SystemParameters.ClientAreaAnimation || mode is null or TestMode.Full) return;

            DlCol.BeginAnimation(ColumnDefinition.WidthProperty, Transition(fromDownload, download));
            UlCol.BeginAnimation(ColumnDefinition.WidthProperty, Transition(fromUpload, upload));
        });
    }

    private static GridLengthAnimation Transition(GridLength from, GridLength to) => new()
    {
        From = from,
        To = to,
        Duration = TimeSpan.FromMilliseconds(180),
        FillBehavior = FillBehavior.Stop
    };

    private void AdapterDetails_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsVisible) return;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
        {
            if (AdapterDetails.Template?.FindName("Chevron", AdapterDetails) is not Path chevron) return;
            if (chevron.RenderTransform is not RotateTransform rotate)
            {
                rotate = new RotateTransform();
                chevron.RenderTransform = rotate;
                chevron.RenderTransformOrigin = new Point(0.5, 0.5);
            }
            var target = AdapterDetails.IsExpanded ? 180.0 : 0.0;
            var from = rotate.Angle;
            rotate.BeginAnimation(RotateTransform.AngleProperty, null);
            rotate.Angle = target;
            if (!SystemParameters.ClientAreaAnimation)
                return;
            rotate.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation
            {
                From = from,
                To = target,
                Duration = new Duration(TimeSpan.FromMilliseconds(180)),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            });
            if (AdapterDetails.IsExpanded && DetailsScrollViewer.IsVisible)
                InteractionMotion.FadeSlideIn(DetailsScrollViewer, 5);
        }));
    }
}
