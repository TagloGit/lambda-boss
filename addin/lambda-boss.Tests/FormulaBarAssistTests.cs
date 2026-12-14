using LambdaBoss.FormulaBar.Assist;
using LambdaBoss.FormulaBar.Text;
using Xunit;

namespace LambdaBoss.Tests;

/// <summary>The formula bar's editor assistance (#543: #3 ghost arguments, #12 missing arguments, #24 autocomplete).</summary>
public class FormulaBarAssistTests
{
    private static readonly AssistCatalog Natives = AssistCatalog.Empty;

    private static string Ghosted(string text, int? caret = null, AssistCatalog? catalog = null)
    {
        var scan = FormulaScan.Scan(text);
        var hints = ArgumentHints.Ghosts(scan, caret ?? text.Length, catalog ?? Natives);
        // The text with each hint in braces where it is drawn.
        var result = text;
        foreach (var h in hints.OrderByDescending(h => h.Offset))
            result = result.Insert(h.Offset, "{" + h.Text + "}");
        return result;
    }

    private static string Problems(string text, int? caret = null, bool all = false, AssistCatalog? catalog = null)
    {
        var scan = FormulaScan.Scan(text);
        var hints = ArgumentHints.Problems(scan, caret ?? text.Length, catalog ?? Natives, all);
        var result = text;
        foreach (var h in hints.OrderByDescending(h => h.Offset))
            result = result.Insert(h.Offset, "[" + h.Text + "]");
        return result;
    }

    // ------------------------------------------------------------ scanning unfinished formulas

    [Fact]
    public void Scan_UnfinishedFormula_ClosesCallsVirtually()
    {
        var scan = FormulaScan.Scan("=ROUND(IFERROR(A1/B1");
        Assert.Equal(new[] { "ROUND", "IFERROR" }, scan.Calls.Select(c => c.Name));
        Assert.All(scan.Calls, c => Assert.False(c.IsClosed));
        Assert.Equal(1, scan.Calls[1].ArgumentCount(scan.Text));
        Assert.Same(scan.Calls[0], scan.Calls[1].Parent);
        Assert.Equal("A1/B1", scan.Calls[1].ArgumentText(scan.Text, 0));
    }

    [Fact]
    public void Scan_CountsArguments_EmptyOnesIncluded()
    {
        var scan = FormulaScan.Scan("=XLOOKUP(a,b,c,,2)+F()+G(x,)");
        Assert.Equal(5, scan.Calls[0].ArgumentCount(scan.Text));
        Assert.Equal(0, scan.Calls[1].ArgumentCount(scan.Text));
        Assert.Equal(2, scan.Calls[2].ArgumentCount(scan.Text));
        Assert.True(scan.Calls[0].IsClosed);
    }

    [Fact]
    public void Scan_CommasInStringsArraysAndStructuredRefs_AreNotSeparators()
    {
        var scan = FormulaScan.Scan("=TEXTJOIN(\",\", {1,2;3,4}, T[[#This Row],[a]], 'x,y'!A1)");
        Assert.Equal(4, scan.Calls[0].ArgumentCount(scan.Text));
    }

    [Fact]
    public void Scan_UnterminatedString_IsALiteralToTheEnd()
    {
        var text = "=TEXT(A1, \"0.0";
        var scan = FormulaScan.Scan(text);
        Assert.True(scan.IsInLiteral(text.Length));
        Assert.False(scan.IsInLiteral(6));
        Assert.Equal(2, scan.Calls[0].ArgumentCount(text));
    }

    [Fact]
    public void Scan_OpenGroup_IsRecorded()
    {
        var scan = FormulaScan.Scan("=ROUND((A1+B1");
        Assert.Single(scan.OpenGroups);
        Assert.Equal(1, scan.OpenGroups[0].Depth);
    }

    // ------------------------------------------------------------ ghost arguments (#3)

    [Fact]
    public void Ghosts_NestedOpenCalls_InnerFirstThenOuter()
    {
        Assert.Equal("=ROUND(IFERROR(A1/B1{, value_if_error), num_digits)}", Ghosted("=ROUND(IFERROR(A1/B1"));
    }

