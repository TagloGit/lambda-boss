using System.Collections;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

using LambdaBoss.Commands;
using LambdaBoss.Tests;
using LambdaBoss.UI;

namespace LambdaBoss.Gallery;

/// <summary>One photograph: a window made with sample data, and what to do to it before the shutter.</summary>
internal sealed record Shot(string Name, Func<Window> Open, Action<Window>? Prepare = null);

/// <summary>
///     Every window with short, long and overflowing content. All the data is made up.
/// </summary>
internal static class Samples
{
    public static IReadOnlyList<Shot> All { get; } = new List<Shot>
    {
        new("popup-commands", () => Popup(), w => Labels(w)),
        new("popup-commands-filtered", () => Popup(), w => Type(w, "SearchBox", "na")),
        new("popup-commands-none", () => Popup(), w => Type(w, "SearchBox", "zzz")),
        new("popup-library", () => Popup(stale: true), w => Call(w, "ShowLibraries")),
        new("popup-search", () => Popup(), w =>
        {
            Call(w, "ShowLibraries");
            Type(w, "SearchBox", "path");
        }),
        new("popup-prefix", () => Popup(), w =>
        {
            Call(w, "ShowLibraries");
            Call(w, "BeginLoad", true);
        }),
        new("settings", () => new SettingsWindow()),
        new("settings-labs", () => new SettingsWindow(), w => Tab(w, "tab-labs")),
        new("settings-sources", () => new SettingsWindow(), w => Tab(w, "tab-sources")),
        new("settings-popup", () => new SettingsWindow(), w => Tab(w, "tab-general")),
        new("settings-end", () => new SettingsWindow(), ScrollToEnd),
        new("gather-short", () => Gather(ShortCells(), "D5", false)),
        new("gather-long", () => Gather(LongCells(), "K20", true), w => Type(w, "LambdaNameBox", "ticketTotal")),
        new("gather-overflow", () => Gather(OverflowCells(), "T40", true), w =>
        {
            var rows = List(w, "BindingsList").Items.Cast<GatherRowVm>().ToList();
            rows[1].Include = false;
            rows = List(w, "BindingsList").Items.Cast<GatherRowVm>().ToList();
            var step = rows.FirstOrDefault(r => r.CanToggleRole && r.IsStep && r.Include);
            if (step != null)
                step.IsStep = false;
            rows = List(w, "BindingsList").Items.Cast<GatherRowVm>().ToList();
            rows[0].Name = "not a name";
            Type(w, "LambdaNameBox", "SUM");
        }),
        new("let-short", () => Let("=LET(price, B5, qty, C5, price * qty)")),
        new("let-long", () => Let(
            "=LET(grid, B5:K14, start, M4, goal, M5, walls, \"#\", maxSteps, 400, allow_diagonal, FALSE, "
            + "label_for_the_answer_cell, \"Shortest path length from start to goal\", "
            + "costs, IF(grid = walls, 1E+9, 1), total, SUM(costs), total + maxSteps)"), w =>
        {
            Type(w, "LambdaNameBox", "shortestPath");
            var rows = List(w, "InputsList").Items.Cast<LetInputRow>().ToList();
            rows[3].IsOptional = true;
            rows[4].IsOptional = true;
            rows[5].Keep = false;
        }),
        new("let-state", () => Let(StateStep, state: true), w => Type(w, "LambdaNameBox", "robotStep")),
        new("let-error", () => Let("=LET(price, B5, qty, C5, price * qty)"), w => Type(w, "LambdaNameBox", "A1")),
        new("refactor-short", () => Refactor("=B5*C5*(1-$F$2)")),
        new("refactor-long", () => Refactor(
            "=IFERROR(SUMIFS(Sales[Amount],Sales[Region],$B5,Sales[Month],C$4)/SUMIFS(Sales[Amount],Sales[Region],$B5),0)"
            + "+XLOOKUP($B5,Rates!$A$2:$A$60,Rates!$D$2:$D$60,0)*tax_rate+INDEX($H$5:$M$40,MATCH($B5,$G$5:$G$40,0),MATCH(C$4,$H$4:$M$4,0))")),
        new("unnest-short", () => Unnest("=ROUND(SUM(B5:B20)/COUNT(B5:B20),2)")),
        new("unnest-long", () => Unnest(
            "=TEXTJOIN(\", \",TRUE,SORT(UNIQUE(FILTER(TRIM(MID(SUBSTITUTE(B5,\",\",REPT(\" \",99)),SEQUENCE(20)*99-98,99)),"
            + "LEN(TRIM(MID(SUBSTITUTE(B5,\",\",REPT(\" \",99)),SEQUENCE(20)*99-98,99)))>0))))")),
        new("state-short", () => State(Fold("n"))),
        new("state-long", () => State(Fold("x", "y", "facing", "fuel", "moves", "visited_squares", "last_instruction", "st"),
            "The Loops library isn't loaded: Save loads it, with no prefix.")),
        new("state-new", () => State(null)),
        new("state-typed", () => State(Fold("n")), w => Walk.Down<TextBox>(w).First(t => t.Text.Length == 0 && t.Name.Length == 0).Text = "count"),
        new("state-error", () => State(Fold("n")), w => Walk.Down<TextBox>(w).First(t => t.Text.Length == 0 && t.Name.Length == 0).Text = "a1"),
        new("names-define", () => NameBox(new FakeNames(FakeNames.Kind.Define))),
        new("names-taken", () => NameBox(new FakeNames(FakeNames.Kind.Taken))),
        new("names-list", () => NameBox(new FakeNames(FakeNames.Kind.List))),
        new("check-ok", () => Check("=SUM(B5:B20)")),
        new("check-bracket", () => Check("=IF(SUM(B5:B20)>10,ROUND(AVERAGE(C5:C20,2),0)")),
        new("check-many", () => Check(
            "=LET(total, SUM(Sales[Amount]), rate, VLOKUP(B5, $H$5:$J$40, 3, 0), unused, 12,\n    share, total / SUMM(C5:C20),\n"
            + "    IF(share > 0.5, \"high\", IF(share > 0.25, \"mid\", \"low\"))) + undefined_name * 2")),
        new("example-toast", () => Example("ShowToast")),
        new("example-prompt", () => Example("ShowPrompt"))
    };

