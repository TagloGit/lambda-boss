using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

using LambdaBoss.FormulaBar.Editor;
using LambdaBoss.FormulaBar.Options;
using LambdaBoss.UI.Theming;

using Xunit;

namespace LambdaBoss.Tests;

/// <summary>The formula bar in each look: as it was without one, and readable in every other.</summary>
[Collection("Settings.Current")] // the look is one for all threads, and the tests there that open an overlay set it
public class BarLookTests
{
    private static IEnumerable<(string Name, BarLook Look)> Dressed() =>
        from look in Looks.All.Where(l => !l.IsClassic)
        from colours in new[] { (Id: "light", Dark: false, Extra: (Palette?)null), (Id: "dark", Dark: true, Extra: (Palette?)null) }
            .Concat(Looks.Extra.Select(e => (Id: e.Id, Dark: e.Palette.IsDark, Extra: (Palette?)e.Palette)))
        select ($"{look.Id} {colours.Id}", BarLook.For(Options(look, colours.Dark, colours.Extra), follow: true));

    private static LookOptions Options(Look look, bool dark, Palette? extra = null, double text = 1, string font = "Consolas") =>
        new(look, dark, text, 1, font, null, true, Colouring: extra);

    [Fact]
    public void WithoutALook_EveryColourAndSizeIsExcelsWhite()
    {
        var before = new Dictionary<string, string>
        {
            ["Background"] = "#FFFFFFFF", ["Foreground"] = "#FF1F1F1F", ["SpilledForeground"] = "#FF8E8E8E", ["HelpForeground"] = "#FF6A6A6A",
            ["ReadOnlyBorder"] = "#FFD4D4D4", ["EditingBorder"] = "#FF217346", ["LineNumbers"] = "#FFA0A0A0", ["CurrentLine"] = "#FFF2F7F4",
            ["StatusBackground"] = "#FFFDECEA", ["StatusForeground"] = "#FFA4262C", ["BracketMatch"] = "#FFC8DCF5", ["BracketLone"] = "#FFF8C4C4",
            ["ButtonForeground"] = "#FF808080", ["ModeForeground"] = "#FF8E8E8E", ["ModeFontSize"] = "10", ["WindowText"] = SystemColors.ControlTextBrush.ToString(), ["PanelText"] = "#FF000000",
            ["PopupText"] = "#FF1F1F1F", ["FoldMarker"] = "#FF808080", ["FoldMarkerSelected"] = "#FF000000",
            ["CardBackground"] = "#FFFAFAFA", ["CardBorder"] = "#FFC8C8C8", ["CardPinned"] = "#FF217346", ["CardHeader"] = "#FF404040",
            ["CardMuted"] = "#FF707070", ["CardError"] = "#FFC00000", ["CardBoolean"] = "#FF0033B3", ["CardGridLine"] = "#FFE6E6E6",
            ["CardLink"] = "#FF0B5CAD",
            ["Function"] = "#FF0033B3", ["Reference"] = "#FFB35C00", ["DefinedName"] = "#FF007A7A", ["LetName"] = "#FF7A3E9D",
            ["String"] = "#FFA31515", ["Number"] = "#FF098658", ["Error"] = "#FFD00000",
            ["ListLetName"] = "#FF7A3E9D", ["ListFunction"] = "#FF0033B3", ["ListName"] = "#FF007A7A", ["ListValue"] = "#FF098658",
            ["ListSheet"] = "#FFB35C00", ["ListTable"] = "#FF1E8449", ["ListBorder"] = "#FFC6C6C6", ["ListSelected"] = "#FFD5E8DC",
            ["ListDetail"] = "#FF707070", ["ListKind"] = "#FF9A9A9A", ["ListThumb"] = "#FFC8C8C8", ["TipBackground"] = "#FFFBFBF4",
            ["Ghost"] = "#FF8E8E8E", ["Problem"] = "#FFC00000", ["ProblemBackground"] = "#FFFDE2E2", ["Evaluated"] = "#559CC3E6",
            ["ErrorOrigin"] = "#40E83B3B", ["Squiggle"] = "#FFD00000", ["Occurrence"] = "#40F0B020", ["OccurrenceEdge"] = "#C0D09010",
            ["MapBackground"] = "#14808080", ["MapInk"] = "#90606070", ["MapView"] = "#283070D0", ["MapViewEdge"] = "#903070D0",
            ["StepperBackground"] = "#FFE8F1EC", ["StepperBorder"] = "#FF9CC3AD", ["StepperForeground"] = "#FF217346", ["StepperOff"] = "#FF999999",
            ["RenameBorder"] = "#FF3070D0", ["BoxSelection"] = "0.4", ["SheetBorder"] = "#FF808080", ["SheetMuted"] = "#FF808080",
            ["Font"] = "Consolas", ["ListFont"] = "Segoe UI",
            ["SmallFontSize"] = "11", ["MetaFontSize"] = "10.5", ["TinyFontSize"] = "10", ["ListFontSize"] = "12", ["OptionsGroupFontSize"] = "14",
            ["CardRowHeight"] = "17", ["CardCellMaxWidth"] = "140", ["NearMaxWidth"] = "560", ["SideWidth"] = "300",
            ["ListWidth"] = "620", ["TipWidth"] = "760", ["OptionsWidth"] = "620", ["OptionsChoiceWidth"] = "230",
            ["CardsHeight"] = "300", ["SheetTextWidth"] = "460", ["SheetHeight"] = "520", ["StepperCorner"] = "3,3,3,3"
        };
        var now = BarLook.Excel.Values.ToDictionary(p => p.Key, p => Text(p.Value));
        Assert.Equal(before.OrderBy(p => p.Key), now.OrderBy(p => p.Key));
        Assert.Equal(new[] { "#FFC0392B", "#FF7B3FC4", "#FF1E8449", "#FFB06000", "#FF006DB3", "#FFB02A7C" }, BarLook.Excel.Brackets.Select(Text));
        Assert.Null(BarLook.Excel.Controls);
        Assert.Equal(1, BarLook.Excel.TextScale);
        Assert.Equal(0.55, BarLook.Excel.OldCardOpacity);

        static string Text(object value) => value switch
        {
            Pen pen => pen.Brush.ToString(),
            double d => d.ToString(System.Globalization.CultureInfo.InvariantCulture),
            _ => value.ToString()
        };
    }

