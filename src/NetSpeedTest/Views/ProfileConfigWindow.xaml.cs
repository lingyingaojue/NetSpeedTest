using System.Windows.Controls;
using NetSpeedTest.Models;

namespace NetSpeedTest.Views;

/// <summary>
/// 测速配置管理页面
/// </summary>
public partial class ProfileConfigPage : UserControl
{
    private string? _editingProfileId;

    public ProfileConfigPage()
    {
        InitializeComponent();
    }

    private void ProfileList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not ListBox { SelectedItem: SpeedTestProfile profile } list) return;

        list.ScrollIntoView(profile);
        // 增删地址后 VM 会重新加载同一配置；只在真正切换配置时返回顶部。
        if (_editingProfileId == profile.Id) return;
        _editingProfileId = profile.Id;
        UrlEditor?.ScrollToTop();
    }
}