    [Fact]
    public void Ghosts_AfterAComma_NameTheArgumentBeingTyped()
    {
        Assert.Equal("=ROUND(IFERROR(A1/B1,{value_if_error), num_digits)}", Ghosted("=ROUND(IFERROR(A1/B1,"));
        Assert.Equal("=ROUND({number, num_digits)}", Ghosted("=ROUND("));
    }

    [Fact]
    public void Ghosts_OptionalInBrackets_RepeatsAsEllipsis()
    {
        Assert.Equal("=SEQUENCE(5{, [columns], [start], [step])}", Ghosted("=SEQUENCE(5"));
        Assert.Equal("=SUM(A1{, [number2], …)}", Ghosted("=SUM(A1"));
        Assert.Equal("=SUM(A1,B1{, [number3], …)}", Ghosted("=SUM(A1,B1"));
    }

    [Fact]
    public void Ghosts_RequiredByArity_ShownWithoutBrackets()
    {
        // FunctionSignatures marks value_if_true optional, but IF needs two arguments.
        Assert.Equal("=IF(A1{, value_if_true, [value_if_false])}", Ghosted("=IF(A1"));
    }

    [Fact]
    public void Ghosts_ClosedCallAtCaret_GoBeforeItsBracket()
    {
        var text = "=WRAPCOLS(B3:B7)";
        Assert.Equal("=WRAPCOLS(B3:B7{, wrap_count, [pad_with]})", Ghosted(text, caret: text.Length - 1));
    }

    [Fact]
    public void Ghosts_ClosedCallAwayFromCaret_OnlyItsMissingRequired()
    {
        Assert.Equal("=WRAPCOLS(B3:B7{, wrap_count})+1", Ghosted("=WRAPCOLS(B3:B7)+1"));
        Assert.Equal("=ROUND(A1,2)+1", Ghosted("=ROUND(A1,2)+1"));
    }

    [Fact]
    public void Ghosts_UnknownCallAndGroup_StillCloseTheirBrackets()
    {
        Assert.Equal("=MYTHING(A1{)}", Ghosted("=MYTHING(A1"));
        Assert.Equal("=ROUND((A1+B1{), num_digits)}", Ghosted("=ROUND((A1+B1"));
    }

    [Fact]
    public void Ghosts_CompleteCall_None()
    {
        Assert.Equal("=ROUND(A1, 2)", Ghosted("=ROUND(A1, 2)", caret: 12));
    }

    [Fact]
    public void Ghosts_WorkbookLambda_FromItsParameters_OptionalBracketed()
    {
        var names = AssistNames.From(new[] { ("Sheet1!DIST", "=LAMBDA(a, b, [scale], SQRT(a^2+b^2)*scale)") }, Array.Empty<string>());
        var catalog = new AssistCatalog(names);
        Assert.Equal("=DIST(1{, b, [scale])}", Ghosted("=DIST(1", catalog: catalog));
    }

    [Fact]
    public void Ghosts_LibraryLambda_FromItsHeader()
    {
        var doc = new LambdaDoc("WRAPX", "", "", new[]
        {
            new LambdaParamDoc("grid", true, ""),
            new LambdaParamDoc("width", false, "")
        }, "");
        var catalog = new AssistCatalog(AssistNames.Empty, n => n.Equals("lb.WRAPX", StringComparison.OrdinalIgnoreCase) ? doc : null);
        Assert.Equal("=lb.WRAPX({grid, [width])}", Ghosted("=lb.WRAPX(", catalog: catalog));
    }

    [Fact]
    public void Ghosts_LetBoundLambda_FromItsDefinition()
    {
        Assert.Equal("=LET(f, LAMBDA(x, [y], x+y), f(1{, [y]))}", Ghosted("=LET(f, LAMBDA(x, [y], x+y), f(1"));
    }

    [Fact]
    public void Ghosts_LambdaDefinitionItself_JustCloses()
    {
        Assert.Equal("=LAMBDA(x, x+1{)}", Ghosted("=LAMBDA(x, x+1"));
    }

