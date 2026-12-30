using System.Windows;
using System.Windows.Controls;
using NetSpeedTest.Services;

namespace NetSpeedTest.Views;

public partial class EulaWindow : Window
{
    public bool Agreed { get; private set; }
    public bool Revoked { get; private set; }
    private readonly bool _isFirstLaunch;

    public string EulaText { get; } = NetSpeedTest.Models.EulaText.Text;

    public EulaWindow(bool isFirstLaunch = true)
    {
        InitializeComponent();
        DataContext = this;
        _isFirstLaunch = isFirstLaunch;
        SourceInitialized += (_, _) => Helpers.WindowHelper.ApplyWindowChrome(this);
        Loaded += (_, _) => Helpers.WindowHelper.ClampToScreen(this);

        if (!isFirstLaunch)
        {
            HeaderText.SetResourceReference(TextBlock.TextProperty, "Dlg_Accepted");
            AgreeBtn.Visibility = Visibility.Collapsed;
            DisagreeBtn.SetResourceReference(ContentControl.ContentProperty, "Dlg_Revoke");
            DisagreeBtn.SetResourceReference(StyleProperty, "DangerButtonStyle");
            CloseBtn.Visibility = Visibility.Visible;
        }
    }

    private void Agree_Click(object sender, RoutedEventArgs e)
    {
        Agreed = true;
        Close();
    }

    private void Disagree_Click(object sender, RoutedEventArgs e)
    {
        if (_isFirstLaunch)
        {
            Agreed = false;
        }
        else
        {
            var result = System.Windows.MessageBox.Show(
                LocalizationService.Get("Dlg_ConfirmRevoke"),
                "NetSpeedTest", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (result != MessageBoxResult.Yes) return;

            try { using var rk = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\NetSpeedTest", true); rk?.DeleteValue("EulaAccepted", false); } catch (Exception ex) { Logger.Log($"EULA revoke failed: {ex.Message}"); }
            Revoked = true;
        }
        Close();
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
