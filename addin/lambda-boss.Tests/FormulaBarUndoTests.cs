using LambdaBoss.Commands;
using LambdaBoss.FormulaBar.Editor;
using LambdaBoss.FormulaBar.Evaluation;
using LambdaBoss.FormulaBar.Undo;

using Xunit;

namespace LambdaBoss.Tests;

public class CommitKeysTests
{
    private static KeyStroke Down(ushort vk) => new(vk, false);
    private static KeyStroke Up(ushort vk) => new(vk, true);

    private const ushort A = 0x41;
    private const ushort B = 0x42;
    private const ushort Shift = CommitKeys.VkLShift;
    private const ushort Ctrl = CommitKeys.VkLControl;
    private const ushort Alt = CommitKeys.VkLMenu;

    [Theory]
    [InlineData((int)FinishKey.Enter)]
    [InlineData((int)FinishKey.ShiftTab)]
    [InlineData((int)FinishKey.CtrlShiftEnter)]
    public void FillAndFinish_LetHeldKeysGoFirst_AndLeaveNothingDown(int finish)
    {
        foreach (var keys in new[] { CommitKeys.Fill(new[] { Shift }, CommitKeys.Content.Paste), CommitKeys.Finish(new[] { Shift }, (FinishKey)finish) })
        {
            Assert.Equal(Up(Shift), keys[0]);
            Assert.All(keys.Skip(1).GroupBy(k => k.Vk), g => Assert.Equal(g.Count(k => k.Up), g.Count(k => !k.Up)));
        }
    }

    private const int Typed = 1000;

    private static bool HoldsSave(SaveHold hold, bool mayHold = true, bool goingIn = false, int? actedAt = null, int typedAt = Typed,
        bool isRepeat = false, int now = 5000) => hold.Holds(mayHold, goingIn, actedAt ?? now, typedAt, isRepeat, now);

    [Fact]
    public void TheUsersSave_IsCalledOffOnce()
    {
        var hold = new SaveHold();
        Assert.True(HoldsSave(hold));
        Assert.True(HoldsSave(hold, now: 5000 + CloseHold.SeenMs - 1)); // a double click
        Assert.False(HoldsSave(hold, now: 5000 + CloseHold.SeenMs));
        Assert.True(HoldsSave(hold, typedAt: 6000, now: 7000)); // typed on since
    }

    [Fact]
    public void AKeyHeldDown_OrAFormulaOnItsWay_IsNoSecondSave_ButNotForEver()
    {
        foreach (var (goingIn, isRepeat) in new[] { (true, false), (false, true) })
        {
            var hold = new SaveHold();
            Assert.True(HoldsSave(hold));
            Assert.True(HoldsSave(hold, goingIn: goingIn, isRepeat: isRepeat, now: 7000));
            Assert.False(HoldsSave(hold, goingIn: goingIn, isRepeat: isRepeat, now: 5000 + CloseHold.LongestMs));
        }
    }

    [Fact]
    public void AnyOtherSave_IsNeverHeld()
    {
        Assert.False(HoldsSave(new SaveHold(), mayHold: false));
        Assert.False(HoldsSave(new SaveHold(), actedAt: 5000 - SaveHold.ActMs - 1)); // no click or key just before
    }

    [Fact]
    public void AfterARefusal_TheNextSaveGoesThrough()
    {
        var hold = new SaveHold();
        Assert.True(HoldsSave(hold));
        Assert.Equal((null, true), hold.End(isIn: false));
        Assert.False(HoldsSave(hold, now: 6000));
    }

    [Fact]
    public void OnceTheFormulaIsIn_TheUserIsToldOnce()
    {
        var hold = new SaveHold();
        Assert.True(HoldsSave(hold));
        Assert.Equal((null, true), hold.End(isIn: true));
        Assert.Equal((null, false), hold.End(isIn: true));
        Assert.True(HoldsSave(hold, now: 6000)); // the next formula
    }

    [Fact]
    public void CtrlS_SavesItsWorkbookOnce()
    {
        var hold = new SaveHold();
        hold.Ask("a.xlsx");
        Assert.Equal(("a.xlsx", false), hold.End(isIn: true));
        Assert.Equal((null, false), hold.End(isIn: true));
    }

    [Fact]
    public void ANewEdit_OwesNothingToTheLastOne()
    {
        var hold = new SaveHold();
        Assert.True(HoldsSave(hold));
        hold.NoteNewEdit(4000); // heard of late: the save came after it began
        Assert.Equal((null, true), hold.End(isIn: false));
        Assert.True(HoldsSave(hold, typedAt: 6000, now: 7000));
        hold.NoteNewEdit(8000);
        Assert.Equal((null, false), hold.End(isIn: true));
    }

    [Fact]
    public void ClosedWithTheFormulaGivenUp_ExcelsSaveGoesThrough()
    {
        var hold = new SaveHold();
        hold.NoteClosing(Typed);
        Assert.False(HoldsSave(hold));
        Assert.True(HoldsSave(hold, typedAt: Typed + 1)); // not closed after all, and typed on
    }