    [Fact]
    public void TheSwitchOffTheClassicLookAndTheOptibacksAllGiveExcelsWhite()
    {
        var settings = new Settings { Look = "arena", TextSize = "larger", CodeFont = "Courier New" };
        Assert.Same(BarLook.Excel, BarLook.For(LookOptions.From(settings), follow: true));
        Assert.Same(BarLook.Excel, BarLook.For(Options(Looks.Classic, true, text: 1.3, font: "Courier New"), follow: true));
        Assert.Same(BarLook.Excel, BarLook.For(Options(Looks.Arena, true), follow: false));
        Assert.NotSame(BarLook.Excel, BarLook.For(Options(Looks.Arena, true), follow: true));
    }

    [Fact]
    public void EveryLookGivesEveryValue()
    {
        var names = typeof(FormulaBarTheme).GetProperties(BindingFlags.Public | BindingFlags.Static)
            .Where(p => p.PropertyType != typeof(BarLook) && p.PropertyType != typeof(ResourceDictionary)).ToList();
        foreach (var (name, look) in Dressed().Append(("Excel", BarLook.Excel)))
        {
            Assert.Equal(names.Select(p => p.Name).OrderBy(n => n), look.Values.Keys.OrderBy(n => n));
            foreach (var p in names)
                Assert.True(p.PropertyType.IsInstanceOfType(look.Values[p.Name]), $"{name}: {p.Name}");
            Assert.All(look.Values.Values.OfType<Freezable>().Concat(look.Brackets), f => Assert.True(f.IsFrozen));
        }
    }