    [Fact]
    public void Ghosts_DotChain_LeaveOutThePipedArgument()
    {
        Assert.Equal("=A1:A9.FILTER({include, [if_empty])}", Ghosted("=A1:A9.FILTER("));
        Assert.Equal("=B1:B9.TEXTJOIN({delimiter, ignore_empty, [text2], …)}", Ghosted("=B1:B9.TEXTJOIN("));
    }

    [Fact]
    public void Ghosts_DottedNativeName_IsNotAChain()
    {
        // CEILING.MATH is known by its argument count only: just the bracket, no piped signature.
        Assert.Equal("=CEILING.MATH(1{)}", Ghosted("=CEILING.MATH(1"));
    }

    [Fact]
    public void Ghosts_Let_OnlyTheRequiredThree()
    {
        Assert.Equal("=LET({name1, name_value1, calculation_or_name2)}", Ghosted("=LET("));
        Assert.Equal("=LET(x, 1, x*2{)}", Ghosted("=LET(x, 1, x*2"));
    }

    // ------------------------------------------------------------ missing / too many (#12)

    [Fact]
    public void Problems_MissingRequired_ByName_OnceTheCaretLeaves()
    {
        Assert.Equal("=WRAPCOLS(B3:B7)[Missing wrap_count]", Problems("=WRAPCOLS(B3:B7)"));
        // Caret still inside: no marker yet.
        Assert.Equal("=WRAPCOLS(B3:B7)", Problems("=WRAPCOLS(B3:B7)", caret: 15));
    }

    [Fact]
    public void Problems_OnEnter_CallsAtTheCaretToo()
    {
        Assert.Equal("=WRAPCOLS(B3:B7)[Missing wrap_count]", Problems("=WRAPCOLS(B3:B7)", caret: 15, all: true));
        Assert.Equal("=ROUND(A1[Missing num_digits]", Problems("=ROUND(A1", all: true));
        Assert.Equal("=ROUND(A1", Problems("=ROUND(A1"));
    }

    [Fact]
    public void Problems_TooMany_AsSoonAsTyped()
    {
        Assert.Equal("=WRAPCOLS(a,b,c,d[Too many arguments (max 3)]", Problems("=WRAPCOLS(a,b,c,d"));
        Assert.Equal("=ROUND(1,2,3)[Too many arguments (max 2)]+1", Problems("=ROUND(1,2,3)+1"));
    }

    [Fact]
    public void Problems_WorkbookLambda_MissingAndTooMany()
    {
        var names = AssistNames.From(new[] { ("DIST", "=LAMBDA(a, b, [c], a+b)") }, Array.Empty<string>());
        var catalog = new AssistCatalog(names);
        Assert.Equal("=DIST(1)[Missing b]", Problems("=DIST(1)", catalog: catalog));
        Assert.Equal("=DIST(1,2,3,4)[Too many arguments (max 3)]", Problems("=DIST(1,2,3,4)", catalog: catalog));
        Assert.Equal("=DIST(1,2)", Problems("=DIST(1,2)", catalog: catalog));
    }

    [Fact]
    public void Problems_UnknownFunctionsAndLambda_NotJudged()
    {
        Assert.Equal("=FOO(1)+LAMBDA(x,x)", Problems("=FOO(1)+LAMBDA(x,x)"));
    }

    // ------------------------------------------------------------ scope and autocomplete (#24)

    [Fact]
    public void Scope_LetNames_VisibleAfterTheirValue()
    {
        var text = "=LET(total_cost, 5, qty, total_cost*2, tot";
        var names = ScopeNames.At(FormulaScan.Scan(text), text.Length).Select(s => s.Name);
        Assert.Equal(new[] { "total_cost", "qty" }, names);

        // Inside qty's own value, qty isn't visible yet.
        var inValue = "=LET(total_cost, 5, qty, tot";
        Assert.Equal(new[] { "total_cost" }, ScopeNames.At(FormulaScan.Scan(inValue), inValue.Length).Select(s => s.Name));
    }