    // ------------------------------------------------------------ windows

    private static Window Popup(bool stale = false)
    {
        var popup = new LambdaPopup();
        var provider = new LibraryProvider(new[] { new RepoConfig { Url = RepoConfig.HomeRepoUrl } },
            new System.Net.Http.HttpClient { Timeout = TimeSpan.FromMilliseconds(1) });
        var libraries = provider.GetLibrariesAsync().GetAwaiter().GetResult();
        var lambdas = provider.GetAllLambdasAsync().GetAwaiter().GetResult();
        var loaded = new List<ScannedLibrary>();
        if (stale)
        {
            foreach (var l in libraries.Where(l => l.Library != null).Take(4))
            {
                var scanned = new ScannedLibrary { RepoUrl = l.RepoConfig.Url, LibraryName = l.FolderName, Prefix = "" };
                foreach (var (name, formula) in l.Library!.LoadWithPrefix(""))
                    scanned.Lambdas[name] = loaded.Count == 1 && scanned.Lambdas.Count < 3 ? "=1" : formula;
                loaded.Add(scanned);
            }
        }

        popup.SetData(libraries, lambdas, loaded);
        popup.ResetAndShow();
        popup.ShowIdleStatus();
        return popup;
    }

    private static StubCellSource ShortCells() => new StubCellSource()
        .WithLabel("B4", "Price").WithLabel("C4", "Quantity").WithLabel("D4", "Total")
        .WithLiteral("B5").WithLiteral("C5")
        .WithFormula("D5", "=B5*C5");

    private static StubCellSource LongCells()
    {
        var s = new StubCellSource();
        var labels = new[] { "Zone from", "Zone to", "Age", "Peak", "Distance", "Base fare", "Discount", "Surcharge", "Capped", "Total" };
        for (var i = 0; i < labels.Length; i++)
            s.WithLabel($"{(char)('B' + i)}19", labels[i]);
        foreach (var c in "BCDE")
            s.WithLiteral($"{c}20");
        return s
            .WithFormula("F20", "=ABS(C20-B20)+1")
            .WithFormula("G20", "=XLOOKUP(F20,$N$5:$N$14,$O$5:$O$14)")
            .WithFormula("H20", "=IF(D20<16,0.5,IF(D20>=65,0.3,0))")
            .WithFormula("I20", "=IF(E20=\"Y\",G20*0.25,0)")
            .WithFormula("J20", "=MIN(G20*(1-H20)+I20,$Q$2)")
            .WithFormula("K20", "=ROUND(J20,2)");
    }

