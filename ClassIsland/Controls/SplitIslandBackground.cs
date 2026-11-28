using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ClassIsland.Controls;

/// <summary>
/// 分体岛中单个组件的背景。自身不参与布局测量，宽度变化时按原主界面大岛的动画方式平滑过渡。
/// </summary>
public class SplitIslandBackground : FrameworkElement
{
    public static readonly DependencyProperty BackgroundProperty = DependencyProperty.Register(
        nameof(Background), typeof(Brush), typeof(SplitIslandBackground),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush? Background
    {
        get => (Brush?)GetValue(BackgroundProperty);
        set => SetValue(BackgroundProperty, value);
    }

    public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.Register(
        nameof(CornerRadius), typeof(CornerRadius), typeof(SplitIslandBackground),
        new FrameworkPropertyMetadata(new CornerRadius(0), FrameworkPropertyMetadataOptions.AffectsRender));

    public CornerRadius CornerRadius
    {
        get => (CornerRadius)GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    public static readonly DependencyProperty IslandSpacingProperty = DependencyProperty.Register(
        nameof(IslandSpacing), typeof(double), typeof(SplitIslandBackground),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>
    /// 相邻小岛之间的水平间距。背景会在组件区域内左右各缩进该值的一半。
    /// </summary>
    public double IslandSpacing
    {
        get => (double)GetValue(IslandSpacingProperty);
        set => SetValue(IslandSpacingProperty, value);
    }

    public static readonly DependencyProperty BackgroundWidthProperty = DependencyProperty.Register(
        nameof(BackgroundWidth), typeof(double), typeof(SplitIslandBackground),
        new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsRender));

    private double BackgroundWidth
    {
        get => (double)GetValue(BackgroundWidthProperty);
        set => SetValue(BackgroundWidthProperty, value);
    }

    public SplitIslandBackground()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
    }

    /// <summary>
    /// 背景只负责绘制，不参与组件行的宽度计算。
    /// </summary>
    protected override Size MeasureOverride(Size availableSize)
    {
        return new Size(0, 0);
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);

        var target = Math.Max(0, sizeInfo.NewSize.Width - IslandSpacing);
        if (sizeInfo.PreviousSize.Width <= 0 || double.IsNaN(BackgroundWidth))
        {
            BackgroundWidth = target;
            return;
        }

        if (Math.Abs(target - BackgroundWidth) < 0.5)
        {
            return;
        }

        var growing = target > BackgroundWidth;
        var animation = new DoubleAnimation
        {
            From = BackgroundWidth,
            To = target,
            Duration = new Duration(TimeSpan.FromMilliseconds(growing ? 600 : 800)),
            EasingFunction = new BackEase
            {
                EasingMode = EasingMode.EaseOut,
                Amplitude = growing ? 0.4 : 0.2
            }
        };
        BeginAnimation(BackgroundWidthProperty, animation);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);

        var height = ActualHeight;
        var width = double.IsNaN(BackgroundWidth)
            ? Math.Max(0, ActualWidth - IslandSpacing)
            : Math.Min(BackgroundWidth, ActualWidth);
        if (Background == null || width <= 0 || height <= 0)
        {
            return;
        }

        var radius = Math.Min(CornerRadius.TopLeft, Math.Min(height / 2, width / 2));
        var x = (ActualWidth - width) / 2;
        drawingContext.DrawRoundedRectangle(Background, null, new Rect(x, 0, width, height), radius, radius);
    }
}
