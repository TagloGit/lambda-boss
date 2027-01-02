using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;

using LambdaBoss.Common;

namespace LambdaBoss.FormulaBar.Editor;

/// <summary>
///     The bar's fonts, colours and sizes, as the look in force has them (<see cref="BarLook" />). Code
///     that paints reads the properties each time. A control is given one with <see cref="Paint{T}" />
///     and its window calls <see cref="Attach" />, so it follows a change of look by itself. The look
///     changes only on the overlay's thread; any thread may read.
/// </summary>
internal static class FormulaBarTheme
{
    private const string Prefix = "Bar.";
    private const string ControlStyles = "/lambda-boss;component/UI/Theme/Controls.xaml";
    private const string BarStyles = "/lambda-boss;component/FormulaBar/Editor/BarControls.xaml";

    private static volatile BarLook _look = BarLook.Excel;

    // Styles belong to the thread that loads them, as the windows do.
    [ThreadStatic] private static Followers? _followers;

    // ---- the editor
    /// <summary>Excel's own bar: an editor with larger text needs a taller window. In no look does it change.</summary>
    public const double FontSize = BarLook.EditorFontSize;

    public static FontFamily Font => Get<FontFamily>();
    public static Brush Background => Get<Brush>();
    public static Brush Foreground => Get<Brush>();

    /// <summary>A formula that can't be edited here: another cell's spill.</summary>
    public static Brush SpilledForeground => Get<Brush>();
    public static Brush HelpForeground => Get<Brush>();
    public static Brush ReadOnlyBorder => Get<Brush>();
    public static Brush EditingBorder => Get<Brush>();
    public static Brush LineNumbers => Get<Brush>();
    public static Brush CurrentLine => Get<Brush>();
    public static Brush StatusBackground => Get<Brush>();
    public static Brush StatusForeground => Get<Brush>();
    public static Brush BracketMatch => Get<Brush>();
    public static Brush BracketLone => Get<Brush>();
    public static Brush ButtonForeground => Get<Brush>();

    /// <summary>The quiet Enter, Edit or Point at the right of the text.</summary>
    public static Brush ModeForeground => Get<Brush>();
    public static double ModeFontSize => Get<double>();

    /// <summary>Excel's own colours for the ranges a formula uses, in its order (read off the screen).</summary>
    public static readonly Brush[] Ranges =
        new[] { "#326AC7", "#C0353E", "#8157B7", "#007C20", "#B03E84", "#B64900", "#267392" }.Select(BarLook.Solid).ToArray();

    /// <summary>How strongly a range is tinted inside its outline.</summary>
    public const double RangeTint = 0.1;

    /// <summary>Text in a window that gives no colour of its own, and in the panels under the formula.</summary>
    public static Brush WindowText => Get<Brush>();
    public static Brush PanelText => Get<Brush>();

    /// <summary>In the argument tip and the options window.</summary>
    public static Brush PopupText => Get<Brush>();
    public static Brush FoldMarker => Get<Brush>();
    public static Brush FoldMarkerSelected => Get<Brush>();

    // ---- drawn in or behind the text
    public static Brush Ghost => Get<Brush>();
    public static Brush Problem => Get<Brush>();
    public static Brush ProblemBackground => Get<Brush>();
    public static Brush Evaluated => Get<Brush>();
    public static Brush ErrorOrigin => Get<Brush>();
    public static Pen Squiggle => Get<Pen>();
    public static Brush Occurrence => Get<Brush>();
    public static Pen OccurrenceEdge => Get<Pen>();
    public static Brush MapBackground => Get<Brush>();
    public static Brush MapInk => Get<Brush>();
    public static Brush MapView => Get<Brush>();
    public static Pen MapViewEdge => Get<Pen>();
    public static Brush StepperBackground => Get<Brush>();
    public static Brush StepperBorder => Get<Brush>();
    public static Brush StepperForeground => Get<Brush>();
    public static Brush StepperOff => Get<Brush>();
    public static CornerRadius StepperCorner => Get<CornerRadius>();
    public static Brush RenameBorder => Get<Brush>();

    /// <summary>A text box draws its selection over the text, this strongly.</summary>
    public static double BoxSelection => Get<double>();

    // ---- results and the debugger
    public static double SmallFontSize => Get<double>();
    public static double MetaFontSize => Get<double>();
    public static double TinyFontSize => Get<double>();
    public static double CardRowHeight => Get<double>();
    public static double CardCellMaxWidth => Get<double>();
    public static double NearMaxWidth => Get<double>();
    public static double SideWidth => Get<double>();

