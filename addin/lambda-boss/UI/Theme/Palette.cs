using System.Windows.Media;

namespace LambdaBoss.UI.Theming;

/// <summary>
///     One set of colours, by <see cref="ThemeKeys" /> key. Brushes are frozen, so any thread can
///     use them: the windows live on their own thread, and the formula bar on Excel's.
/// </summary>
internal sealed class Palette
{
    private readonly Dictionary<string, SolidColorBrush> _brushes = new();

    public Palette(bool isDark, IReadOnlyDictionary<string, string> colours)
    {
        IsDark = isDark;
        foreach (var pair in colours)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(pair.Value));
            brush.Freeze();
            _brushes[pair.Key] = brush;
        }
    }

    public bool IsDark { get; }

    public IReadOnlyDictionary<string, SolidColorBrush> Brushes => _brushes;
}
