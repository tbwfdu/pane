using Microsoft.UI.Xaml;

namespace WindowSill.App.Views;

/// <summary>Small functions for x:Bind (compiled bindings call them directly, no converter objects).</summary>
public static class Ui
{
    public static Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    public static Visibility Hide(bool value) => value ? Visibility.Collapsed : Visibility.Visible;
    public static Visibility ShowText(string? text) => string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    public static Visibility ShowObject(object? o) => o is null ? Visibility.Collapsed : Visibility.Visible;
    public static bool Not(bool value) => !value;
    public static bool HasText(string? text) => !string.IsNullOrEmpty(text);
    public static bool HasTextAndIdle(string? a, string? b, bool busy) => !busy && !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b);
}
