using System.Windows.Controls;

namespace NetSpeedTest.Views;

public partial class SettingsPage : UserControl
{
    public SettingsPage()
    {
        InitializeComponent();
    }

    private void Categories_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // The initial selection can precede construction of the content row.
        SettingsScroll?.ScrollToTop();
    }
}