    /// <summary>The results under the formula scroll from this height on.</summary>
    public static double CardsHeight => Get<double>();
    public const double PanelHeight = 190;
    public static Brush CardBackground => Get<Brush>();
    public static Brush CardBorder => Get<Brush>();
    public static Brush CardPinned => Get<Brush>();
    public static Brush CardHeader => Get<Brush>();
    public static Brush CardMuted => Get<Brush>();
    public static Brush CardError => Get<Brush>();
    public static Brush CardBoolean => Get<Brush>();
    public static Brush CardGridLine => Get<Brush>();
    public static Brush CardLink => Get<Brush>();

    // ---- syntax
    public static Brush Function => Get<Brush>();
    public static Brush Reference => Get<Brush>();
    public static Brush DefinedName => Get<Brush>();
    public static Brush LetName => Get<Brush>();
    public static Brush String => Get<Brush>();
    public static Brush Number => Get<Brush>();
    public static Brush Error => Get<Brush>();

    // ---- the key sheet
    public static Brush SheetBorder => Get<Brush>();
    public static Brush SheetMuted => Get<Brush>();
    public static double SheetTextWidth => Get<double>();
    public static double SheetHeight => Get<double>();

    // ---- the options window
    public static double OptionsWidth => Get<double>();
    public const double OptionsHeight = 600;
    public static double OptionsChoiceWidth => Get<double>();
    public static double OptionsGroupFontSize => Get<double>();

    /// <summary>The least room for editing at a narrow cell.</summary>
    public const double CellEditMinWidth = 320;

    // ---- the completion list and the argument tip
    public static FontFamily ListFont => Get<FontFamily>();
    public static double ListFontSize => Get<double>();
    public static double ListWidth => Get<double>();
    public const int ListRows = 10;
    public static double TipWidth => Get<double>();
    public static Brush ListBorder => Get<Brush>();
    public static Brush ListSelected => Get<Brush>();
    public static Brush ListDetail => Get<Brush>();
    public static Brush ListKind => Get<Brush>();
    public static Brush ListThumb => Get<Brush>();
    public static Brush TipBackground => Get<Brush>();
    public static Brush ListTable => Get<Brush>();
    public static Brush ListLetName => Get<Brush>();
    public static Brush ListFunction => Get<Brush>();
    public static Brush ListName => Get<Brush>();
    public static Brush ListValue => Get<Brush>();
    public static Brush ListSheet => Get<Brush>();

    /// <summary>A completion item's colour, the one it has in the text.</summary>
    public static Brush BrushFor(Assist.CompletionKind kind) => kind switch
    {
        Assist.CompletionKind.LetName or Assist.CompletionKind.LambdaParameter => ListLetName,
        Assist.CompletionKind.Native => ListFunction,
        Assist.CompletionKind.WorkbookLambda or Assist.CompletionKind.WorkbookName => ListName,
        Assist.CompletionKind.Value => ListValue,
        Assist.CompletionKind.Table or Assist.CompletionKind.TableColumn or Assist.CompletionKind.TablePart => ListTable,
        Assist.CompletionKind.Sheet => ListSheet,
        _ => ListDetail
    };

    /// <summary>The foreground for a span, or null to leave the default.</summary>
    public static Brush? BrushFor(FormulaSpan span) =>
        span.Kind != FormulaSpanKind.Bracket ? BrushFor(span.Kind)
        : span.Depth == 0 ? null
        : span.Depth < 0 ? Error
        : _look.Brackets[(span.Depth - 1) % _look.Brackets.Count];

    /// <summary>The foreground for a kind of span, or null to leave the default.</summary>
    public static Brush? BrushFor(FormulaSpanKind kind) => kind switch
    {
        FormulaSpanKind.Function => Function,
        FormulaSpanKind.Reference => Reference,
        FormulaSpanKind.DefinedName => DefinedName,
        FormulaSpanKind.LetName => LetName,
        FormulaSpanKind.String => String,
        FormulaSpanKind.Number or FormulaSpanKind.Boolean or FormulaSpanKind.Array => Number,
        FormulaSpanKind.Error => Error,
        _ => null
    };

    private static T Get<T>([CallerMemberName] string name = "") => (T)_look.Values[name];

    // ------------------------------------------------------------ following the look

    /// <summary>The look in force.</summary>
    public static BarLook Look => _look;

    /// <summary>The styles the looks give controls, for one asked for by name; null in Excel's white.</summary>
    public static ResourceDictionary? Styles => _look.Controls is null ? null : Mine.Styles;

