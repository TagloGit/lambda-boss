using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace LambdaBoss.UI.Theming;

/// <summary>Attached properties the looks' control templates read.</summary>
public static class Ui
{
    /// <summary>What an empty text box says it is for.</summary>
    public static readonly DependencyProperty PlaceholderProperty = DependencyProperty.RegisterAttached(
        "Placeholder", typeof(string), typeof(Ui), new PropertyMetadata(""));

    public static string GetPlaceholder(DependencyObject o) => (string)o.GetValue(PlaceholderProperty);
    public static void SetPlaceholder(DependencyObject o, string value) => o.SetValue(PlaceholderProperty, value);

    /// <summary>The key that does what this button does.</summary>
    public static readonly DependencyProperty KeyProperty = DependencyProperty.RegisterAttached(
        "Key", typeof(string), typeof(Ui), new PropertyMetadata(""));

    public static string GetKey(DependencyObject o) => (string)o.GetValue(KeyProperty);
    public static void SetKey(DependencyObject o, string value) => o.SetValue(KeyProperty, value);

    /// <summary>A row's place in its list to the keys that run it; empty past the ninth.</summary>
    public static readonly IValueConverter RowDigit = new RowDigitConverter();

    public static string AltKey(int index) => index < 9 ? "Alt+" + (index + 1).ToString(CultureInfo.InvariantCulture) : "";

    private sealed class RowDigitConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            value is int i and < 9 ? AltKey(i) : "";

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }
}