    [Fact]
    public void CtrlW_PressedBeforeTheMessageWasSeen_IsNoSecondClose()
    {
        var hold = new CloseHold();
        Assert.False(hold.IsTooSoon(0));
        Assert.True(hold.HoldsEdit(false, true, 0, false, 1000));
        Assert.True(hold.IsTooSoon(900)); // queued behind the first
        Assert.True(hold.IsTooSoon(1000 + CloseHold.SeenMs - 1));
        Assert.False(hold.IsTooSoon(1000 + CloseHold.SeenMs));
    }

    [Theory]
    [InlineData((int)FinishKey.Stay)]
    [InlineData((int)FinishKey.Save)]
    public void Saving_IsEnteredWithEnter_AndStays(int finish)
    {
        Assert.Equal(CommitKeys.Finish(Array.Empty<ushort>(), FinishKey.Enter), CommitKeys.Finish(Array.Empty<ushort>(), (FinishKey)finish));
        Assert.Equal((0, 0), FormulaBarCommand.EnterStep((FinishKey)finish, true, -4121));
    }

    [Fact]
    public void Finish_IsTheKeyAlone()
    {
        var keys = CommitKeys.Finish(Array.Empty<ushort>(), FinishKey.Enter);
        Assert.Equal(new[] { Down(CommitKeys.VkReturn), Up(CommitKeys.VkReturn) }, keys);
    }

    [Fact]
    public void UpsHeldBack_AreModifiersWhoseLastStrokeIsUp()
    {
        Assert.Equal(new[] { Ctrl },
            CommitKeys.UpsHeldBack(new[] { Up(Ctrl), Up(CommitKeys.VkReturn), Up(Shift), Down(Shift) }));
    }

    [Fact]
    public void PlayBack_AltLetGoInAnotherProgram_ComesUp()
    {
        var none = Array.Empty<ushort>();
        Assert.Equal(new[] { Down(Alt), Down(A), Up(Alt) }, CommitKeys.PlayBack(none, new[] { Down(Alt), Down(A) }, _ => false, none));
        Assert.Empty(CommitKeys.PlayBack(none, new[] { Down(Alt) }, _ => false, none));
    }

    [Fact]
    public void PlayBack_KeepsTheOrder_AndDropsAnEnterComingUp()
    {
        var held = new[] { Up(CommitKeys.VkReturn), Down(A), Up(A), Down(B) };
        Assert.Equal(new[] { Down(A), Up(A), Down(B) }, PlayBack(held));
    }

    [Fact]
    public void PlayBack_ShiftStillDownAfterShiftEnter_StillShifts()
    {
        var held = new[] { Down(A), Up(A), Up(Shift), Down(B) };
        Assert.Equal(new[] { Down(Shift), Down(A), Up(A), Up(Shift), Down(B) }, CommitKeys.PlayBack(new[] { Shift }, held, _ => false, new[] { Shift }));
    }

    [Fact]
    public void PlayBack_ShiftComingUpAfterItsPressWasPlayed_StillComesUp()
    {
        // =C6 typed fast: C was in the play-back before, and 6 came out as ^ with Shift left down.
        // The press isn't played again: nothing was typed between it and the release.
        var held = new[] { Up(Shift), Down(A), Up(A) };
        Assert.Equal(new[] { Up(Shift), Down(A), Up(A) }, PlayBack(held, Shift));
    }

    [Fact]
    public void PlayBack_ShiftAlreadyLetGo_TheHeldCapitalIsStillOne_AndItsReleaseIsPassedOn()
    {
        // =SUM typed fast: U was pressed with Shift, which is up again by the time U is played back.
        var down = new[] { Shift };
        Assert.Equal(new[] { Down(Shift), Down(A), Up(A) },
            CommitKeys.PlayBack(down, new[] { Down(A), Up(A) }, _ => false, Array.Empty<ushort>()));
        // The program never saw the release, though Windows did.
        Assert.Equal(new[] { Up(Shift) }, CommitKeys.PlayBack(down, new[] { Up(Shift) }, _ => false, Array.Empty<ushort>()));
    }

    [Fact]
    public void PlayBack_CtrlAlreadyDownForALaterKey_DoesNotReachThisOne()
    {
        // =A1+5 and Ctrl+Enter typed fast: the + must not be Ctrl++, which inserts cells.
        Assert.Equal(new[] { Up(Ctrl), Down(A) },
            CommitKeys.PlayBack(Array.Empty<ushort>(), new[] { Down(A) }, vk => vk == Ctrl, Array.Empty<ushort>()));
    }

    private static List<KeyStroke> PlayBack(KeyStroke[] held, params ushort[] down) =>
        CommitKeys.PlayBack(down, held, down.Contains, Array.Empty<ushort>());

    [Fact]
    public void PlayBack_AModifierLetGoUnused_IsOnlyLetGo()
    {
        Assert.Equal(new[] { Up(Ctrl) }, CommitKeys.PlayBack(new[] { Ctrl }, new[] { Up(CommitKeys.VkReturn), Up(Ctrl) }, _ => false, new[] { Ctrl }));
        Assert.Empty(PlayBack(new[] { Down(Alt), Down(Alt), Up(Alt) }));
    }