    [Fact]
    public void Scope_LambdaParameters_InTheBody_InnermostFirst()
    {
        var text = "=LET(data, A1:A9, MAP(data, LAMBDA(row, [k], ro";
        var names = ScopeNames.At(FormulaScan.Scan(text), text.Length).Select(s => (s.Name, s.Kind)).ToList();
        Assert.Equal(new[] { ("row", ScopeKind.LambdaParameter), ("k", ScopeKind.LambdaParameter), ("data", ScopeKind.LetName) }, names);
    }

    [Fact]
    public void Scope_OutsideTheLet_Nothing()
    {
        var text = "=LET(x, 1, x)+";
        Assert.Empty(ScopeNames.At(FormulaScan.Scan(text), text.Length));
    }

    [Fact]
    public void Completion_LetNameFirst_ThenNatives()
    {
        var text = "=LET(total_cost, 5, tot";
        var scan = FormulaScan.Scan(text);
        var all = CompletionSource.Build(scan, text.Length, Natives);
        var prefix = CompletionSource.PrefixAt(scan, text.Length, run => CompletionSource.AnyStartsWith(all, run))!.Value;
        Assert.Equal("tot", prefix.Text);
        Assert.Equal(text.Length - 3, prefix.Start);
        var items = CompletionSource.Filter(all, prefix.Text);
        Assert.Equal("total_cost", items[0].Text);
        Assert.Equal(CompletionKind.LetName, items[0].Kind);
        Assert.False(items[0].InsertsCall);
    }

    [Fact]
    public void Completion_Natives_HaveArgumentLists_AndInsertCalls()
    {
        var scan = FormulaScan.Scan("=XLO");
        var items = CompletionSource.Filter(CompletionSource.Build(scan, 4, Natives), "XLO");
        var x = Assert.Single(items);
        Assert.Equal("XLOOKUP", x.Text);
        Assert.Equal("lookup_value, lookup_array, return_array, [if_not_found], [match_mode], [search_mode]", x.Arguments);
        Assert.True(x.InsertsCall);
        Assert.Equal(("XLOOKUP(", 8), CompletionSource.Insertion(x, parenFollows: false));
        Assert.Equal(("XLOOKUP", 8), CompletionSource.Insertion(x, parenFollows: true));
    }

    [Fact]
    public void Completion_PrefixMatch_IsCaseInsensitiveStartsWith()
    {
        var items = new[]
        {
            new CompletionItem("total", CompletionKind.LetName, "", false),
            new CompletionItem("SUBTOTAL", CompletionKind.Native, "", true),
            new CompletionItem("TOCOL", CompletionKind.Native, "", true)
        };
        Assert.Equal(new[] { "total", "TOCOL" }, CompletionSource.Filter(items, "TO").Select(i => i.Text));
    }

    [Fact]
    public void Completion_WorkbookAndLibraryNames_AfterNatives()
    {
        var names = AssistNames.From(new[] { ("fares", "=Sheet1!$A$1:$A$9"), ("FAREDIST", "=LAMBDA(x, x)") }, new[] { "FareTable" });
        var catalog = new AssistCatalog(names, _ => null, () => new[] { "lb.FARELOOK" });
        var scan = FormulaScan.Scan("=far");
        var items = CompletionSource.Filter(CompletionSource.Build(scan, 4, catalog), "far").ToList();
        Assert.Equal(new[] { "FAREDIST", "fares", "FareTable" }, items.Select(i => i.Text));
        Assert.True(items[0].InsertsCall);
        Assert.False(items[1].InsertsCall);
    }

    [Fact]
    public void Completion_PrefixAt_NotInStrings_NotNumbers()
    {
        var inString = FormulaScan.Scan("=\"to");
        Assert.Null(CompletionSource.PrefixAt(inString, 4, _ => false));
        var number = FormulaScan.Scan("=12");
        Assert.Null(CompletionSource.PrefixAt(number, 3, _ => false));
    }

    [Fact]
    public void Completion_PrefixAt_DotChain_CompletesAfterTheDot()
    {
        var text = "=A1:A9.FI";
        var scan = FormulaScan.Scan(text);
        var p = CompletionSource.PrefixAt(scan, text.Length, _ => false)!.Value;
        Assert.Equal("FI", p.Text);
        Assert.Equal(7, p.Start);

        var dotted = FormulaScan.Scan("=CEILING.M");
        var whole = CompletionSource.PrefixAt(dotted, 10, run => run.StartsWith("CEILING.", StringComparison.OrdinalIgnoreCase))!.Value;
        Assert.Equal("CEILING.M", whole.Text);
    }

