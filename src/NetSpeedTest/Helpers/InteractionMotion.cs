using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace NetSpeedTest.Helpers;

/// <summary>
/// Shared, intentionally small interaction motion.  It gives mouse, keyboard and
/// selection changes the same press/release feedback without changing commands or
/// selection state.  The system client-area animation preference is the single
/// switch for all motion in the application.
/// </summary>
public static class InteractionMotion
{
    private static readonly ConditionalWeakTable<UIElement, State> States = new();

    public static readonly DependencyProperty IsEnabledProperty =
        DependencyProperty.RegisterAttached(
            "IsEnabled",
            typeof(bool),
            typeof(InteractionMotion),
            new PropertyMetadata(false, OnIsEnabledChanged));

    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);

    public static readonly DependencyProperty AnimateOnLoadedProperty =
        DependencyProperty.RegisterAttached(
            "AnimateOnLoaded",
            typeof(bool),
            typeof(InteractionMotion),
            new PropertyMetadata(false, OnAnimateOnLoadedChanged));

    public static void SetAnimateOnLoaded(DependencyObject element, bool value) => element.SetValue(AnimateOnLoadedProperty, value);

    public static bool GetAnimateOnLoaded(DependencyObject element) => (bool)element.GetValue(AnimateOnLoadedProperty);

    public static readonly TimeSpan PressDuration = TimeSpan.FromMilliseconds(80);
    public static readonly TimeSpan ReleaseDuration = TimeSpan.FromMilliseconds(150);
    public static readonly TimeSpan SelectionDuration = TimeSpan.FromMilliseconds(180);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element) return;
        if ((bool)e.NewValue)
            States.Add(element, new State(element));
        else if (States.TryGetValue(element, out var state))
        {
            state.Dispose();
            States.Remove(element);
        }
    }

    private static void OnAnimateOnLoadedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element) return;
        if ((bool)e.NewValue)
            element.Loaded += OnLoaded;
        else
            element.Loaded -= OnLoaded;
    }

    private static void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is Window window && window.Content is UIElement content)
            FadeSlideIn(content, 10);
    }

    internal static void FadeSlideIn(UIElement element, double offset = 8)
    {
        if (!SystemParameters.ClientAreaAnimation || !element.IsVisible)
        {
            element.Opacity = 1;
            if (element.RenderTransform is TranslateTransform translate)
                translate.Y = 0;
            return;
        }

        var transform = EnsureTranslate(element);
        element.Opacity = 1;
        transform.Y = 0;
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation
        {
            From = 0,
            To = 1,
            Duration = new Duration(ReleaseDuration),
            EasingFunction = Ease,
            FillBehavior = FillBehavior.Stop
        });
        transform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation
        {
            From = offset,
            To = 0,
            Duration = new Duration(ReleaseDuration),
            EasingFunction = Ease,
            FillBehavior = FillBehavior.Stop
        });
    }

    internal static void AnimateWidth(FrameworkElement element, double target, TimeSpan duration)
    {
        var from = element.ActualWidth > 0 ? element.ActualWidth : element.Width;
        if (!SystemParameters.ClientAreaAnimation || double.IsNaN(from) || from == target)
        {
            element.Width = target;
            return;
        }

        // Set the base value first.  FillBehavior.Stop then releases the animation
        // to the intended final width and never steals a later layout calculation.
        element.Width = target;
        element.BeginAnimation(FrameworkElement.WidthProperty, new DoubleAnimation
        {
            From = from,
            To = target,
            Duration = new Duration(duration),
            EasingFunction = Ease,
            FillBehavior = FillBehavior.Stop
        });
    }

    private static readonly CubicEase Ease = new() { EasingMode = EasingMode.EaseOut };

    private static TranslateTransform EnsureTranslate(UIElement element)
    {
        if (element.RenderTransform is TranslateTransform existing) return existing;
        var transform = new TranslateTransform();
        if (element.RenderTransform is not null && element.RenderTransform != Transform.Identity)
        {
            var group = new TransformGroup();
            group.Children.Add(element.RenderTransform);
            group.Children.Add(transform);
            element.RenderTransform = group;
        }
        else
            element.RenderTransform = transform;
        element.RenderTransformOrigin = new Point(0.5, 0.5);
        return transform;
    }

    private static ScaleTransform EnsureScale(UIElement element, ref Transform? originalTransform)
    {
        if (element.RenderTransform is ScaleTransform existing) return existing;
        originalTransform ??= element.RenderTransform;
        var transform = new ScaleTransform(1, 1);
        if (element.RenderTransform is not null && element.RenderTransform != Transform.Identity)
        {
            var group = new TransformGroup();
            group.Children.Add(element.RenderTransform);
            group.Children.Add(transform);
            element.RenderTransform = group;
        }
        else
            element.RenderTransform = transform;
        element.RenderTransformOrigin = new Point(0.5, 0.5);
        return transform;
    }

    private sealed class State : IDisposable
    {
        private readonly UIElement _element;
        private Transform? _originalTransform;
        private ScaleTransform? _scale;

        public State(UIElement element)
        {
            _element = element;
            element.MouseEnter += OnMouseEnter;
            element.MouseLeave += OnMouseLeave;
            element.PreviewMouseDown += OnMouseDown;
            element.PreviewMouseUp += OnMouseUp;
            element.PreviewKeyDown += OnKeyDown;
            element.PreviewKeyUp += OnKeyUp;
            if (element is Selector selector)
                selector.SelectionChanged += OnSelectionChanged;
            if (element is ToggleButton toggle)
            {
                toggle.Checked += OnChecked;
                toggle.Unchecked += OnChecked;
            }
        }

        private void OnMouseEnter(object sender, MouseEventArgs e) => AnimateScale(1.01, ReleaseDuration);

        private void OnMouseLeave(object sender, MouseEventArgs e)
        {
            if (!_element.IsMouseCaptured) AnimateScale(1, ReleaseDuration);
        }

        private void OnMouseDown(object sender, MouseButtonEventArgs e) => AnimateScale(0.97, PressDuration);

        private void OnMouseUp(object sender, MouseButtonEventArgs e) => AnimateScale(_element.IsMouseOver ? 1.01 : 1, ReleaseDuration);

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key is Key.Enter or Key.Space) AnimateScale(0.97, PressDuration);
        }

        private void OnKeyUp(object sender, KeyEventArgs e)
        {
            if (e.Key is Key.Enter or Key.Space) AnimateScale(1, ReleaseDuration);
        }

        private void OnSelectionChanged(object sender, SelectionChangedEventArgs e) => Pulse();

        private void OnChecked(object? sender, RoutedEventArgs e) => Pulse();

        private void Pulse()
        {
            if (!SystemParameters.ClientAreaAnimation || !_element.IsVisible) return;
            var scale = GetScale();
            scale.ScaleX = scale.ScaleY = 1;
            var animation = new DoubleAnimationUsingKeyFrames
            {
                Duration = new Duration(SelectionDuration),
                FillBehavior = FillBehavior.Stop
            };
            animation.KeyFrames.Add(new EasingDoubleKeyFrame(1.025, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(75)), Ease));
            animation.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(SelectionDuration), Ease));
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, animation);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, animation);
        }

        private void AnimateScale(double target, TimeSpan duration)
        {
            if (!SystemParameters.ClientAreaAnimation || !_element.IsVisible) return;
            var scale = GetScale();
            var from = scale.ScaleX;
            scale.ScaleX = scale.ScaleY = target;
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation
            {
                From = from,
                To = target,
                Duration = new Duration(duration),
                EasingFunction = Ease,
                FillBehavior = FillBehavior.Stop
            });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation
            {
                From = from,
                To = target,
                Duration = new Duration(duration),
                EasingFunction = Ease,
                FillBehavior = FillBehavior.Stop
            });
        }

        private ScaleTransform GetScale() => _scale ??= EnsureScale(_element, ref _originalTransform);

        public void Dispose()
        {
            _element.MouseEnter -= OnMouseEnter;
            _element.MouseLeave -= OnMouseLeave;
            _element.PreviewMouseDown -= OnMouseDown;
            _element.PreviewMouseUp -= OnMouseUp;
            _element.PreviewKeyDown -= OnKeyDown;
            _element.PreviewKeyUp -= OnKeyUp;
            if (_element is Selector selector)
                selector.SelectionChanged -= OnSelectionChanged;
            if (_element is ToggleButton toggle)
            {
                toggle.Checked -= OnChecked;
                toggle.Unchecked -= OnChecked;
            }
            _element.BeginAnimation(UIElement.OpacityProperty, null);
            _scale?.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _scale?.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _element.RenderTransform = _originalTransform ?? Transform.Identity;
        }
    }
}