    [Fact]
    public void PlayBack_ARepeatedLetter_RepeatsButAModifierDoesNot()
    {
        var held = new[] { Down(Shift), Down(Shift), Down(A), Down(A), Up(A), Up(Shift) };
        Assert.Equal(new[] { Up(Shift), Down(Shift), Down(A), Down(A), Up(A), Up(Shift) }, PlayBack(held));
    }

    [Fact]
    public void PlayBack_CapsLockPressedMeanwhile_IsFirstPutBackAsItWas()
    {
        const ushort caps = 0x14;
        var held = new[] { Down(A), Up(A), Down(caps), Up(caps), Down(A), Up(A) };
        var tap = new[] { Down(caps), Up(caps) };
        var keys = CommitKeys.PlayBack(Array.Empty<ushort>(), held, _ => false, Array.Empty<ushort>(), new[] { caps });
        Assert.Equal(tap.Concat(held), keys);
    }
}

public class CommitCheckTests
{
    [Theory]
    [InlineData("=C6+1", "=C6+1", "", true, CommitCheck.Verdict.Done)]
    [InlineData("=LET(a,1,\n a)", "=LET(a,1,\r\n a)", "", true, CommitCheck.Verdict.Done)]
    [InlineData("=C6+1", "=C6+1", "", false, CommitCheck.Verdict.Done)] // another copied just after
    [InlineData("=C6+1", "", "", true, CommitCheck.Verdict.Missing)] // the clipboard couldn't be opened
    [InlineData("=C6+1", "=B1*9", "=B1*9", true, CommitCheck.Verdict.Missing)]
    [InlineData("46000", "02/01/2027", "02/01/2027", true, CommitCheck.Verdict.Missing)]
    [InlineData("=C6+1", "shopping", "", false, CommitCheck.Verdict.Missing)] // another program's text
    [InlineData("=IF(A1,\"Yes\")", "=IF(A1,\"yes\")", "=IF(A1,\"yes\")", true, CommitCheck.Verdict.Missing)]
    [InlineData("=\"ab\"", "=\"a b\"", "=\"a b\"", true, CommitCheck.Verdict.Missing)]
    [InlineData("=SUM(A1,\n B1)", "=SUM(A1,B1)", "=SUM(A1,B1)", true, CommitCheck.Verdict.Missing)]
    [InlineData("=sum(a1)", "=sum(a1)", "=SUM(A1)", true, CommitCheck.Verdict.Done)]
    [InlineData("=C6+1", "=C6+1", "=C6+1", true, CommitCheck.Verdict.Done)]
    [InlineData("=C6+1", null, null, false, CommitCheck.Verdict.Missing)]
    [InlineData("=C6+1", null, null, true, CommitCheck.Verdict.Unsure)]
    [InlineData("=C6+1", "=C6+1;", "", true, CommitCheck.Verdict.Unsure)]
    public void InEdit(string text, string? edit, string? before, bool ours, object verdict) =>
        Assert.Equal(verdict, CommitCheck.InEdit(text, edit, before, ours));

    [Theory]
    [InlineData("=sum(a1, b1)", "", "=SUM(A1,B1)", true, CommitCheck.Verdict.Done)]
    [InlineData("=C6+1", "", "", true, CommitCheck.Verdict.Missing)]
    [InlineData("=C6+1", "=B1*9", "=B1*9", false, CommitCheck.Verdict.Missing)]
    [InlineData("=IF(A1,\"Yes\")", "=IF(A1,\"yes\")", "=IF(A1,\"yes\")", false, CommitCheck.Verdict.Missing)]
    [InlineData("=sum(a1)", "=SUM(A1)", "=SUM(A1)", true, CommitCheck.Verdict.Unsure)]
    [InlineData("=C6+1", "", null, true, CommitCheck.Verdict.Unsure)] // its row was deleted
    [InlineData("=C6+1", "", null, false, CommitCheck.Verdict.Missing)]
    [InlineData("5.0", "5", "5", true, CommitCheck.Verdict.Unsure)]
    [InlineData("02/01/2027", "", "46389", true, CommitCheck.Verdict.Unsure)]
    [InlineData("=SUM(A1", "", "=SUM(A1)", true, CommitCheck.Verdict.Unsure)]
    public void InCell(string text, string before, string? now, bool wasInEdit, object verdict) =>
        Assert.Equal(verdict, CommitCheck.InCell(text, before, now, wasInEdit));
}

/// <summary>Which of Excel's dialogs a commit may close, and how.</summary>
public class DialogAnswerTests
{
    private const DialogAnswer.Act Esc = DialogAnswer.Act.Esc;