    private static StubCellSource OverflowCells()
    {
        var s = new StubCellSource();
        s.WithLabel("B39", "The instruction list as it was typed on the level sheet").WithLiteral("B40");
        s.WithLabel("C39", "Starting position").WithLiteral("C40");
        s.WithFormula("D40", "=MID(B40,SEQUENCE(LEN(B40)),1)").WithSpill("D40", 30, 1).WithLabel("D39", "Letters");
        var prior = "D40#";
        for (var i = 0; i < 14; i++)
        {
            var col = (char)('E' + i);
            s.WithLabel($"{col}39", $"Intermediate result number {i + 1}");
            s.WithFormula($"{col}40", $"=IFERROR(SUM(--({prior}=\"F\"))*{i + 2}+COUNTA($W${i + 5}:$X${i + 25})-SUMPRODUCT(D41:D44,ROW(D41:D44)),0)+C40");
            prior = $"{col}40";
        }

        return s.WithFormula("S40", $"={prior}*2+D42").WithLabel("S39", "Before rounding")
            .WithFormula("T40", "=ROUND(S40,2)&\" points after \"&LEN(B40)&\" instructions\"");
    }

    private static Window Gather(StubCellSource source, string sinkAddress, bool next)
    {
        var column = 0;
        var i = 0;
        for (; char.IsLetter(sinkAddress[i]); i++)
            column = column * 26 + sinkAddress[i] - 'A' + 1;
        var sink = new CellRef("Sheet1", column, int.Parse(sinkAddress.Substring(i)));
        var options = new GatherOptions(next);
        var selection = new[] { sink };
        var result = GatherEngine.Gather(sink, selection, source, options)
                     ?? throw new InvalidOperationException("nothing to gather");
        if (result.Diagnostic != null)
            throw new InvalidOperationException(result.Diagnostic.Message);
        return new GatherWindow(result, rows => GatherEngine.Recompute(sink, selection, source, rows, options), next,
            valueOf: cells => GatherValues.Describe(cells, source, (_, r, c) => new CellValues(Numbers(r, c))));

        static object?[,] Numbers(int rows, int columns)
        {
            var values = new object?[rows, columns];
            for (var r = 0; r < rows; r++)
                for (var c = 0; c < columns; c++)
                    values[r, c] = 4.0 + 3 * r + c;
            return values;
        }
    }

    private const string StateStep =
        "=LET(a, SetVars(\"p\", I266, \"b\", I267), v, I268, p, GetVar(a, \"p\"), b, GetVar(a, \"b\"), "
        + "nextP, p + IF(b > 0, SWITCH(v, \"F\", 1, \"B\", -1, 0)), nextB, MEDIAN(0, 6, IF(v = \"C\", b + 2, b - 1)), "
        + "SetVars(\"p\", nextP, \"b\", nextB))";

    private static Window Let(string formula, bool state = false)
    {
        var parsed = LetParser.Parse(formula);
        return new LetToLambdaWindow(parsed, n => n == "taken" ? "=LAMBDA(x,x)" : null,
            state ? StateStepParser.TryParse(parsed) : null);
    }

    private sealed class Names : IWorkbookContext
    {
        public IReadOnlyDictionary<string, string> WorkbookNames { get; } =
            new Dictionary<string, string> { ["tax_rate"] = "=Sheet1!$F$2" };
    }

    private static Window Refactor(string formula)
    {
        var names = new Names();
        return new RefactorToLetWindow(RefactorEngine.Refactor(formula, "Sheet1", names),
            rows => RefactorEngine.Recompute(formula, "Sheet1", rows, names));
    }

    private static Window Unnest(string formula) =>
        new UnnestToLetWindow(UnnestEngine.Unnest(formula), rows => UnnestEngine.Recompute(formula, rows));

    private static string Fold(params string[] keys)
    {
        string Each(Func<string, string> f) => string.Join(", ", keys.Select(f));
        return "=REDUCE(SetVars(" + Each(k => $"\"{k}\", 0") + "), SEQUENCE(20), LAMBDA(a, v, LET(\n    "
               + string.Join("\n    ", keys.Select(k => $"{k}, GetVar(a, \"{k}\"),")) + "\n    spare, v * 2,\n    "
               + string.Join("\n    ", keys.Select(k => $"next_{k}, {k} + v,"))
               + "\n    SetVars(" + Each(k => $"\"{k}\", next_{k}") + ")\n)))";
    }

    private static Window State(string? formula, string? note = null)
    {
        var folds = new List<StateFoldKind>();
        var engine = formula == null
            ? StateEngine.New("")
            : StateEngines.Read(formula, _ => null, folds).Engine ?? throw new InvalidOperationException("not a state engine");
        return new StateWindow(engine, folds, _ => null, k => k.Name, note);
    }