    [Fact]
    public void AssistNames_SkipsExcelsHiddenNames_AndStripsSheetScope()
    {
        var names = AssistNames.From(new[]
        {
            ("_xlfn.SINGLE", "=x"),
            ("Sheet2!local", "=1"),
            ("Twice", "=_xlfn.LAMBDA(_xlpm.a, [_xlpm.b], _xlpm.a)")
        }, Array.Empty<string>());
        Assert.Equal(new[] { "local" }, names.DefinedNames);
        Assert.Equal(new[] { "a", "[b]" }, names.Lambdas["twice"].Select(p => p.Display));
    }

    [Fact]
    public void CallSignature_Piped_DropsTheSlotArgument()
    {
        var sig = AssistCatalog.Native("TEXTJOIN")!.Piped()!;
        Assert.Equal(new[] { "delimiter", "ignore_empty", "[text2]" }, sig.Parameters.Select(p => p.Display));
        Assert.Equal(2, sig.MinArguments);
        Assert.Null(AssistCatalog.Native("LET")!.Piped());
    }

    [Fact]
    public void Natives_UseArityForCounts()
    {
        var sig = AssistCatalog.Native("IF")!;
        Assert.Equal(2, sig.MinArguments);
        Assert.Equal(3, sig.MaxArguments);
        Assert.Equal(new FunctionParameter("value_if_true", true), sig.ParameterAt(1));
    }

    // ------------------------------------------------------------ accepting and closing (VM fixes)

    [Fact]
    public void Accept_ReplacesExactlyTheWord_CallGetsItsBracket()
    {
        var item = new CompletionItem("total_cost", CompletionKind.LetName, "", false);
        var text = "=LET(total_cost, 5, to*2)";
        var edit = CompletionSource.Accept(text, 20, 22, item, byParen: false);
        Assert.Equal("=LET(total_cost, 5, total_cost*2)", Apply(text, edit));
        Assert.Equal(30, edit.Caret);

        var round = new CompletionItem("ROUND", CompletionKind.Native, "", true);
        var e2 = CompletionSource.Accept("=ROU", 1, 4, round, byParen: false);
        Assert.Equal("=ROUND(", Apply("=ROU", e2));
        Assert.Equal(7, e2.Caret);
    }

    [Fact]
    public void Accept_WholeWord_AlsoAfterTheCaret()
    {
        var item = new CompletionItem("XLOOKUP", CompletionKind.Native, "", true);
        var text = "=XLOxx(a)";
        var edit = CompletionSource.Accept(text, 1, 4, item, byParen: false);
        Assert.Equal("=XLOOKUP(a)", Apply(text, edit));
        Assert.Equal(9, edit.Caret); // past the existing bracket
    }

    [Fact]
    public void Accept_ByParen_NameOnly_TheTypedBracketFollows()
    {
        var round = new CompletionItem("ROUND", CompletionKind.Native, "", true);
        var edit = CompletionSource.Accept("=ROU", 1, 4, round, byParen: true);
        Assert.Equal("=ROUND", Apply("=ROU", edit));
        Assert.Equal(6, edit.Caret);
        Assert.False(edit.SwallowParen);

        var before = CompletionSource.Accept("=ROU(1)", 1, 4, round, byParen: true);
        Assert.Equal("=ROUND(1)", Apply("=ROU(1)", before));
        Assert.True(before.SwallowParen);
        Assert.Equal(7, before.Caret);
    }

    [Fact]
    public void Best_PrefersTheExactSpelling()
    {
        var items = new[]
        {
            new CompletionItem("ROUNDDOWN", CompletionKind.Native, "", true),
            new CompletionItem("ROUND", CompletionKind.Native, "", true)
        };
        Assert.Equal("ROUND", CompletionSource.Best(items, "round")!.Text);
        Assert.Equal("ROUNDDOWN", CompletionSource.Best(items, "roundd")!.Text);
        Assert.Null(CompletionSource.Best(items, "x"));
    }

