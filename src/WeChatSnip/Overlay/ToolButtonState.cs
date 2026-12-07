using System.Windows;

namespace WeChatSnip.Overlay;

/// <summary>
/// 工具栏按钮的「选中」状态。
///
/// 这些按钮是普通 Button（不是 ToggleButton / RadioButton），选中态之前靠后台代码直接改
/// <c>Background</c>，结果样式表里的鼠标悬停触发器会把它盖掉，选中按钮一悬停就「失去高亮」。
/// 改成附加属性后，选中态由 ControlTemplate 的 Trigger 统一表达，悬停、按下、选中三种
/// 状态的优先级就能在 XAML 里排清楚。
/// </summary>
public static class ToolButtonState
{
    public static readonly DependencyProperty IsActiveProperty =
        DependencyProperty.RegisterAttached(
            "IsActive",
            typeof(bool),
            typeof(ToolButtonState),
            new FrameworkPropertyMetadata(false));

    public static void SetIsActive(DependencyObject element, bool value) =>
        element.SetValue(IsActiveProperty, value);

    public static bool GetIsActive(DependencyObject element) =>
        (bool)element.GetValue(IsActiveProperty);
}