    private static Window NameBox(INameBoxModel model)
    {
        var ctor = typeof(NameBoxWindow).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance)[0];
        return (Window)ctor.Invoke(new object[] { IntPtr.Zero, model });
    }

    private static Window Check(string formula)
    {
        var names = new FormulaNameContext();
        names.Tables["Sales"] = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Amount" };
        var ctor = typeof(CheckFormulaWindow).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance)[0];
        return (Window)ctor.Invoke(new object?[]
        {
            IntPtr.Zero, FormulaChecker.Check(formula, names), "Sheet1!D5", DateTime.UtcNow,
            new FixTarget(false, IntPtr.Zero, "Book1", "Sheet1", "D5")
        });
    }

    private static Window Example(string method)
    {
        const string formula = "=SUM(--(GROUPBY(C20:C40,D20:D40,SUM)>0.09))";
        var at = formula.IndexOf("0.09", StringComparison.Ordinal);
        var finding = new ExampleLiteralFinding(at, 4, "0.09", 18, 6, "F18",
            "0.09 is F18, the example row's threshold. Point at F20 instead, so each row reads its own.", "the example row");
        var request = new ExampleCheckRequest(formula, 20, 7, Array.Empty<int>(), Array.Empty<int>());
        var where = new CheckedWrite("G20:G39", "Level 4", 20, 7, 20, 1, IntPtr.Zero);
        var findings = new List<ExampleCheckFinding> { new(request, finding) };
        var m = typeof(ExampleCheckWindow).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Static)!;
        m.Invoke(null, method == "ShowToast"
            ? new object?[] { where, findings, "Ctrl+Shift+C", null, null }
            : new object?[] { where, findings, "Ctrl+Shift+C" });
        var open = (IList)typeof(ExampleCheckWindow).GetField("Open", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null);
        return (Window)open[open.Count - 1]!;
    }

    // ------------------------------------------------------------ hands

    private static void Labels(Window w) => w.Activate();

    private static ItemsControl List(Window w, string name) => (ItemsControl)w.FindName(name);

    private static void Type(Window w, string box, string text)
    {
        var target = (TextBox)w.FindName(box);
        target.Focus();
        target.Text = text;
        target.CaretIndex = text.Length;
        w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private static void Call(Window w, string method, params object[] args) =>
        w.GetType().GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(w, args);

    private static void Tab(Window w, string id)
    {
        foreach (var tab in Walk.Down<RadioButton>(w).Where(t => System.Windows.Automation.AutomationProperties.GetAutomationId(t) == id))
            tab.IsChecked = true;
    }

    private static void ScrollToEnd(Window w)
    {
        foreach (var s in Walk.Down<ScrollViewer>(w).Where(s => s.ScrollableHeight > 0))
            s.ScrollToEnd();
    }
}

/// <summary>The naming box's three faces.</summary>
internal sealed class FakeNames : INameBoxModel
{
    public enum Kind
    {
        Define,
        Taken,
        List
    }

    private readonly Kind _kind;

    public FakeNames(Kind kind) => _kind = kind;

    public string Header => _kind == Kind.List ? "Names" : "Name";
    public string Seed => _kind switch { Kind.Define => "instructions", Kind.Taken => "costs", _ => "" };

    public NameBoxView View(string text) => _kind switch
    {
        Kind.Define => new NameBoxView("= Sheet1!$B$5#   (spill)", null, null, null, true,
            "Enter: define · Tab: fixed range · Ctrl+Enter: sheet"),
        Kind.Taken => new NameBoxView("= Sheet1!$C$5:$C$24   (fixed range)",
            "Stops short of its data: C25:C31 hold values too.", null,
            "costs is taken: =Sheet1!$C$5:$C$14. Enter replaces.", true,
            "Enter: replace · Tab: column to the end · Ctrl+Enter: sheet"),
        _ => new NameBoxView(null, null, null, null, true, "Enter: rename · Alt+N: Excel's Name Manager · Esc: close",
            Enumerable.Range(1, 18).Select(i => new NameBoxListItem(
                i % 5 == 0 ? $"a_rather_long_defined_name_{i}   =Sheet1!$A${i}:$Z${i + 40}" : $"name_{i}   =Sheet1!$B${i}", i % 7 == 0)).ToList(), 2)
    };

    public bool Cycle(int step) => false;
    public NameBoxOutcome Commit(string text, bool alternate) => NameBoxOutcome.Stay;
    public bool MoveList(int step) => false;
    public bool Alt(string key) => false;

#pragma warning disable CS0067
    public event Action? Changed;
#pragma warning restore CS0067
}