    [Theory]
    [InlineData("=SEQUENCE(3", ")")]
    [InlineData("=ROUND(IFERROR(A1/B1, 0", "))")]
    [InlineData("=ROUND((A1+B1", "))")]
    [InlineData("=TEXT(A1, \"0.0", "\")")]
    [InlineData("=SUM({1,2", "})")]
    [InlineData("=SUM(T[[#This Row],[a", "]])")]
    [InlineData("=SUM(A1)", "")]
    [InlineData("(note", "")]
    [InlineData("=SUM('My sheet", "")]
    public void Closers_FinishAnUnfinishedFormula(string text, string expected)
    {
        Assert.Equal(expected, FormulaScan.Closers(text));
    }

    [Fact]
    public void EnterInserts_OnlyAnArrowPickedLongerName()
    {
        var total = new CompletionItem("total_cost", CompletionKind.LetName, "", false);
        Assert.False(CompletionSource.EnterInserts("total_cost", total, selectionMoved: true)); // typed in full: commit
        Assert.False(CompletionSource.EnterInserts("tot", total, selectionMoved: false));      // not chosen: commit
        Assert.True(CompletionSource.EnterInserts("tot", total, selectionMoved: true));
    }

    [Fact]
    public void Completion_OwnNamesBeatNativesOfTheSameName()
    {
        var names = AssistNames.From(new[] { ("rate", "=Sheet1!$B$1") }, Array.Empty<string>());
        var catalog = new AssistCatalog(names);
        var scan = FormulaScan.Scan("=A1*rat");
        var items = CompletionSource.Filter(CompletionSource.Build(scan, 7, catalog), "rat");
        var rate = Assert.Single(items, i => i.Text.Equals("rate", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(CompletionKind.WorkbookName, rate.Kind);
        Assert.False(rate.InsertsCall);
        Assert.Equal("rate", CompletionSource.Best(items, "rate")!.Text);
    }

    [Fact]
    public void Scope_ForCall_MatchesTheNamesAtItsName()
    {
        var text = "=LET(f, LAMBDA(x, x+1), g, 2, MAP(A1:A3, LAMBDA(r, f(r";
        var scan = FormulaScan.Scan(text);
        var call = scan.Calls.Last();
        Assert.Equal("f", call.Name);
        Assert.Equal(ScopeNames.At(scan, call.NameStart).Select(n => n.Name), ScopeNames.ForCall(scan, call).Select(n => n.Name));
        Assert.Equal(new[] { "r", "f", "g" }, ScopeNames.ForCall(scan, call).Select(n => n.Name));
    }

    private static string Apply(string text, CompletionEdit edit) =>
        text.Substring(0, edit.Start) + edit.Insert + text.Substring(edit.Start + edit.Length);

    // ------------------------------------------------------------ hints between refreshes

    [Fact]
    public void Shifted_TextTypedAtAHint_GoesBeforeIt()
    {
        // "1234" typed at offset 9, where a marker sits: the marker moves to 13, one before stays.
        var hints = new[] { new InlineHint(3, "a", 0), new InlineHint(9, "b", 0) };
        var moved = HintGenerator.Shifted(hints, o => o >= 9 ? o + 4 : o);
        Assert.Equal(new[] { 3, 13 }, moved.Select(h => h.Offset));
        Assert.Equal(new[] { "a", "b" }, moved.Select(h => h.Text));
    }

    [Fact]
    public void Shifted_NothingMoved_SameList()
    {
        var hints = new[] { new InlineHint(3, "a", 0) };
        Assert.Same(hints, HintGenerator.Shifted(hints, o => o));
    }

    [Fact]
    public void Shifted_DeletionMergesOffsets_KeepsOnePerOffset()
    {
        // Text 4..8 deleted: hints at 5 and 8 both land on 4.
        var hints = new[] { new InlineHint(5, "a", 0), new InlineHint(8, "b", 0) };
        var moved = HintGenerator.Shifted(hints, o => o <= 4 ? o : Math.Max(4, o - 4));
        Assert.Single(moved);
        Assert.Equal(4, moved[0].Offset);
    }
}
