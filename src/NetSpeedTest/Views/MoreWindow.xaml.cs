using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using NetSpeedTest.Helpers;

namespace NetSpeedTest.Views;

public partial class MorePage : UserControl
{
    private int _copyRequest;

    public MorePage()
    {
        InitializeComponent();
    }

    private void ToolTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsVisible) return;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
        {
            if (ToolTabs.Template?.FindName("PART_SelectedContentHost", ToolTabs) is UIElement content)
                InteractionMotion.FadeSlideIn(content, 6);
        }));
    }

    // 工具共享结果区。切换工具或收到新结果时，不应继续显示上一条结果的复制反馈。
    private void CopyOutput_TargetUpdated(object sender, DataTransferEventArgs e)
    {
        if (sender is not Button button || e.Property != Button.CommandParameterProperty) return;
        ++_copyRequest;
        button.SetResourceReference(ContentControl.ContentProperty, "Util_CopyResult");
    }

    private async void CopyOutput_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { CommandParameter: string { Length: > 0 } result } button) return;

        var request = ++_copyRequest;
        try
        {
            Clipboard.SetText(result);
            button.SetResourceReference(ContentControl.ContentProperty, "Util_Copied");
        }
        catch (ExternalException)
        {
            button.SetResourceReference(ContentControl.ContentProperty, "WebServer_CopyFailed");
        }

        await Task.Delay(1500);
        if (request == _copyRequest)
            button.SetResourceReference(ContentControl.ContentProperty, "Util_CopyResult");
    }
}
