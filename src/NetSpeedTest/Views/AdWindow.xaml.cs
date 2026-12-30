using System.Windows;
using Microsoft.Extensions.Configuration;

namespace NetSpeedTest.Views;

public partial class AdWindow : Window
{
    public AdWindow(IConfiguration config)
    {
        InitializeComponent();

        MaxHeight = SystemParameters.WorkArea.Height * 0.94;
        MaxWidth = SystemParameters.WorkArea.Width * 0.94;
        AdImage.MaxHeight = Math.Clamp(MaxHeight - 216, 180, 520);
        SourceInitialized += (_, _) => Helpers.WindowHelper.ApplyWindowChrome(this);

        var section = config.GetSection("Advertising");
        SponsorNameText.Text = section["SponsorName"] ?? "";
        SponsorDetailText.Text = section["SponsorDetail"] ?? "";

        var imgPath = section["ImagePath"] ?? "Resources/ad.jpg";
        try
        {
            var uri = new Uri($"pack://application:,,,/{imgPath}", UriKind.Absolute);
            AdImage.Source = new System.Windows.Media.Imaging.BitmapImage(uri);
        }
        catch (Exception ex)
        {
            Services.Logger.Log($"Ad image load failed ({imgPath}): {ex.Message}");
            AdImage.Visibility = Visibility.Collapsed;
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