    /// <summary>What a dialog gets, in order, until it's closed or left to the user.</summary>
    private static List<DialogAnswer.Act> Sent(bool editOpen, int? buttons, bool enterSent = true, bool announced = false,
        bool pressWorks = true, bool escCloses = true, bool excels = true)
    {
        var sent = new List<DialogAnswer.Act>();
        for (var tries = 0; tries < 50; tries++)
        {
            if (!DialogAnswer.IsRefusal(excels, editOpen, enterSent, announced))
                return sent;
            switch (DialogAnswer.Next(tries, sent.Count(a => a == Esc), sent.Contains(DialogAnswer.Act.No), buttons))
            {
                case DialogAnswer.Act.Leave:
                    return sent;
                case DialogAnswer.Act.No:
                    sent.Add(DialogAnswer.Act.No);
                    break;
                case DialogAnswer.Act.Esc when pressWorks:
                    sent.Add(Esc);
                    if (escCloses)
                        return sent;
                    break;
            }
        }

        throw new InvalidOperationException("never left alone");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheSaveQuestion_GetsNothing(bool pressWorks)
    {
        Assert.Empty(Sent(editOpen: false, buttons: 3, announced: true, pressWorks: pressWorks));
        Assert.Empty(Sent(editOpen: true, buttons: 3, announced: true, pressWorks: pressWorks, escCloses: false));
        Assert.Empty(Sent(editOpen: false, buttons: 3, pressWorks: pressWorks, escCloses: false));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnyOtherDialog_GetsNothing(bool pressWorks)
    {
        foreach (var buttons in new int?[] { null, 1, 2, 3 })
        {
            Assert.Empty(Sent(editOpen: false, buttons: buttons, pressWorks: pressWorks, escCloses: false));
            Assert.Empty(Sent(editOpen: true, buttons: buttons, excels: false, pressWorks: pressWorks, escCloses: false));
            Assert.Empty(Sent(editOpen: true, buttons: buttons, enterSent: false, pressWorks: pressWorks, escCloses: false));
        }
    }

    [Fact]
    public void AFormulaError_GetsEsc()
    {
        Assert.Equal(new[] { Esc }, Sent(editOpen: true, buttons: 1));
        Assert.Equal(new[] { Esc, Esc, Esc }, Sent(editOpen: true, buttons: 1, escCloses: false));
    }

    /// <summary>A Yes/No box has no Cancel, so Esc does nothing there.</summary>
    [Fact]
    public void ATypoCorrection_GetsNo_AfterEsc() =>
        Assert.Equal(new[] { Esc, Esc, Esc, DialogAnswer.Act.No }, Sent(editOpen: true, buttons: 2, escCloses: false));

    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void WithoutEscGettingThere_ARefusalGetsNothingElse(int? buttons) =>
        Assert.Empty(Sent(editOpen: true, buttons: buttons, pressWorks: false));

    [Theory]
    [InlineData(null)]
    [InlineData(3)]
    public void No_IsOnlyForTwoButtons(int? buttons) =>
        Assert.DoesNotContain(DialogAnswer.Act.No, Sent(editOpen: true, buttons: buttons, escCloses: false));
}

/// <summary>A close that comes before the formula entered is in its cell.</summary>
public class CloseHoldTests
{
    [Theory]
    [InlineData(true, false, true, true)]
    [InlineData(false, false, true, false)] // a macro's Workbook.Close
    [InlineData(true, true, true, false)] // Windows is shutting down
    [InlineData(true, false, false, false)] // another workbook's, or nothing on its way
    public void HeldOnlyForTheUsersOwnFormula(bool usersOwn, bool endsSession, bool goingIn, bool held) =>
        Assert.Equal(held, new CloseHold().Holds(usersOwn, endsSession, goingIn, 0, 0));

    [Fact]
    public void ClosingAgain_IsHeldUntilTheFormulaIsIn()
    {
        var hold = new CloseHold();
        Assert.True(hold.Holds(true, false, true, 0, 0));
        Assert.True(hold.Holds(true, false, true, 0, 200));
        Assert.True(hold.End());
        Assert.False(hold.Holds(true, false, false, 0, 300));
        Assert.False(hold.End());
    }

    [Fact]
    public void ACommitThatHangs_DoesntKeepExcelOpen()
    {
        var hold = new CloseHold();
        Assert.True(hold.Holds(true, false, true, int.MaxValue - 200, int.MaxValue - 100)); // the clock turns over
        Assert.False(hold.Holds(true, false, true, int.MaxValue - 200, unchecked(int.MaxValue - 100 + CloseHold.LongestMs)));
    }

    [Theory]
    [InlineData(100, false, true)] // a double click
    [InlineData(600, false, false)]
    [InlineData(600, true, true)] // Alt+F4 held down
    [InlineData(6000, true, false)]
    [InlineData(600000, false, false)]
    public void StillEditing_ClosingAgainGivesItUp(int later, bool isRepeat, bool held)
    {
        var hold = new CloseHold();
        Assert.True(hold.HoldsEdit(false, true, 0, false, 0));
        Assert.Equal(held, hold.HoldsEdit(false, true, 0, isRepeat, later));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)] // nothing typed
    public void StillEditing_NotHeld(bool endsSession, bool typed) =>
        Assert.False(new CloseHold().HoldsEdit(endsSession, typed, 0, false, 0));

    [Fact]
    public void TheNextEdit_IsHeldAgain()
    {
        var hold = new CloseHold();
        Assert.True(hold.HoldsEdit(false, true, 0, false, 0));
        hold.NoteNewEdit();
        Assert.True(hold.HoldsEdit(false, true, 0, false, 5000));
    }

    [Fact]
    public void TypedOnSince_IsHeldAgain()
    {
        var hold = new CloseHold();
        Assert.True(hold.HoldsEdit(false, true, 0, false, 0));
        Assert.True(hold.HoldsEdit(false, true, 3000, false, 5000));
        Assert.False(hold.HoldsEdit(false, true, 3000, false, 6000));
    }

    [Fact]
    public void RefusedSince_IsHeldAgain()
    {
        var hold = new CloseHold();
        Assert.True(hold.HoldsEdit(false, true, 0, false, 0));
        hold.End();
        Assert.True(hold.HoldsEdit(false, true, 0, false, 5000));
    }

    [Fact]
    public void HeldBeforeThisEnter_IsHeldAgain()
    {
        var hold = new CloseHold();
        Assert.True(hold.Holds(true, false, true, -5000, 0)); // a first edit that opened slowly, no Enter yet
        Assert.True(hold.Holds(true, false, true, 8000, 8010));
        Assert.True(hold.Holds(true, false, true, 8000, 12000));
        Assert.False(hold.Holds(true, false, true, 8000, 14000));
    }

    [Fact]
    public void AnOldHold_DoesntCountForTheNextFormula()
    {
        var hold = new CloseHold();
        Assert.True(hold.Holds(true, false, true, 0, 0));
        Assert.True(hold.Holds(true, false, true, 0, 60000));
    }
}

public class CommitRouteTests
{
    private static readonly TypingLocale Uk = new(",", ".", false, true);

