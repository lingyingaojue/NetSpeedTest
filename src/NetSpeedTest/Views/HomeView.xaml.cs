using System.Windows.Controls;
using System.Windows;
using NetSpeedTest.Helpers;

namespace NetSpeedTest.Views;

public partial class HomeView : UserControl
{
    public HomeView() => InitializeComponent();

    private void ModeSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsVisible) return;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,
            new Action(() => InteractionMotion.FadeSlideIn(DirectionMark, 4)));
    }
}