    /// <summary>
    ///     Puts <paramref name="look" /> in force and repaints what is attached. False when it's the one
    ///     already there. The overlay's thread.
    /// </summary>
    public static bool Use(BarLook look)
    {
        if (_look.IsSameAs(look))
            return false;
        _look = look;
        Mine.Repaint();
        return true;
    }

    /// <summary>
    ///     Gives <paramref name="root" /> and all in it the look's values, now and after each change; with
    ///     <paramref name="controls" /> also the theme's own buttons, boxes and scroll bars, when a look has
    ///     them. <paramref name="changed" /> then does what values alone can't. Not for anything that holds
    ///     the editor: new templates there would take the keyboard from it.
    /// </summary>
    public static T Attach<T>(T root, bool controls = false, Action? changed = null) where T : FrameworkElement
    {
        Mine.Add(root, controls, changed);
        return root;
    }

    /// <summary>
    ///     Gives an element's property one of the values above, by name (<c>nameof</c>), to follow. It
    ///     must be in a tree with an attached root.
    /// </summary>
    public static T Paint<T>(this T element, DependencyProperty property, string name) where T : DependencyObject
    {
        if (element is FrameworkElement e)
            e.SetResourceReference(property, Prefix + name);
        else if (element is FrameworkContentElement c)
            c.SetResourceReference(property, Prefix + name);
        return element;
    }

    private static Followers Mine => _followers ??= new Followers();

    /// <summary>What one thread's windows have attached, and the dictionaries they share.</summary>
    private sealed class Followers
    {
        private sealed class Follower
        {
            public bool Controls;
            public Action? Changed;
            public readonly List<ResourceDictionary> Given = new();
        }

        private readonly List<WeakReference<FrameworkElement>> _roots = new();
        private readonly ConditionalWeakTable<FrameworkElement, Follower> _followers = new();
        private BarLook? _for;
        private ResourceDictionary _values = new();
        private ResourceDictionary? _styles;
        private bool _stylesFailed;

        public ResourceDictionary? Styles
        {
            get
            {
                if (_styles is not null || _stylesFailed)
                    return _styles;
                try
                {
                    var both = new ResourceDictionary();
                    foreach (var path in new[] { ControlStyles, BarStyles })
                        both.MergedDictionaries.Add((ResourceDictionary)Application.LoadComponent(new Uri(path, UriKind.Relative)));
                    _styles = both;
                }
                catch (Exception ex)
                {
                    _stylesFailed = true; // Windows' own controls will do
                    Logger.Error("FormulaBar/look styles", ex);
                }

                return _styles;
            }
        }

        public void Add(FrameworkElement root, bool controls, Action? changed)
        {
            _followers.Remove(root);
            var follower = new Follower { Controls = controls, Changed = changed };
            _followers.Add(root, follower);
            _roots.RemoveAll(w => !w.TryGetTarget(out var e) || ReferenceEquals(e, root));
            _roots.Add(new WeakReference<FrameworkElement>(root));
            Give(root, follower);
        }

        public void Repaint()
        {
            var live = new List<(FrameworkElement Root, Follower Follower)>();
            _roots.RemoveAll(w => !w.TryGetTarget(out _));
            foreach (var weak in _roots)
                if (weak.TryGetTarget(out var root) && _followers.TryGetValue(root, out var follower))
                    live.Add((root, follower));
            foreach (var (root, follower) in live)
                Give(root, follower);
            foreach (var (_, follower) in live)
            {
                try
                {
                    follower.Changed?.Invoke();
                }
                catch (Exception ex)
                {
                    Logger.Error("FormulaBar/look", ex);
                }
            }
        }

        private void Give(FrameworkElement root, Follower follower)
        {
            if (!ReferenceEquals(_for, _look))
            {
                _for = _look;
                _values = new ResourceDictionary();
                foreach (var pair in _look.Values)
                    _values[Prefix + pair.Key] = pair.Value;
                foreach (var pair in _look.Controls ?? new Dictionary<string, object>())
                    _values[pair.Key] = pair.Value;
            }

            var merged = root.Resources.MergedDictionaries;
            var before = follower.Given.ToList();
            follower.Given.Clear();
            follower.Given.Add(_values);
            if (follower.Controls && FormulaBarTheme.Styles is { } styles)
                follower.Given.Add(styles);
            // The new ones first, so nothing is ever without its value.
            foreach (var dictionary in follower.Given.Where(d => !before.Contains(d)))
                merged.Add(dictionary);
            foreach (var dictionary in before.Where(d => !follower.Given.Contains(d)))
                merged.Remove(dictionary);
        }
    }
}
