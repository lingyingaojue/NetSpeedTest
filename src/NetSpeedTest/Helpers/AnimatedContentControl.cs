using System.Windows;
using System.Windows.Controls;

namespace NetSpeedTest.Helpers;

/// <summary>ContentControl that animates a visible page after its content changes.</summary>
public sealed class AnimatedContentControl : ContentControl
{
    private bool _hasPresented;
    private bool _pendingTransition;

    public AnimatedContentControl()
    {
        Loaded += OnLoaded;
        IsVisibleChanged += OnIsVisibleChanged;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _hasPresented = true;
        Opacity = 1;
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible && _pendingTransition)
            ScheduleTransition();
    }

    protected override void OnContentChanged(object oldContent, object newContent)
    {
        base.OnContentChanged(oldContent, newContent);
        if (!_hasPresented || newContent is null) return;
        _pendingTransition = true;
        ScheduleTransition();
    }

    private void ScheduleTransition()
    {
        if (!IsVisible) return;
        _pendingTransition = false;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,
            new Action(() => InteractionMotion.FadeSlideIn(this)));
    }
}
