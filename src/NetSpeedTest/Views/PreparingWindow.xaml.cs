using System;
using System.Windows;

namespace NetSpeedTest.Views;

public partial class PreparingWindow : Window
{
    public PreparingWindow()
    {
        InitializeComponent();
        MaxWidth = SystemParameters.WorkArea.Width * 0.94;
        SourceInitialized += (_, _) => Helpers.WindowHelper.ApplyWindowChrome(this);
    }

    public void UpdateProgress(int percent)
    {
        if (!IsVisible) return;
        ProgBar.Value = Math.Clamp(percent, 0, 100);
        StatusText.SetResourceReference(System.Windows.Controls.TextBlock.TextProperty, percent switch
        {
            < 50 => "Launch_Resolving",
            < 85 => "Launch_Connecting",
            _ => "Launch_Starting"
        });
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();
}
