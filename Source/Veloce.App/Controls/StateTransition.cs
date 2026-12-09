using System;
using System.Windows;
using System.Windows.Media.Animation;

namespace Veloce.App.Controls;

public static class StateTransition
{
    public static readonly DependencyProperty OnChangeProperty = DependencyProperty.RegisterAttached("OnChange", typeof(object), typeof(StateTransition),
        new PropertyMetadata(null, (s, e) => { if (e.OldValue != null && e.NewValue != null && s is FrameworkElement el) FadeIn(el); }));
    public static object GetOnChange(DependencyObject element) => element.GetValue(OnChangeProperty);
    public static void SetOnChange(DependencyObject element, object value) => element.SetValue(OnChangeProperty, value);

    internal static void FadeIn(FrameworkElement element)
    {
        if (!element.IsVisible || !SystemParameters.ClientAreaAnimation || Window.GetWindow(element)?.WindowState == WindowState.Minimized) return;
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation { From = 0.65, To = 1, Duration = TimeSpan.FromMilliseconds(160), FillBehavior = FillBehavior.Stop });
    }
}