    [Theory]
    [InlineData("=SUM(A1,2)", "0%")]
    [InlineData("hello", "0%")]
    [InlineData("12", "General")]
    public void ThroughExcel_WhenPastedTextMeansTheSame(string text, string format) =>
        Assert.Null(CommitRoute.WhyDirect(text, "excel", Uk, format));

    [Theory]
    [InlineData("01/02/2027", true)]
    [InlineData("hello", true)]
    [InlineData("1.5", false)]
    [InlineData("=DATE(2027,2,1)", false)]
    [InlineData("", false)]
    public void WrittenDirectly_ADateIsReadInTheUsersOrder(string text, bool local) =>
        Assert.Equal(local, CommitRoute.IsLocal(text));

    [Fact]
    public void Directly_WhenExcelWouldReadTheTextDifferently()
    {
        Assert.NotNull(CommitRoute.WhyDirect("=A1", "direct", Uk, "General"));
        Assert.NotNull(CommitRoute.WhyDirect("=A1", "excel", Uk with { ListSeparator = ";" }, "General"));
        Assert.NotNull(CommitRoute.WhyDirect("=A1", "excel", Uk with { R1C1 = true }, "General"));
        Assert.NotNull(CommitRoute.WhyDirect("=A1", "excel", Uk with { English = false }, "General"));
        Assert.NotNull(CommitRoute.WhyDirect("1.5", "excel", Uk, "0.0%"));
        Assert.NotNull(CommitRoute.WhyDirect("1.5", "excel", Uk with { DecimalSeparator = "," }, "General"));
    }
}

public class UndoStepsTests
{
    [Fact]
    public void UndoneStepsComeBack_UntilSomethingNewIsDone()
    {
        var steps = new UndoSteps<string>();
        steps.Add("a");
        steps.Add("b");
        steps.MarkUndone();
        Assert.Equal(("a", "b"), (steps.NextUndo, steps.NextRedo));
        steps.MarkRedone();
        Assert.Equal(("b", null), (steps.NextUndo, steps.NextRedo));
        steps.MarkUndone();
        steps.Add("c");
        Assert.Equal(("c", null), (steps.NextUndo, steps.NextRedo));
    }

    [Fact]
    public void TheOldestStepGoes_PastTheLimit()
    {
        var steps = new UndoSteps<string>();
        for (var i = 0; i <= UndoSteps<string>.Max; i++)
            steps.Add(i.ToString());
        for (var i = 1; i < UndoSteps<string>.Max; i++)
            steps.MarkUndone();
        Assert.Equal("1", steps.NextUndo);
    }
}

public class EvalShortenerTests
{
    [Theory]
    [InlineData("=LET( a, 1,\n  b, a+1,\n  c, 9,\n  b * 2 )", "LET(a,1,b,a+1,b*2)")]
    [InlineData("=2*LET(a, 1, B1+1)", "2*(B1+1)")]
    [InlineData("=SUM(LET(a, 1, B1+1))", "SUM(B1+1)")]
    [InlineData("=LET(f, LAMBDA(x, x), F(2))", "LET(f,LAMBDA(x,x),F(2))")]
    [InlineData("=SUM(Sheet1!A1:B2, Sheet2!A1)", "SUM(A1:B2,Sheet2!A1)")]
    [InlineData("=LET(d, 2, SUM(Sheet1!d:d)*d)", "LET(d,2,SUM(Sheet1!d:d)*d)")]
    [InlineData("=A1:B5 B2:C3", "A1:B5 B2:C3")]
    [InlineData("=\"a  b\" & TEXT(A1, \"0, 0\")", "\"a  b\"&TEXT(A1,\"0, 0\")")]
    public void Shorter_MeaningTheSame(string formula, string expected) =>
        Assert.Equal(expected, EvalShortener.Shorten(formula, "Sheet1"));