    [Fact]
    public void TextCanBeReadInEveryLook()
    {
        var formula = new[] { "Foreground", "SpilledForeground", "Ghost", "Function", "Reference", "DefinedName", "LetName", "String", "Number", "Error" };
        var behind = new[] { "Background", "CurrentLine", "BracketMatch", "BracketLone" };
        var pairs = new List<(string Text, string On)>();
        void Each(string[] texts, params string[] backs) => pairs.AddRange(from t in texts from b in backs select (t, b));
        Each(formula, behind);
        Each(new[] { "LineNumbers", "ModeForeground", "FoldMarkerSelected" }, "Background", "CurrentLine");
        Each(new[] { "ButtonForeground", "HelpForeground", "PopupText", "WindowText", "CardLink", "SheetMuted", "StatusForeground", "PanelText" }, "Background");
        Each(new[] { "StatusForeground", "CardLink" }, "StatusBackground");
        Each(new[] { "PanelText", "CardLink" }, "CurrentLine");
        Each(new[] { "CardHeader", "CardMuted", "CardError", "CardBoolean", "CardLink", "CardPinned", "WindowText", "PanelText" }, "CardBackground");
        Each(new[] { "ListLetName", "ListFunction", "ListName", "ListValue", "ListSheet", "ListTable", "ListDetail", "ListKind" }, "Background", "ListSelected");
        Each(new[] { "PopupText", "ListDetail" }, "TipBackground");
        Each(new[] { "Problem" }, "ProblemBackground");
        Each(new[] { "StepperForeground", "StepperOff" }, "StepperBackground");

        var faint = new List<string>();
        foreach (var (name, look) in Dressed())
        {
            Color Of(string key) => ((SolidColorBrush)look.Values[key]).Color;
            void Check(string what, Color text, Color on)
            {
                if (BarLook.Contrast(text, on) < BarLook.LeastContrast)
                    faint.Add($"{name}: {what} is {BarLook.Contrast(text, on):0.00}");
            }

            // And the same selected.
            var selection = ((SolidColorBrush)look.Selection).Color;
            void OnIt(string what, Color text, Color on)
            {
                Check(what, text, on);
                Check(what + ", selected", text, BarLook.Over(selection, on));
            }

            foreach (var (text, on) in pairs)
                Check($"{text} on {on}", Of(text), Of(on));
            // A mark is see-through: over the page, the current line and a bracket's own colour.
            var colours = formula.Append("FoldMarker").Select(f => (f, Of(f))).Concat(look.Brackets.Select((b, i) => ($"bracket {i + 1}", ((SolidColorBrush)b).Color))).ToList();
            foreach (var (what, colour) in colours)
                foreach (var on in behind)
                {
                    OnIt($"{what} on {on}", colour, Of(on));
                    foreach (var mark in new[] { "Evaluated", "ErrorOrigin", "Occurrence" })
                        OnIt($"{what} on {mark} over {on}", colour, BarLook.Over(Of(mark), Of(on)));
                }

            // The theme's own controls, where the bar puts them.
            Color Theme(string key) => ((SolidColorBrush)look.Controls![key]).Color;
            Check("button text", Theme(ThemeKeys.Text), Theme(ThemeKeys.Button));
            Check("chosen preset", Theme(ThemeKeys.OnAccent), Theme(ThemeKeys.Accent));
            Check("table text on the step", Of("PanelText"), Theme(ThemeKeys.Selection));
            Check("table text under the pointer", Of("PanelText"), Theme(ThemeKeys.Hover));
            Check("a menu item that is off", Of("CardMuted"), Theme(ThemeKeys.Surface));
            Check("menu keys", Theme(ThemeKeys.Muted), Theme(ThemeKeys.Surface));
            // WPF draws a text box's selection over its text.
            var chosen = Theme(ThemeKeys.FocusBorder);
            chosen.A = (byte)(255 * (double)look.Values["BoxSelection"]);
            Check("text selected in a box", BarLook.Over(chosen, Theme(ThemeKeys.Text)), BarLook.Over(chosen, Theme(ThemeKeys.Field)));
            Assert.Equal(1, look.OldCardOpacity);
            Check("menu keys on the chosen row", Theme(ThemeKeys.Muted), Theme(ThemeKeys.Selection));
        }

        Assert.True(faint.Count == 0, string.Join("\n", faint.Take(40)));
    }

