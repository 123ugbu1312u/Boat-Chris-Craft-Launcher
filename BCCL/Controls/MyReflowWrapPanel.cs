using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace BCCL;

public sealed class MyReflowWrapPanel : WrapPanel
{
    private readonly Dictionary<UIElement, Vector> positions = new();
    private double previousWidth;

    public MyReflowWrapPanel()
    {
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) return;
            foreach (var child in positions.Keys)
            {
                if (child.RenderTransform is not TranslateTransform offset) continue;
                offset.BeginAnimation(TranslateTransform.XProperty, null);
                offset.BeginAnimation(TranslateTransform.YProperty, null);
                child.BeginAnimation(OpacityProperty, null);
            }
            positions.Clear();
        };
    }

    public bool AnimateReflow { get; set; } = true;

    protected override Size ArrangeOverride(Size finalSize)
    {
        var size = base.ArrangeOverride(finalSize);
        if (!AnimateReflow || !IsVisible) return size;

        var animate = finalSize.Width != previousWidth &&
                      ControlVisualHelpers.ShouldAnimate(this) && ModAnimation.aniSpeed < 10;
        previousWidth = finalSize.Width;
        foreach (UIElement child in InternalChildren)
        {
            if (child.Visibility != Visibility.Visible)
            {
                positions.Remove(child);
                continue;
            }

            var position = VisualTreeHelper.GetOffset(child);
            var hadPosition = positions.TryGetValue(child, out var previous);
            positions[child] = position;
            var delta = previous - position;
            if (animate && hadPosition && delta.LengthSquared > 0.25)
                AnimatePosition(child, delta);
        }
        return size;
    }

    protected override void OnVisualChildrenChanged(DependencyObject visualAdded, DependencyObject visualRemoved)
    {
        base.OnVisualChildrenChanged(visualAdded, visualRemoved);
        if (visualRemoved is UIElement child) positions.Remove(child);
    }

    private static void AnimatePosition(UIElement child, Vector delta)
    {
        if (child.RenderTransform is not TranslateTransform offset)
        {
            offset = new TranslateTransform();
            child.RenderTransform = offset;
        }

        var changesRow = Math.Abs(delta.Y) > 0.5;
        // Fade into the new row so a wrapping item does not sweep across the other buttons.
        offset.BeginAnimation(TranslateTransform.XProperty, Animate(changesRow ? 0 : offset.X + delta.X, 0));
        offset.BeginAnimation(TranslateTransform.YProperty, Animate(changesRow ? Math.Sign(delta.Y) * 6 : offset.Y, 0));
        if (changesRow)
        {
            var opacity = (double)child.GetAnimationBaseValue(OpacityProperty);
            var startOpacity = child.Opacity < opacity - 0.01 ? child.Opacity : opacity * 0.15;
            child.BeginAnimation(OpacityProperty, Animate(startOpacity, opacity));
        }
    }

    private static DoubleAnimation Animate(double from, double to) =>
        new(from, to, TimeSpan.FromMilliseconds(180 / ModAnimation.aniSpeed))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
}