    [Fact]
    public void LongNames_AreShortened_InTheirOwnScopes()
    {
        var name = new string('n', 90);
        Assert.Equal("LET(b,a:a,MAP(b,LAMBDA(d,[e],d+SUM(b))))",
            EvalShortener.Shorten($"=LET({name}, a:a, MAP({name}, LAMBDA(x_value, [other], x_value + SUM({name}))))", "Sheet1"));
    }

    [Fact]
    public void TooLong_OrUnreadable_IsNull()
    {
        Assert.Null(EvalShortener.Shorten("=\"" + new string('x', 300) + "\"", null));
        Assert.Null(EvalShortener.Shorten("=SUM(1", null));
        // n(…) could be the parameter or Excel's N: too long to leave, too risky to rename.
        Assert.Null(EvalShortener.Shorten($"=LAMBDA(n, {new string('z', 250)}, n(1)+n)(1,2)", null));
    }
}

public class EvalSafetyTests
{
    [Theory]
    [InlineData("=SUM(INDIRECT(\"A1\"))")]
    [InlineData("=T[@Price]*2")]
    [InlineData("=SUM(@A1:A3)")]
    [InlineData("=[Other.xlsx]Sheet1!A1+1")]
    [InlineData("=SUM('C:\\x\\[Other.xlsx]Sheet 1'!A1:A3)")]
    [InlineData("=Other.xlsx!rate")]
    [InlineData("=CUBEVALUE(\"x\")")]
    public void WhatEvaluateGetsWrong_IsRuledOut(string formula) => Assert.NotNull(EvalSafety.Of(formula).Why);

    [Theory]
    [InlineData("=ROW()", false, true)]
    [InlineData("=ROW(A1)", false, false)]
    [InlineData("=A1", false, false)]
    [InlineData("=Sheet1!A1", true, true)]
    [InlineData("=Sheet1!A:A", true, true)]
    [InlineData("=Sheet1!$1:$1", true, false)]
    [InlineData("=Sheet1!$A$1", true, false)]
    public void DependingOnTheCell(string formula, bool isName, bool expected) =>
        Assert.Equal(expected, EvalSafety.Of(formula, isName).ReadsPosition);

    [Fact]
    public void NamesToFollow_AreTheWorkbooks_NotTheFormulasOwn()
    {
        var safety = EvalSafety.Of("=LET(a, rate, MAP(a, LAMBDA(x, MYFN(x) + SUM(A1, TRUE))))");
        Assert.Equal(new[] { "MYFN" }, safety.Calls);
        Assert.Equal(new[] { "rate" }, safety.Names);
    }
}

public class HiddenSheetCheckTests
{
    private static string? WhyNot(string formula, bool sameAddress = true, params (string Name, string? RefersTo, bool IsLocal)[] names) =>
        Check(formula, sameAddress, names).WhyNot;

    private static HiddenSheetVerdict Check(string formula, bool sameAddress, params (string Name, string? RefersTo, bool IsLocal)[] names) =>
        HiddenSheetCheck.Of(formula, sameAddress, n => names.Where(d => string.Equals(d.Name, n, StringComparison.OrdinalIgnoreCase))
            .Select(d => new FoundName(d.RefersTo, d.IsLocal)).FirstOrDefault());

    [Theory]
    [InlineData("=INDIRECT(\"B2\")*2", "INDIRECT")]
    [InlineData("=SUM(IF(TRUE,indirect(\"B\"&2)))", "INDIRECT")]
    [InlineData("=MAP(Sheet1!A1:A3,INDIRECT)", "INDIRECT")]
    [InlineData("=CELL(\"address\")", "CELL")]
    [InlineData("=_xlfn.SHEET()", "SHEET")]
    [InlineData("=SHEETS()", "SHEETS")]
    [InlineData("=INFO(\"numfile\")", "INFO")]
    [InlineData("=LET(cell,Sheet1!B2,CELL(\"address\",cell))", "CELL")]
    [InlineData("=LAMBDA(cell,CELL(\"address\",cell))(Sheet1!B2)", "CELL")]
    [InlineData("=LET(indirect,1,INDIRECT(\"B2\")+indirect)", "INDIRECT")]
    public void WhatDependsOnTheSheet_GivesNoValue(string formula, string function) =>
        Assert.Equal($"No value: {function} depends on the sheet the formula is on.", WhyNot(formula));

    [Theory]
    [InlineData("=\"INDIRECT(\"&1")]
    [InlineData("=LET(cell, 1, sheet, 2, info, 3, cell+sheet+info)")]
    [InlineData("=LAMBDA(indirect, indirect+1)(2)")]
    [InlineData("=SUMIFS(Data!C:C,Data!A:A,Sales[@Item])")]
    [InlineData("=SUM(A:A)*@Sheet1!B1:B3")]
    [InlineData("=SUM(Data!1:1)*@Sheet1!B1:B3")]
    [InlineData("=IFERROR(Data!#REF!,1)")]
    [InlineData("=ROW()+COLUMN()")]
    [InlineData("=SUM(@Sheet1!A1:A3)")]
    [InlineData("=SUM(Sales[Price])")]
    [InlineData("=OFFSET(Sheet1!A1,1,0)")]
    public void WhatDoesnt_StillGivesOne(string formula) => Assert.Null(WhyNot(formula));

