using LambdaBoss.FormulaBar.Assist;
using LambdaBoss.FormulaBar.Text;
using Xunit;

namespace LambdaBoss.Tests;

/// <summary>Typing in the formula bar (#543): the completion list, the argument tip, brackets and editing keys.</summary>
public class FormulaBarTypingTests
{
    private static readonly AssistCatalog Book = MakeBook();

    private static AssistCatalog MakeBook()
    {
        var names = AssistNames.From(
            new[] { ("rate", "=Sheet1!$B$1"), ("unit_cost", "=Sheet1!$C$1"), ("array.BIROW", "=LAMBDA(array, [fn], array)") },
            new[] { "Sales" });
        names.Columns["Sales"] = new[] { "Region", "Amount", "Unit price", "Cost #1", "A,B" };
        names.CurrentTable = "Sales";
        names.Sheets.AddRange(new[] { "Input", "My Sheet", "AB12" });
        return new AssistCatalog(names, _ => null, () => new[] { "lb.BIROW", "lb.FARELOOK" });
    }

    // "|" is the caret.
    private static (string Text, int Caret) At(string marked) => (marked.Replace("|", ""), marked.IndexOf('|'));

    private static CompletionSpot? Spot(string marked, AssistCatalog? catalog = null)
    {
        var (text, caret) = At(marked);
        catalog ??= Book;
        return CompletionSpots.At(FormulaScan.Scan(text), caret, catalog, new CompletionSource(catalog).AnyStartsWith, chaining: true);
    }

    private static IReadOnlyList<CompletionItem> Items(string marked, AssistCatalog? catalog = null) =>
        Spot(marked, catalog) is { } spot
            ? new CompletionSource(catalog ?? Book).Match(FormulaScan.Scan(At(marked).Text), spot)
            : Array.Empty<CompletionItem>();

    private static bool Opens(string marked) => Spot(marked) is { } spot && CompletionSource.OpensByItself(spot, Items(marked));

    private static string Accepted(string marked, string item, bool brackets = true)
    {
        var (text, caret) = At(marked);
        var edit = CompletionSource.Accept(text, caret, Spot(marked)!, Items(marked).First(i => i.Text == item), brackets);
        return (text.Substring(0, edit.Start) + edit.Insert + text.Substring(edit.Start + edit.Length)).Insert(edit.Caret, "|");
    }

    // ------------------------------------------------------------ when the list opens

    [Theory]
    [InlineData("=S|")]
    [InlineData("=SUM(A1:A3)+x|")]
    [InlineData("=LET(total, 5, qty, to|")]
    [InlineData("=LET(total, 5, t|")]      // a use of total, or a new name: the formula's own names show
    [InlineData("=XLOOKUP(a, b, c, , |")]  // match_mode's values, before anything is typed
    [InlineData("=Sales[|")]
    [InlineData("=Sales[@|")]
    [InlineData("='My|")]
    [InlineData("=LET(a, 1, FIL|")]
    public void List_Opens(string marked) => Assert.True(Opens(marked));

    [Theory]
    [InlineData("=A1|")]
    [InlineData("=SUM(AB12|")]
    [InlineData("=\"to|")]
    [InlineData("=12|")]
    [InlineData("=LET(to|")]               // a new LET name
    [InlineData("=LET(a, 1, su|")]         // maybe one
    [InlineData("=LET(a, 1, su|, 3, a)")]  // one
    [InlineData("=LAMBDA(su|")]
    [InlineData("=REDUCE(0, A1:A3, LAMBDA(a, su|")]
    [InlineData("=Sheet1!A|")]
    [InlineData("=A:A|")]
    [InlineData("=SUM(A1:B|")]
    [InlineData("=#N|")]
    [InlineData("=SU|M(1)")]               // inside a word
    [InlineData("text|")]
    public void List_StaysShut(string marked) => Assert.False(Opens(marked));

    // ------------------------------------------------------------ what it offers, in what order

    [Fact]
    public void List_FormulasOwnNamesFirst_ThenPrefix_ThenLaterWords()
    {
        var items = Items("=LET(cost_base, 5, x, cost|").Select(i => i.Text).ToList();
        Assert.Equal("cost_base", items[0]);
        Assert.Contains("unit_cost", items);
        items = Items("=SUM(cou|").Select(i => i.Text).ToList();
        Assert.StartsWith("COU", items[0]);
        Assert.True(items.IndexOf("COUNT") < items.IndexOf("COUPDAYBS"));
    }

