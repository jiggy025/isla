using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;

namespace Isla.Island;

/// <summary>
/// Morphs the pill between sizes with a slight spring (BackEase overshoots a
/// little, then settles), like the iPhone island. Animations only run during a
/// change, so an idle island costs no CPU/GPU.
/// </summary>
public static class IslandAnimator
{
    private static readonly Duration ResizeDuration = TimeSpan.FromMilliseconds(280);
    private static readonly Duration FadeDuration = TimeSpan.FromMilliseconds(150);

    /// <param name="content">The content to fade in once the pill has its new size.</param>
    /// <param name="animate">False when Windows' "Animation effects" setting is off.</param>
    public static void AnimateTo(Border pill, UIElement content, PillLayout target, bool animate)
    {
        // CornerRadius can't be animated directly. Growing: round first so corners
        // don't look square mid-grow. Shrinking: keep the big radius until the end.
        var growing = target.Height > pill.ActualHeight;
        if (growing || !animate)
        {
            pill.CornerRadius = target.Radius;
        }

        if (!animate)
        {
            // Remove any held animation values, then set final values directly.
            pill.BeginAnimation(FrameworkElement.WidthProperty, null);
            pill.BeginAnimation(FrameworkElement.HeightProperty, null);
            pill.BeginAnimation(FrameworkElement.MarginProperty, null);
            content.BeginAnimation(UIElement.OpacityProperty, null);
            pill.Width = target.Width;
            pill.Height = target.Height;
            pill.Margin = new Thickness(0, target.Top, 0, 0);
            content.Opacity = 1;
            return;
        }

        var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.3 };

        var height = new DoubleAnimation(target.Height, ResizeDuration) { EasingFunction = ease };
        height.Completed += (_, _) =>
        {
            pill.CornerRadius = target.Radius;
            content.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, FadeDuration));
        };

        content.BeginAnimation(UIElement.OpacityProperty, null);
        content.Opacity = 0;

        // Without a "From", each animation starts from the current (possibly
        // mid-animation) value, so quick repeated clicks stay smooth.
        pill.BeginAnimation(FrameworkElement.WidthProperty, new DoubleAnimation(target.Width, ResizeDuration) { EasingFunction = ease });
        pill.BeginAnimation(FrameworkElement.HeightProperty, height);
        pill.BeginAnimation(FrameworkElement.MarginProperty,
            new ThicknessAnimation(new Thickness(0, target.Top, 0, 0), ResizeDuration) { EasingFunction = ease });
    }
}