    [Fact]
    public void AChoiceReadsAsItsLabel() => Assert.Equal("Excel's white", new BarChoice("excel", "Excel's white").ToString());

    [Fact]
    public void WithoutALook_SelectedTextCanBeRead_AndTheSelectionSeen()
    {
        var look = BarLook.Excel;
        Color Of(string key) => ((SolidColorBrush)look.Values[key]).Color;
        var selection = ((SolidColorBrush)look.Selection).Color;
        Assert.Equal(255, selection.A);
        foreach (var name in new[] { "Foreground", "Function", "Reference", "DefinedName", "LetName", "String", "Number", "Error" })
            Assert.True(BarLook.Contrast(Of(name), selection) >= BarLook.LeastContrast, $"{name}: {BarLook.Contrast(Of(name), selection):0.00}");
        foreach (var on in new[] { Colors.White, selection })
        {
            foreach (var bracket in look.Brackets.Select(b => ((SolidColorBrush)b).Color))
                Assert.True(BarLook.Contrast(bracket, on) >= BarLook.LeastContrast, $"{bracket} on {on}: {BarLook.Contrast(bracket, on):0.00}");
            // Grey on purpose, and clearly paler than the formula.
            foreach (var name in new[] { "SpilledForeground", "Ghost" })
                Assert.InRange(BarLook.Contrast(Of(name), on), 3, 4);
        }

        var edge = ((SolidColorBrush)look.SelectionEdge.Brush).Color;
        var plain = new[] { "Background", "CurrentLine", "BracketMatch", "BracketLone", "ProblemBackground" }.Select(Of).ToList();
        foreach (var on in plain.Concat(from m in new[] { "Evaluated", "ErrorOrigin", "Occurrence" } from p in plain select BarLook.Over(Of(m), p)).Append(selection))
            Assert.True(BarLook.Contrast(edge, on) >= 3, $"edge on {on}: {BarLook.Contrast(edge, on):0.00}");
    }

    /// <summary>The editor's own style turns selected text that has no colour of its own white.</summary>
    [Fact]
    public void SelectedText_KeepsItsColour() => OnWindowThread(() =>
    {
        var editor = new ICSharpCode.AvalonEdit.TextEditor { Text = "=a,b" };
        var window = new Window { Content = editor, Width = 300, Height = 100, ShowInTaskbar = false, ShowActivated = false, WindowStyle = WindowStyle.None };
        try
        {
            FormulaBarOverlay.DressSelection(editor);
            window.Show();
            window.UpdateLayout();
            Assert.Null(editor.TextArea.SelectionForeground);
            Assert.Same(BarLook.Excel.Selection, editor.TextArea.SelectionBrush);
            Color Comma() => ((SolidColorBrush)editor.TextArea.TextView.GetOrConstructVisualLine(editor.Document.Lines[0]).Elements
                .First(e => e.RelativeTextOffset + e.DocumentLength > 2).TextRunProperties.ForegroundBrush).Color;
            var before = Comma();
            editor.SelectAll();
            editor.TextArea.TextView.Redraw();
            Assert.Equal(before, Comma());
        }
        finally
        {
            window.Close();
        }
    });