    [Theory]
    [InlineData("=ROW()")]
    [InlineData("=@Sheet1!A1:A3")]
    [InlineData("=Sales[@Price]")]
    [InlineData("=here")]
    public void AtAnotherAddress_WhatReadsItsCellGivesNone(string formula)
    {
        var here = ("here", "=Sheet1!B2", false);
        Assert.NotNull(WhyNot(formula, sameAddress: false, here));
        Assert.Null(WhyNot(formula, sameAddress: true, here));
    }

    [Fact]
    public void NamesAreFollowed_NestedOnesToo()
    {
        var outer = ("OUTER", "=LAMBDA(x, INNER(x)+1)", false);
        Assert.Equal("No value: INDIRECT, used in INNER, depends on the sheet the formula is on.",
            WhyNot("=OUTER(1)", true, outer, ("INNER", "=LAMBDA(y, SUM(INDIRECT(y)))", false)));
        Assert.Null(WhyNot("=OUTER(1)", true, outer, ("INNER", "=LAMBDA(y, IF(y>9, y, INNER(y+1)))", false)));
    }

    [Theory]
    [InlineData("=Other.xlsx!rate")]
    [InlineData("=Other.xlam!MYUDF(1)")]
    [InlineData("=old")]
    [InlineData("=hidden+1")]
    [InlineData("=broken+1")]
    [InlineData("=away")]
    [InlineData("=mine")]
    public void WhatCantBeLookedInto_GivesNone(string formula) =>
        Assert.StartsWith("No value: ", WhyNot(formula, true, ("hidden", null, false), ("broken", "=SUM(", false), ("old", "=GET.CELL(48,A1)", false),
            ("away", "=!$B$2", false), ("mine", "=Sheet1!$B$2", true)));

    [Fact]
    public void AnotherAddInsFunction_GivesAValueWithAHint()
    {
        Assert.Equal(new HiddenSheetVerdict(null, "MYUDF, OTHER"),
            Check("=MYUDF(1)+FN(2)", true, ("FN", "=LAMBDA(x, OTHER(x))", false)));
        Assert.Equal(new HiddenSheetVerdict(null), Check("=SUM(1)", true));
        Assert.Equal(new HiddenSheetVerdict(null, "MYUDF"), Check("=MYUDF(A:A)", true));
        Assert.Null(Check("=MYUDF(INDIRECT(\"A1\"))", true).FromAddIn);
        Assert.NotNull(Check("=MYUDF(INDIRECT(\"A1\"))", true).WhyNot);
    }

    [Fact]
    public void AnUnknownNameThatIsntCalled_IsATable() => Assert.Null(WhyNot("=ROWS(Sales)"));
}

public class UndoConfirmTests
{
    private static readonly DateTime T0 = new(2027, 1, 1);

    [Fact]
    public void AskingAgain_GoesAhead_Once()
    {
        var confirm = new UndoConfirm();
        Assert.False(confirm.GoesAhead("b", true, T0));
        Assert.False(confirm.GoesAhead("b", true, T0.AddMilliseconds(50))); // the same press, a second value
        Assert.True(confirm.GoesAhead("b", true, T0.AddSeconds(2)));
        Assert.False(confirm.GoesAhead("b", true, T0.AddSeconds(3)));
    }

    [Fact]
    public void TooLate_AnotherWorkbook_OrNotTheUser_AsksAgain()
    {
        var confirm = new UndoConfirm();
        Assert.False(confirm.GoesAhead("b", true, T0));
        Assert.False(confirm.GoesAhead("b", false, T0.AddSeconds(1)));
        Assert.False(confirm.GoesAhead("other", true, T0.AddSeconds(1)));
        Assert.False(confirm.GoesAhead("other", true, T0.AddSeconds(9)));
    }
}

public class SheetEvaluatorTests
{
    [Theory]
    [InlineData("A1", 1048576, 1, true)]
    [InlineData("A2", 1048576, 1, false)]
    [InlineData("XFD5", 1, 2, false)]
    public void FitsFrom_TheSheetsEdge(string address, int rows, int cols, bool fits) =>
        Assert.Equal(fits, SheetEvaluator.FitsFrom(address, rows, cols));

    [Fact]
    public void QuietWaits_ALockStillWaitsForItsOwner_AndTheContextComesBack()
    {
        var gate = new object();
        using var taken = new ManualResetEventSlim();
        var released = false;
        var before = SynchronizationContext.Current;
        var other = new Thread(() =>
        {
            lock (gate)
            {
                taken.Set();
                Thread.Sleep(100);
                released = true;
            }
        });
        other.Start();
        taken.Wait();

        using (QuietWaits.Begin())
            lock (gate)
                Assert.True(released);

        other.Join();
        Assert.Same(before, SynchronizationContext.Current);
    }

    [Fact]
    public void HookLock_KeepsOthersOut_AndLetsItsOwnerInAgain()
    {
        var gate = new HookLock();
        var count = 0;
        var threads = Enumerable.Range(0, 4).Select(_ => new Thread(() =>
        {
            for (var n = 0; n < 20000; n++)
                using (gate.Enter())
                using (gate.Enter())
                    count++;
        })).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());

        Assert.Equal(80000, count);
    }

