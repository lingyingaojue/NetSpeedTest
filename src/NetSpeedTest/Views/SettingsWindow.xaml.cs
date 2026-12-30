using System.Windows.Controls;
using NetSpeedTest.Helpers;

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
        if (IsVisible && SettingsScroll is not null)
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,
                new Action(() => InteractionMotion.FadeSlideIn(SettingsScroll, 6)));
    }
}
