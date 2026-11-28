using System.Windows;

namespace ClassIsland.Core.Controls.StickerControl;

/// <summary>
/// 表情包控件。可以在禁用彩蛋时自动切换到替代图标。
/// </summary>
public class StickerControl : IconControl.IconControl
{
    /// <summary>
    /// 彩蛋是否已经禁用
    /// </summary>
    public const bool IsEasterEggDisabled = false;

    public static readonly DependencyProperty StickerToolTipProperty = DependencyProperty.Register(
        nameof(StickerToolTip), typeof(object), typeof(StickerControl), new PropertyMetadata(default(object)));

    public object? StickerToolTip
    {
        get { return (object)GetValue(StickerToolTipProperty); }
        set { SetValue(StickerToolTipProperty, value); }
    }
}