    /// <summary>The Palette look's accent is near black or near white: its selection has a colour of its own.</summary>
    [Fact]
    public void SelectedText_HasTheThemesColourForIt()
    {
        foreach (var dark in new[] { false, true })
        {
            var options = Options(Looks.Palette, dark);
            var wanted = ((SolidColorBrush)ThemeValues.For(options)[(int)ThemeSurface.Editor].Resources[ThemeKeys.TextSelection]).Color;
            var look = BarLook.For(options, follow: true);
            Assert.Equal(wanted, ((SolidColorBrush)look.SelectionEdge.Brush).Color);
            var fill = ((SolidColorBrush)look.Selection).Color;
            Assert.Equal((wanted.R, wanted.G, wanted.B), (fill.R, fill.G, fill.B));
        }
    }

    [Fact]
    public void TextSizeAndFontFollowTheLook()
    {
        var look = BarLook.For(Options(Looks.Excel, false, text: 1.3, font: "Courier New"), follow: true);
        Assert.Equal(1.3, look.TextScale);
        Assert.Equal(11 * 1.3, (double)look.Values[nameof(FormulaBarTheme.SmallFontSize)], 6);
        Assert.Equal(17 * 1.3, (double)look.Values[nameof(FormulaBarTheme.CardRowHeight)], 6);
        Assert.StartsWith("Courier New", look.Values[nameof(FormulaBarTheme.Font)].ToString());
        Assert.True(look.IsSameAs(BarLook.For(Options(Looks.Excel, false, text: 1.3, font: "Courier New"), follow: true)));
        Assert.False(look.IsSameAs(BarLook.For(Options(Looks.Excel, true, text: 1.3, font: "Courier New"), follow: true)));
        Assert.False(BarLook.Excel.IsSameAs(look));
    }

    [Fact]
    public void AChangeOfLook_ReachesWhatIsAttached_AndGoesBack() => OnWindowThread(() =>
    {
        var text = new TextBlock().Paint(TextBlock.ForegroundProperty, nameof(FormulaBarTheme.PanelText));
        var tabs = new TabControl { Items = { new TabItem { Header = "a", Content = new TextBox { Text = "b" } } } };
        var list = new ListView { View = new GridView { Columns = { new GridViewColumn { Header = "h" } } }, ItemsSource = new[] { "x" } };
        var root = new Border { Child = new StackPanel { Children = { text, tabs, list, new Button { Content = "c" }, new ComboBox() } } };
        var changes = 0;
        FormulaBarTheme.Attach(root, controls: true, changed: () => changes++);
        Assert.Equal(Brushes.Black.Color, ((SolidColorBrush)text.Foreground).Color);
        var windowsTemplate = tabs.Template;
        try
        {
            var arena = BarLook.For(Options(Looks.Arena, true), follow: true);
            Assert.True(FormulaBarTheme.Use(arena));
            Assert.False(FormulaBarTheme.Use(BarLook.For(Options(Looks.Arena, true), follow: true)));
            Assert.Equal(1, changes);
            Assert.Same(arena.Values[nameof(FormulaBarTheme.PanelText)], text.Foreground);
            Assert.NotNull(FormulaBarTheme.Styles);
            Assert.NotNull(FormulaBarTheme.Styles!["Bar.Preset"]);
            Assert.NotNull(FormulaBarTheme.Styles!["Bar.StepRow"]);
            root.Measure(new Size(500, 500));
            root.Arrange(new Rect(0, 0, 500, 500));
            root.UpdateLayout();
            Assert.NotSame(windowsTemplate, tabs.Template);
        }
        finally
        {
            FormulaBarTheme.Use(BarLook.Excel);
        }

        Assert.Equal(2, changes);
        Assert.Null(FormulaBarTheme.Styles);
        Assert.Equal(Brushes.Black.Color, ((SolidColorBrush)text.Foreground).Color);
        Assert.Same(windowsTemplate, tabs.Template);
        Assert.Single(root.Resources.MergedDictionaries);
    });

    private static void OnWindowThread(Action test)
    {
        Exception? failed = null;
        var thread = new Thread(() =>
        {
            try
            {
                test();
            }
            catch (Exception ex)
            {
                failed = ex;
            }
            finally
            {
                System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failed is not null)
            throw new InvalidOperationException(failed.Message, failed);
    }
}
