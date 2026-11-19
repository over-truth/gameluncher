using System.Reflection;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;

namespace GameLauncher;

public static class HandCursor
{
    public static readonly DependencyProperty EnabledProperty =
        DependencyProperty.RegisterAttached("Enabled", typeof(bool), typeof(HandCursor), new PropertyMetadata(false, OnChanged));

    private static readonly PropertyInfo? CursorProperty =
        typeof(UIElement).GetProperty("ProtectedCursor", BindingFlags.Instance | BindingFlags.NonPublic);

    public static void SetEnabled(DependencyObject element, bool value) => element.SetValue(EnabledProperty, value);

    public static bool GetEnabled(DependencyObject element) => (bool)element.GetValue(EnabledProperty);

    public static void Apply(UIElement element)
    {
        var cursor = InputSystemCursor.Create(InputSystemCursorShape.Hand);
        CursorProperty?.SetValue(element, cursor);
        element.PointerEntered += (_, _) => CursorProperty?.SetValue(element, cursor);
    }

    private static void OnChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is UIElement element && args.NewValue is true)
            Apply(element);
    }
}