    [Fact]
    public void HeldKeys_KeyTheBusyThreadTakesLate_GoesBeforeTheOtherThreads()
    {
        var held = new HeldKeys();
        held.Add(new KeyStroke('S', false), onFirstThread: true);
        held.Add(new KeyStroke('M', false), onFirstThread: false);
        held.Add(new KeyStroke('U', false), onFirstThread: true);

        Assert.Equal("SUM", string.Concat(held.Select(k => (char)k.Vk)));
    }

    [Fact]
    public void HeldKeys_HandedOverAgain_KeysSoFarStayFirst()
    {
        var held = new HeldKeys();
        held.Add(new KeyStroke('1', false), onFirstThread: true);
        held.Add(new KeyStroke('2', false), onFirstThread: false);
        held.HandOver();
        held.Add(new KeyStroke('4', false), onFirstThread: false);
        held.Add(new KeyStroke('3', false), onFirstThread: true);

        Assert.Equal("1234", string.Concat(held.Select(k => (char)k.Vk)));
    }
}

public class CellViewTests
{
    [Theory]
    [InlineData(true, false, false, false, CellView.Covered)]
    [InlineData(false, false, false, false, CellView.Excels)]
    [InlineData(false, false, false, true, CellView.Covered)]
    [InlineData(false, true, false, false, CellView.Spilled)]
    [InlineData(false, true, false, true, CellView.Spilled)]
    [InlineData(true, false, true, true, CellView.Excels)]
    public void WhoShowsTheCell(bool hasFormula, bool spilled, bool legacyArray, bool all, object expected) =>
        Assert.Equal((CellView)expected, CellViews.Of(hasFormula, spilled, legacyArray, all));
}

public class AtCellTests
{
    [Fact]
    public void WidensFromTheCell_AndStaysOnScreen()
    {
        Assert.Equal(new PixelRect(100, 50, 400, 20), OverlayGeometry.AtCell(new PixelRect(100, 50, 64, 20), 400, 0, 1000));
        Assert.Equal(new PixelRect(600, 50, 400, 20), OverlayGeometry.AtCell(new PixelRect(900, 50, 64, 20), 400, 0, 1000));
        Assert.Equal(new PixelRect(0, 50, 1000, 20), OverlayGeometry.AtCell(new PixelRect(900, 50, 64, 20), 4000, 0, 1000));
    }
}

public class OpeningTests
{
    [Fact]
    public void Opens()
    {
        var opening = new Opening(() => 0);
        Assert.False(opening.IsSettled);
        Assert.True(opening.Start());
        Assert.True(opening.TakeKeyboard());
        Assert.False(opening.IsSettled);
        opening.Opened();
        Assert.True(opening.IsSettled);
        Assert.True(opening.IsOpen);
    }

    [Fact]
    public void Fails()
    {
        var opening = new Opening(() => 0);
        Assert.True(opening.Start());
        opening.Fail();
        Assert.True(opening.IsSettled);
        Assert.True(opening.IsGivenUp);
        Assert.False(opening.IsOpen);
    }

    [Fact]
    public void NotBegunInTime_ItMayNotBegin()
    {
        var now = 0;
        var opening = new Opening(() => now);
        Look(opening, ref now, Opening.StartMs + 100);
        Assert.True(opening.IsGivenUp);
        Assert.False(opening.Start());
        Assert.False(opening.IsOpen);
    }

    [Fact]
    public void NotReadyInTime_ItMayNotTakeTheKeyboard()
    {
        var now = 0;
        var opening = new Opening(() => now);
        Assert.True(opening.Start());
        Look(opening, ref now, Opening.StartMs + 100);
        Assert.False(opening.IsSettled);
        Look(opening, ref now, Opening.FocusMs);
        Assert.True(opening.IsGivenUp);
        Assert.False(opening.TakeKeyboard());
    }

    [Fact]
    public void WithTheKeyboard_ItIsntGivenUp()
    {
        var now = 0;
        var opening = new Opening(() => now);
        Assert.True(opening.Start());
        Assert.True(opening.TakeKeyboard());
        Look(opening, ref now, Opening.FocusMs * 3);
        Assert.False(opening.IsSettled);
    }

    [Fact]
    public void TellsHowLongTheOverlayTook()
    {
        var clock = 1000.0;
        var opening = new Opening(() => 0, () => clock);
        Assert.Equal("its turn never, goes for the keyboard never, has it never", opening.Times);
        clock += 2.5;
        opening.Start();
        clock += 30;
        opening.TakeKeyboard();
        clock += 10;
        opening.Opened();
        Assert.Equal("its turn after 2.5 ms, goes for the keyboard after 32.5 ms, has it after 42.5 ms", opening.Times);
    }

    [Fact]
    public void ExcelBusy_DoesntCount()
    {
        var now = 0;
        var opening = new Opening(() => now);
        Assert.True(opening.Start());
        Look(opening, ref now, 100);
        now += 20000;
        Assert.False(opening.IsSettled);
        Assert.True(opening.TakeKeyboard());
    }

    /// <summary>As Excel's timer does.</summary>
    private static void Look(Opening opening, ref int now, int ms)
    {
        for (var i = 0; i < ms; i += 10, now += 10)
            _ = opening.IsSettled;
    }
}