    [Fact]
    public void List_ExactSpellingFirst() => Assert.Equal("ROUND", Items("=round|")[0].Text);

    [Fact]
    public void List_UsedInTheFormulaComesFirst()
    {
        Assert.NotEqual("SUMSQ", Items("=SUM|")[1].Text);
        Assert.Equal("SUMSQ", Items("=SUMSQ(1)+SU|")[0].Text);
    }

    [Fact]
    public void List_ANameOfYourOwnHidesTheFunctionSpelledSo()
    {
        var rate = Assert.Single(Items("=A1*rat|"), i => i.Text.Equals("rate", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(CompletionKind.WorkbookName, rate.Kind);
    }

    [Fact]
    public void List_LoadedLibraryLambda_IsOfferedOnce()
    {
        Assert.Equal(new[] { "array.BIROW" }, Items("=BIRO|").Select(i => i.Text));
        Assert.Equal(new[] { "lb.FARELOOK" }, Items("=FARELO|").Select(i => i.Text));
    }

    [Fact]
    public void List_FixedValues_WithMeanings()
    {
        var items = Items("=XLOOKUP(a, b, c, , |");
        Assert.Equal("0", items[0].Text);
        Assert.Contains("-1", items.Select(i => i.Text));
        Assert.All(items.Where(i => i.Kind == CompletionKind.Value), i => Assert.NotEqual("", i.Detail));
        Assert.Equal(new[] { "-1" }, Items("=XLOOKUP(a, b, c, , -|").Select(i => i.Text));
    }

    [Fact]
    public void List_TableParts()
    {
        var all = Items("=Sales[|").Select(i => i.Text).ToList();
        Assert.Equal("Region", all[0]);
        Assert.Contains("@", all);
        Assert.Contains("#Headers", all);
        Assert.Equal(new[] { "#Headers" }, Items("=Sales[#He|").Select(i => i.Text));
        Assert.DoesNotContain("#All", Items("=[@|").Select(i => i.Text));
        Assert.Equal("Amount", Items("=[@Am|")[0].Text);
        Assert.Empty(Items("=Other[|"));
    }

    // ------------------------------------------------------------ accepting

    [Theory]
    [InlineData("=ROU|", "ROUND", "=ROUND(|)")]
    [InlineData("=XLOxx|(a)", "XLOOKUP", null)]
    [InlineData("=XLO|(a)", "XLOOKUP", "=XLOOKUP(|a)")]
    [InlineData("=SUM(ROU|)", "ROUND", "=SUM(ROUND(|))")]
    [InlineData("=TODA|", "TODAY", "=TODAY()|")]
    [InlineData("=LET(total_cost, 5, to|*2)", "total_cost", "=LET(total_cost, 5, total_cost|*2)")]
    [InlineData("=My|", "My Sheet", "='My Sheet'!|")]
    [InlineData("='My|", "My Sheet", "='My Sheet'!|")]
    [InlineData("=Inp|", "Input", "=Input!|")]
    [InlineData("=Sales[Am|", "Amount", "=Sales[Amount]|")]
    [InlineData("=Sales[Am|]", "Amount", "=Sales[Amount|]")]
    [InlineData("=Sales[@Un|", "Unit price", "=Sales[@[Unit price]]|")]
    [InlineData("=Sales[Cost|", "Cost #1", "=Sales[[Cost '#1]]|")]
    [InlineData("=Sales[[#Headers],[Am|", "Amount", "=Sales[[#Headers],[Amount]|")]
    [InlineData("=SUM(Sales[|)", "Region", "=SUM(Sales[Region]|)")]
    public void Accept_PutsTheCaretWhereTypingGoesOn(string marked, string item, string? expected)
    {
        if (expected is null)
            Assert.DoesNotContain(Items(marked), i => i.Text == item);
        else
            Assert.Equal(expected, Accepted(marked, item));
    }

    [Fact]
    public void Accept_WithoutAutoBrackets_OnlyOpens()
    {
        Assert.Equal("=ROUND(|", Accepted("=ROU|", "ROUND", brackets: false));
        Assert.Equal("=Sales[Amount|", Accepted("=Sales[Am|", "Amount", brackets: false));
    }

    [Fact]
    public void Enter_NeverHoldsUpAFinishedWord()
    {
        CompletionItem Item(string marked, string name) => Items(marked).First(i => i.Text == name);
        Assert.False(CompletionSource.EnterAccepts(Spot("=LET(total, 5, total|")!, Item("=LET(total, 5, total|", "total"), moved: false));
        Assert.True(CompletionSource.EnterAccepts(Spot("=ROU|")!, Item("=ROU|", "ROUND"), moved: false));
        Assert.False(CompletionSource.EnterAccepts(Spot("=XLOOKUP(a,b,c,,|")!, Items("=XLOOKUP(a,b,c,,|")[0], moved: false));
        Assert.True(CompletionSource.EnterAccepts(Spot("=XLOOKUP(a,b,c,,|")!, Items("=XLOOKUP(a,b,c,,|")[1], moved: true));
    }

    // ------------------------------------------------------------ the argument tip

    private static string? Tip(string marked)
    {
        var (text, caret) = At(marked);
        return ArgumentTip.At(FormulaScan.Scan(text), caret, Book)?.Key.TrimEnd('\n');
    }

    [Theory]
    [InlineData("=ROUND(|", "ROUND(<number>, num_digits)")]
    [InlineData("=ROUND(SUM(1), |", "ROUND(number, <num_digits>)")]
    [InlineData("=IF(a, |", "IF(logical_test, <value_if_true>, [value_if_false])")]
    [InlineData("=LET(qty, |", "LET(qty, <value of qty>, next name or result)")]
    [InlineData("=LET(qty, 2, |", "LET(…, <next name, or the result>)")]
    [InlineData("=REDUCE(0, A1:A3, LAMBDA(|", "LAMBDA(<accumulator>, value, calculation)")]
    [InlineData("=REDUCE(0, A1:A3, LAMBDA(a, v, |", "LAMBDA(a (accumulator), v (value), <calculation>)")]
    [InlineData("=NOSUCH(|", null)]
    [InlineData("=1+|", null)]
    public void Tip_ShowsTheArgumentAtTheCaret(string marked, string? expected) => Assert.Equal(expected, Tip(marked));

    [Fact]
    public void Tip_RepeatingArguments_FollowTheCaret() => Assert.Contains("<[number6]>", Tip("=SUM(1,2,3,4,5,|"));

    // ------------------------------------------------------------ brackets

    /// <summary>Types each character as the editor does.</summary>
    private static string Typed(string marked, string keys)
    {
        var (text, caret) = At(marked);
        foreach (var c in keys)
        {
            var edit = AutoBrackets.Type(text, caret, 0, c) ?? new TypedEdit(caret, 0, c.ToString(), caret + 1);
            text = text.Substring(0, edit.Start) + edit.Insert + text.Substring(edit.Start + edit.Length);
            caret = edit.Caret;
        }

        return text.Insert(caret, "|");
    }

    [Theory]
    [InlineData("=SUM(A1,(B1+2)*3)")]
    [InlineData("=TEXTJOIN(\", \",TRUE,\"say \"\"hi\"\"\",\"\")")]
    [InlineData("=LET(t,TEXTSPLIT(A1,\",\",\"(\"),INDEX(t,1))")]
    [InlineData("=FILTER(Sales[Amount],(Sales[Region]=\"N\")*(Sales[[#All],[Amount]]>2),\"\")")]
    [InlineData("=\"a)\"&(1)")]
    public void Brackets_TypedStraightThrough_GiveWhatWasTyped(string formula) => Assert.Equal(formula + "|", Typed("|", formula));

    [Theory]
    [InlineData("=SUM|", "(", "=SUM(|)")]
    [InlineData("=|A1", "(", "=(|A1")]
    [InlineData("=SUM((A1|)", ")", "=SUM((A1)|)")] // one short: typed, not stepped over
    [InlineData("=IF(A1=|)", "\"", "=IF(A1=\"|\")")]
    [InlineData("=\"a|", "(", "=\"a(|")]
    [InlineData("note |", "(", "note (|")]
    public void Brackets_Typed(string marked, string keys, string expected) => Assert.Equal(expected, Typed(marked, keys));

    [Fact]
    public void Brackets_WrapTheSelection()
    {
        Assert.Equal(new TypedEdit(1, 5, "(A1+B1)", 2, 5), AutoBrackets.Type("=A1+B1*2", 1, 5, '('));
        Assert.Null(AutoBrackets.Type("=\"a\"&1", 1, 3, '"'));
    }

    [Theory]
    [InlineData("=SUM(|)", true)]
    [InlineData("=\"|\"", true)]
    [InlineData("=((|)", false)]
    [InlineData("=\"a\"|\"b\"", false)]
    [InlineData("=\"(|)\"", false)]
    public void Brackets_BackspaceTakesAnEmptyPair(string marked, bool expected)
    {
        var (text, caret) = At(marked);
        Assert.Equal(expected, AutoBrackets.DeletesPair(text, caret));
    }

    // ------------------------------------------------------------ moving, selecting, pasting

    [Fact]
    public void CtrlArrows_StopAtTokens()
    {
        const string text = "=SUM($A$1:B5, Sheet1!C3)>=10";
        var stops = new List<int>();
        for (var i = 0; i < text.Length; i = EditorText.NextStop(text, i))
            stops.Add(i);
        Assert.Equal(new[] { 0, 1, 4, 5, 9, 10, 12, 14, 20, 21, 23, 24, 26 }, stops);
        var back = new List<int>();
        for (var i = text.Length; i > 0;)
            back.Add(i = EditorText.PreviousStop(text, i));
        Assert.Equal(stops.AsEnumerable().Reverse(), back);
    }

    [Theory]
    [InlineData("=SUM(A1:B|5)", "A1:B5")]
    [InlineData("=SUM(A|1:B5)", "A1:B5")]
    [InlineData("=SUM(Sales[Am|ount])", "Sales[Amount]")]
    [InlineData("=LET(total_|cost,1,2)", "total_cost")]
    [InlineData("='My Sheet'!A|1*2", "'My Sheet'!A1")]
    [InlineData("=\"some wo|rds\"", "words")]
    [InlineData("=LET(a,1,b,(a|", "a")]
    public void DoubleClick_SelectsTheWholeReference(string marked, string expected)
    {
        var (text, offset) = At(marked);
        var (start, length) = EditorText.WordAt(text, offset)!.Value;
        Assert.Equal(expected, text.Substring(start, length));
    }

    [Theory]
    [InlineData("=", 1, "=SUM(A1)", "SUM(A1)")]
    [InlineData("", 0, "=SUM(A1)\r\n", "=SUM(A1)")]
    [InlineData("=1+", 3, "a\r\nb\tc", "a\nb c")]
    public void Paste_AsPlainFormulaText(string text, int caret, string clip, string expected) =>
        Assert.Equal(expected, EditorText.Pasted(text, caret, 0, clip));

    [Theory]
    [InlineData("=ROUND|", "=ROUND(number,num_digits)", 7)]
    [InlineData("=ROUND(|)", "=ROUND(number,num_digits)", 7)]
    [InlineData("=ROUND(|", "=ROUND(number,num_digits)", 7)]
    public void CtrlShiftA_WritesTheArgumentNames(string marked, string expected, int selected)
    {
        var (text, caret) = At(marked);
        var edit = EditorText.ArgumentNames(text, caret, Book)!.Value;
        Assert.Equal(expected, text.Substring(0, edit.Start) + edit.Insert + text.Substring(edit.Start + edit.Length));
        Assert.Equal((selected, 6), (edit.Caret, edit.SelectLength));
        Assert.Null(EditorText.ArgumentNames("=ROUND(A1", 9, Book));
    }

    // ------------------------------------------------------------ long formulas

    [Fact]
    public void LongFormula_ReadsInLinearTime()
    {
        var text = "=LET(" + string.Join(",", Enumerable.Range(1, 400).Select(i => $"name{i},SUM(A{i}:B{i})*(1+{i})")) + ",na";
        Assert.True(text.Length > 8000);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 20; i++)
        {
            var scan = FormulaScan.Scan(text);
            var spot = CompletionSpots.At(scan, text.Length, Book, new CompletionSource(Book).AnyStartsWith, true)!;
            new CompletionSource(Book).Match(scan, spot);
        }

        // Generous: about 1 ms each in practice; a quadratic step would take far longer.
        Assert.True(timer.ElapsedMilliseconds < 4000, $"{timer.ElapsedMilliseconds} ms");
    }
}
