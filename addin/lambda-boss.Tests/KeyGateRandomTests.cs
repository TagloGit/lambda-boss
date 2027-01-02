using System.Text;

using LambdaBoss.FormulaBar.Editor;
using LambdaBoss.FormulaBar.Undo;

using Xunit;

namespace LambdaBoss.Tests;

/// <summary>
///     The key gate through thousands of random typings, on a small model of Windows, Excel and the
///     overlay: formulas typed on without a pause, both Shifts, Ctrl, Alt, Win, refused formulas,
///     other programs coming in front, Excel or the overlay busy, an overlay that doesn't open, Caps Lock,
///     AltGr, keys held down, keys Windows won't take, releases that never come, clicks on the sheet,
///     another workbook of this Excel coming in front. Each seed is one typing.
/// </summary>
public partial class KeyGateRandomTests
{
    [Fact]
    public void EveryKeyArrivesOnceInOrder_AndNoModifierStaysDown() => AllGoRight(gaps: false);

    /// <summary>
    ///     The user presses keys, or switches programs, just as ours are sent: after the last look at the
    ///     keyboard, before they are in the queue. F2 with Alt was Save As. Left out, as rare on top of
    ///     rare: AltGr or Caps Lock in that moment, and Excel hanging for over 10 s.
    /// </summary>
    [Fact]
    public void KeysPressedJustAsOursAreSent_DontChangeThem() => AllGoRight(gaps: true);

    /// <summary>The user goes to another workbook of this Excel between a commit's F2, paste and Enter.</summary>
    [Fact]
    public void AnotherWorkbookInFront_GetsNoneOfACommitsKeys() => AllGoRight(gaps: false, books: true);

    /// <summary>
    ///     Known to go wrong now and then, and counted here so that it doesn't grow: to the other workbook and
    ///     back, typing in both, before the keys of the first have been played; and typing on right after a
    ///     click that led to the other workbook.
    /// </summary>
    [Fact]
    public void ThereAndBackBetweenWorkbooks_SeldomGoesWrong() => AllGoRight(gaps: false, thereAndBack: true, allowed: KnownFaults);

    private const int KnownFaults = 2; // of 6000; 7 of 20,000

    /// <summary>A click on the title bar or the ribbon takes the keyboard from the overlay in the middle of a play-back.</summary>
    [Fact]
    public void TheKeyboardGoesToExcelDuringAPlayBack_NothingIsTypedThere() => AllGoRight(gaps: false, moves: true, allowed: KnownMoves);

    private const int KnownMoves = 3; // of 6000; 6 of 20,000, with a click in every third play-back

    /// <summary>
    ///     Of 6000; 412 before the gate knew where Enter was typed. In two of the three read, this model takes another Enter for the
    ///     one dealt with; in one both threads hang for seconds.
    /// </summary>
    private const int KnownPulledBack = 4;

    /// <summary>
    ///     Of 6000: lost with the message though the user hasn't changed windows, as an opening failed or a click came
    ///     within milliseconds of the key. None when typing straight on: see <see cref="Keys" />.
    /// </summary>
    private const int KnownUntold = 12;
    private const string PulledBack = "and was pulled back";

    /// <summary>
    ///     The user goes to the other workbook with a formula open, and types on there. Of 6000; 623 when a key that
    ///     came just as the overlay took the keyboard was left to Excel. The rest is older and has other causes.
    /// </summary>
    [Fact]
    public void TypingInTheOtherWorkbook_GoesIntoTheOpenFormula()
    {
        const int known = 112;
        var faults = Enumerable.Range(1, 6000).Select(seed => new Typing(seed, toGrid: true).Run()).Where(f => f is not null).ToList();
        Assert.DoesNotContain(faults, f => f!.Contains("was left to Excel"));
        Assert.True(faults.Count <= known, $"{faults.Count} of 6000 went wrong, {known} known");
    }

    /// <summary>A key that can't be put in its place: the formula's next Enter is kept once, so it isn't entered with a hole.</summary>
    [Fact]
    public void AKeyThatCameTooLate_KeepsTheNextEnter()
    {
        var world = new StillWorld();
        var gate = new GateKeeper(world);
        gate.LoseKey(new KeyStroke('5', false));
        world.Now += 5000;
        gate.LookForPause();
        gate.LookForPause();
        Assert.True(gate.Takes(new KeyStroke(CommitKeys.VkReturn, false), ours: false), "its Enter is kept");
        Assert.False(gate.Takes(new KeyStroke(CommitKeys.VkReturn, true), ours: false), "");
        world.Now += 5000;
        gate.LookForPause();
        Assert.False(gate.Takes(new KeyStroke(CommitKeys.VkReturn, false), ours: false), "the second one is meant");
    }

    /// <summary>The formula is whole: the next Enter enters it, and nothing is said of keys after an Enter that never came.</summary>
    [Fact]
    public void AnEnterThatCameTooLate_IsOnlyPressedAgain()
    {
        var world = new StillWorld();
        var gate = new GateKeeper(world);
        gate.LoseKey(new KeyStroke(CommitKeys.VkReturn, false));
        Assert.Equal((1, false), (world.LostKeys, world.AfterEnter));
        world.Now += 5000;
        gate.LookForPause();
        gate.LookForPause();
        Assert.False(gate.Takes(new KeyStroke(CommitKeys.VkReturn, false), ours: false), "");
    }

    private static void AllGoRight(bool gaps, bool books = false, bool thereAndBack = false, int allowed = 0, bool moves = false)
    {
        var faults = Enumerable.Range(1, 6000).Select(seed => (seed, fault: new Typing(seed, gaps: gaps, books: books, thereAndBack: thereAndBack, moves: moves).Run())).Where(r => r.fault is not null).ToList();

        var pulledBack = faults.RemoveAll(f => f.fault!.Contains(PulledBack));
        Assert.True(pulledBack <= KnownPulledBack, $"{pulledBack} of 6000 times the user was pulled back to the formula's workbook, {KnownPulledBack} known");
        var untold = faults.RemoveAll(f => f.fault!.Split('\n')[0].Contains(GateKeeper.OrderUnknown));
        Assert.True(untold <= KnownUntold, $"{untold} of 6000 times keys were lost for their order, {KnownUntold} known");
        Assert.True(faults.Count <= allowed, $"{faults.Count} of 6000 typings went wrong, {allowed} known, first:\n"
                                             + string.Join("\n", faults.Take(5).Select(f => $"seed {f.seed}: {f.fault}")));
    }

    /// <summary>A click kept behind keys that never come back doesn't hold up the next one.</summary>
    [Fact]
    public void AClickBehindALostPlayBack_GoesWithIt_AndTheNextGetsItsTurn()
    {
        var world = new StillWorld();
        var gate = new GateKeeper(world);
        gate.Hold();
        gate.Takes(new KeyStroke(0x41, false), ours: false);
        gate.Release(gate.HoldNumber);
        var turns = 0;
        gate.KeepClick(_ => turns++, committing: false);
        world.Now += 3000; // the A went to another window
        gate.LookAgain();
        Assert.Equal((0, 2), (turns, world.LostKeys));

        world.Now += 500;
        gate.LookForPause();
        gate.KeepClick(_ => turns++, committing: false);
        Assert.Equal(1, turns);
    }

    /// <summary>Enter was refused, by Excel or because the names came too late: the formula is whole, and the next Enter is meant.</summary>
    [Theory]
    [InlineData(GateKeeper.Refused, false)]
    [InlineData("any other reason", true)]
    public void KeysTypedAfterARefusedEnter_LeaveNoHole(string why, bool hole)
    {
        var world = new StillWorld();
        var gate = new GateKeeper(world);
        gate.Hold();
        gate.Takes(new KeyStroke('A', false), ours: false);
        gate.Drop(why);
        Assert.Equal((1, !hole), (world.LostKeys, world.AfterEnter));
        world.Now += 500;
        gate.LookForPause();
        Assert.Equal(hole, gate.Takes(new KeyStroke(CommitKeys.VkReturn, false), ours: false));
    }

    /// <summary>A key and a click kept while the user is in another program.</summary>
    [Theory]
    [InlineData(false, 1, true)]
    [InlineData(true, 1, false)] // back by a click: on another cell, perhaps
    [InlineData(false, 2, false)] // back in another workbook
    public void KeptWhileAway_GoOnOnlyWhereTheyWereMeant(bool byClick, int window, bool goOn)
    {
        var world = new StillWorld();
        var gate = new GateKeeper(world);
        var turns = 0;
        gate.Hold();
        gate.Takes(new KeyStroke(0x41, false), ours: false);
        gate.KeepClick(_ => turns++, committing: false);
        world.Front = FrontWindow.Other;
        gate.Release(gate.HoldNumber);
        Assert.Empty(world.Sent);

        (world.Front, world.Window) = (FrontWindow.Ours, window);
        if (byClick)
            gate.NoteClick();
        for (var i = 0; i < 3; i++)
        {
            world.Now += 50;
            gate.LookAgain();
        }

        foreach (var key in world.Sent.ToList())
            gate.Takes(key, ours: true);

        Assert.Equal(goOn, world.Sent.Contains(new KeyStroke(0x41, false)));
        Assert.Equal(goOn ? 1 : 0, turns);
        Assert.Equal(goOn ? 0 : 2, world.Gone.Count);
    }

    /// <summary>
    ///     Excel's save question opens: the end of a formula became the file's name. Before the keys are played
    ///     back, or as they arrive.
    /// </summary>
    [Theory]
    [InlineData(false, 200, true)]
    [InlineData(false, 3000, false)]
    [InlineData(true, 200, true)]
    [InlineData(true, 3000, false)]
    public void ADialogGetsNoneOfTheKeptKeys(bool onTheirWay, int openFor, bool goOn)
    {
        var world = new StillWorld { IsInCells = onTheirWay };
        var gate = new GateKeeper(world);
        gate.Hold();
        gate.Takes(new KeyStroke('A', false), ours: false);
        gate.Takes(new KeyStroke(CommitKeys.VkReturn, false), ours: false);
        gate.Release(gate.HoldNumber);
        if (onTheirWay)
        {
            world.IsInCells = false;
            foreach (var key in world.Sent.ToList())
                Assert.True(gate.Takes(key, ours: true), "the dialog isn't given it");
            world.Sent.Clear();
        }

        for (var ms = 0; ms < openFor; ms += 50)
        {
            gate.LookAgain();
            world.Now += 50;
        }

        Assert.Empty(world.Sent);
        world.IsInCells = true;
        gate.LookAgain();
        Assert.Equal(goOn ? 2 : 0, world.Sent.Count);
        Assert.Equal(goOn ? 0 : 2, world.LostKeys);
    }

    /// <summary>=A1+ without its click: neither Enter nor a click on another cell enters it, until the user has paused.</summary>
    [Fact]
    public void AClickThatFails_TakesTheRestOfTheBurstWithIt()
    {
        var world = new StillWorld();
        var gate = new GateKeeper(world);
        var turns = new List<int>();
        gate.KeepClick(turns.Add, committing: false);
        gate.PutBack(turns[0], busy: false);
        gate.EndTurn(turns[0], done: false);

        Assert.True(gate.Takes(new KeyStroke(CommitKeys.VkReturn, false), ours: false), "Enter is dropped");
        gate.KeepClick(turns.Add, committing: false);
        Assert.Single(turns);
        Assert.Equal(3, world.LostKeys);

        world.Now += 500;
        gate.LookForPause();
        gate.KeepClick(turns.Add, committing: false);
        Assert.Equal(2, turns.Count);
        gate.PutBack(turns[1], busy: false);
        gate.KeepClick(turns.Add, committing: false);
        Assert.True(gate.KeepsMove(), "the click would enter it: not with a hole in it");
        gate.EndTurn(turns[1], done: true);
        Assert.Equal((3, 2), (world.KeptFor, turns.Count)); // the click after it went too
        Assert.False(gate.KeepsMove(), "said once");
    }

    /// <summary>Times as (left, back, Excel last free, now); a click made before leaving was waiting all that time.</summary>
    [Theory]
    [InlineData(null, null, 900, 1000, 0)]
    [InlineData(500, 600, 900, 1000, 0)] // back, and Excel has been free since: an ordinary one
    [InlineData(500, null, 900, 1000, 1)]
    [InlineData(500, 990, 900, 1000, 1)]
    [InlineData(500, 600, 400, 1000, 2)] // Excel was busy from before the user left
    [InlineData(500, null, 400, 1000, 2)]
    [InlineData(500, 600, 550, 1000, 2)]
    public void AClickTakenLate_IsntTakenForOneThatBringsTheUserBack(int? left, int? back, int freeAt, int now, int origin) =>
        Assert.Equal((ClickOrigin)origin, GateKeeper.OriginOf(left, back, freeAt, now));

    /// <summary>Nothing happens in it but time.</summary>
    /// <summary>=SUM: the S is in, and then a click on the title bar gives Excel the keyboard.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)] // the editor can't have it back
    public void AfterAClickOnTheTitleBar_TheEditorGetsTheRest_OrNobody(bool comesBack)
    {
        var world = new StillWorld();
        var gate = new GateKeeper(world);
        gate.Hold();
        foreach (var vk in new ushort[] { 'S', 'U', 'M', CommitKeys.VkReturn })
            gate.Takes(new KeyStroke(vk, false), ours: false);
        world.IsOverlayOpen = true;
        world.OnExcelThread = false;
        gate.Release(gate.HoldNumber);
        var sent = world.Sent.ToList();
        world.Sent.Clear();
        Assert.False(gate.Takes(sent[0], ours: true), "the editor gets the S");
        world.HasOverlayKeyboard = false;
        // The M comes to the editor before Excel has looked at the U.
        Assert.True(gate.Takes(sent[2], ours: true), "the M waits for the U");
        world.OnExcelThread = true;
        Assert.True(gate.Takes(sent[1], ours: true), "Excel isn't given the U");
        Assert.True(gate.Takes(sent[3], ours: true), "nor Enter");
        Assert.True(gate.Takes(new KeyStroke('X', false), ours: false), "what is typed on waits behind them");
        gate.LookAgain();
        Assert.Equal((1, 0), (world.Asked, world.Sent.Count));

        world.OnExcelThread = false;
        gate.LookAgain();
        Assert.Equal((11, 0), (world.Asked, world.Sent.Count));
        world.HasOverlayKeyboard = comesBack;
        gate.LookAgain();
        world.Now += 2100;
        gate.LookAgain();
        Assert.Equal(comesBack ? "UM\rX" : "", new string(world.Sent.Select(k => (char)k.Vk).ToArray()));
        Assert.Equal(comesBack ? 0 : 4, world.LostKeys);
    }

    /// <summary>The release never comes, whatever the reason: the user is told, and the keyboard is theirs.</summary>
    [Theory]
    [InlineData(false, 49)]
    [InlineData(true, 200)] // one more, as it starts to hang: the editor's thread hangs
    public void KeysThatNothingTakes_AreGivenUp(bool hung, int ticks)
    {
        var world = new StillWorld();
        var gate = new GateKeeper(world);
        gate.Hold();
        gate.Takes(new KeyStroke('A', false), ours: false);
        world.Front = FrontWindow.Other;
        for (var i = 0; i < 200; i++)
            gate.LookForStall(busy: false, hung: false); // the user is away
        world.Front = FrontWindow.Ours;
        for (var i = 0; i < 200; i++)
            gate.LookForStall(busy: true, hung: false);
        for (var i = 0; i < ticks; i++)
            gate.LookForStall(busy: false, hung);
        Assert.Equal((0, false), (world.LostKeys, gate.IsIdle));
        gate.LookForStall(busy: false, hung);
        Assert.Equal((1, true), (world.LostKeys, gate.IsIdle));
    }

    /// <summary>
    ///     Shift was let go after the last key taken, so the play-back presses it, and the release is among the
    ///     keys that wait. However it ends, Shift isn't left down in the program the user is in by then.
    /// </summary>
    [Theory]
    [InlineData(CommitKeys.VkLShift)]
    [InlineData(CommitKeys.VkRShift)]
    [InlineData(CommitKeys.VkLControl)]
    [InlineData(CommitKeys.VkRControl)]
    public void AModifierPlayedBack_IsLetGo_UnlessTheUserHoldsIt(ushort vk)
    {
        foreach (var end in new[] { "away", "fault", "given up", "switched off" })
        foreach (var holds in new[] { false, true })
        {
            var world = new StillWorld();
            var gate = new GateKeeper(world);
            gate.Hold();
            gate.Takes(new KeyStroke(vk, false), ours: false);
            gate.Takes(new KeyStroke('A', false), ours: false);
            gate.Release(gate.HoldNumber);
            Assert.True(world.Down.Contains(vk), "played back");
            if (holds)
                gate.Takes(new KeyStroke('B', false), ours: false);
            else
                gate.Takes(new KeyStroke(vk, true), ours: false);
            if (holds) // pressed again meanwhile, and not let go
            {
                gate.Takes(new KeyStroke(vk, true), ours: false);
                gate.Takes(new KeyStroke(vk, false), ours: false);
            }

            world.Front = end == "given up" ? FrontWindow.Ours : FrontWindow.Other;
            if (end == "away")
                gate.LookAway();
            else if (end == "fault")
                gate.Fail();
            else
                gate.GiveUp(end);
            Assert.True(holds == world.Down.Contains(vk), $"{vk:X2} {end}, held by the user {holds}: down {world.Down.Contains(vk)}");

            var sent = world.Sent.Count + world.Let.Count;
            world.Down.Add(vk); // the user presses it there
            gate.LookAway();
            Assert.True(sent == world.Sent.Count + world.Let.Count, $"{vk:X2} {end}: let go twice");
        }
    }

    /// <summary>
    ///     Enter, then to the other workbook: the formula goes in, the user stays, and what they type there goes
    ///     there. An Enter typed there, on a formula that points to it, leads back.
    /// </summary>
    [Theory]
    [InlineData(1, 2, 2, true, 2)]
    [InlineData(1, 2, 1, true, 1)] // typed on before the switch: for the formula's workbook, and given up
    [InlineData(1, 2, 0, true, 1)]
    [InlineData(2, 2, 2, false, 1)] // pointing
    [InlineData(1, 1, 1, false, 1)]
    public void AfterEnter_TheUserStaysWhereTheyWent(int enteredIn, int wentTo, int typedIn, bool stays, int leadsTo)
    {
        var world = new StillWorld { Window = enteredIn, IsOverlayOpen = true };
        var gate = new GateKeeper(world) { EditWindow = 1 };
        gate.NoteTyped(new KeyStroke(CommitKeys.VkReturn, false));
        gate.Hold(entering: true);
        void Type(int window)
        {
            (world.Window, world.WindowSince) = (window, world.Now);
            world.Now += 50;
            gate.NoteTyped(new KeyStroke('7', false));
            gate.Takes(new KeyStroke('7', false), ours: false);
        }

        if (typedIn != 0)
            Type(typedIn);
        if (typedIn == 0)
        {
            Type(1);
            Type(2);
        }

        world.Window = wentTo;
        Assert.True(gate.HasLeftSinceEnter == stays, $"left {gate.HasLeftSinceEnter}");
        gate.LeadOn(1);
        world.IsOverlayOpen = false;
        gate.Release(gate.HoldNumber);
        for (var i = 0; i < 20; i++)
            gate.LookAgain();
        Assert.True(world.Sent.Any(k => k.Vk == '7') == (leadsTo == wentTo), $"sent {world.Sent.Count}, lost {world.LostKeys}");
        Assert.True(world.Gone.Count == (leadsTo == wentTo ? 0 : typedIn == 0 ? 2 : 1), $"dropped {world.Gone.Count}");
    }

    /// <summary>
    ///     X in the editor, then Y on the sheet: after a change of window it was typed second, though Excel's keys
    ///     otherwise come first. Lost, not played back as YX.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)] // to another program and back
    public void AKeyInTheWrongPlace_IsLost(bool away)
    {
        var world = new StillWorld { OnExcelThread = true };
        var gate = new GateKeeper(world);
        gate.Hold();
        var hold = gate.HoldNumber;
        world.Now = 1100;
        world.OnExcelThread = false;
        gate.Takes(new KeyStroke('X', false), ours: false);
        world.OnExcelThread = true;
        world.Now = 1200;
        if (away)
        {
            world.Front = FrontWindow.Other;
            gate.LookAgain();
            world.Now = 1250;
            world.Front = FrontWindow.Ours;
            gate.LookAgain();
        }
        else
        {
            world.WindowSince = 1200;
        }

        world.Now = 1300;
        Assert.True(gate.Takes(new KeyStroke('Y', false), ours: false), "not left to the program");
        gate.Release(hold);
        for (var i = 0; i < 20; i++)
        {
            world.Now += 50;
            gate.LookAgain();
        }

        Assert.DoesNotContain(world.Sent, k => !k.Up);
        Assert.Equal(2, world.LostKeys);
    }

    private sealed class StillWorld : IKeyWorld
    {
        public int Now { get; set; } = 1000;
        public bool OnExcelThread { get; set; } = true;
        public FrontWindow Front { get; set; } = FrontWindow.Ours;
        public bool IsInCells { get; set; } = true;
        public int ExcelRunsSince => 0;
        public bool IsKeyWaiting => false;
        public HashSet<ushort> Down { get; } = new();
        public bool IsDown(ushort vk) => Down.Contains(vk);
        public bool ShiftWasDown { get; set; }
        public bool WasDown(ushort vk) => ShiftWasDown && vk == CommitKeys.VkLShift;
        public int Send(IReadOnlyList<KeyStroke> keys, bool playBack)
        {
            Sent.AddRange(keys);
            Note(keys);
            return keys.Count;
        }

        public void LookAgainIn(int ms) { }
        public void LetGo(IReadOnlyList<KeyStroke> keys)
        {
            Let.AddRange(keys);
            Note(keys);
        }

        private void Note(IReadOnlyList<KeyStroke> keys)
        {
            foreach (var k in keys)
                _ = k.Up ? Down.Remove(k.Vk) : Down.Add(k.Vk);
        }

        public List<KeyStroke> Let { get; } = new();
        public void Dropped(IReadOnlyList<KeyStroke> keys, string why) => Gone.AddRange(keys);
        public List<KeyStroke> Gone { get; } = new();
        public List<KeyStroke> Sent { get; } = new();
        public long Window { get; set; } = 1;
        public long LastWindow => Window;
        public int WindowSince { get; set; }
        public long WindowBefore => 0;
        public bool IsSettled => true;
        public int ExcelFreeAt => Now;
        public int OverlayFreeAt => Now;
        public int LostKeys { get; private set; }
        public int KeptFor { get; private set; }
        public void Kept(int missing, int typedOn, bool again) => (KeptFor, ShiftWasDown) = (missing, false);
        public bool IsEntryOpen => true;
        public bool IsOverlayOpen { get; set; }
        public bool HasOverlayKeyboard { get; set; } = true;
        public int Asked { get; private set; }
        public void LookOnOverlay(bool takeKeyboard) => Asked += takeKeyboard ? 10 : 1;
        public bool AfterEnter { get; private set; }
        public void Lost(int keys, bool afterEnter) => (LostKeys, AfterEnter) = (keys, afterEnter);
        public void Log(string message) { }
    }

    /// <summary>Why kept keys are emptied: swallowed, Excel's call goes on past keys of the other kind.</summary>
    [Fact]
    public void Swallowed_KeysWouldPassEachOther() =>
        Assert.True(Enumerable.Range(1, 300).Any(seed => new Typing(seed, swallows: true).Run() is not null), "the model doesn't show it");

    /// <summary>Two rare ways to lose keys: a fault in the gate, and the = of an overlay that didn't open after the gate gave up.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void KeysLostAnyOtherWay_TakeTheRestOfTheBurstWithThem(bool fault)
    {
        var world = new StillWorld();
        var gate = new GateKeeper(world);
        if (fault)
        {
            gate.Hold();
            Assert.True(gate.Takes(new KeyStroke('A', false), ours: false), "kept");
            gate.Fail();
        }
        else
        {
            gate.PutBack(0xBB);
        }

        world.Now += 200;
        Assert.True(gate.Takes(new KeyStroke('B', false), ours: false), "typed on: dropped");
        world.Now += 499;
        gate.LookForPause();
        Assert.True(gate.Takes(new KeyStroke(CommitKeys.VkReturn, false), ours: false), "no pause yet: dropped");
        world.Now += 500;
        gate.LookForPause();
        Assert.True(!gate.Takes(new KeyStroke('C', false), ours: false), "after a pause the next key is an ordinary one");
        Assert.True(gate.Takes(new KeyStroke(CommitKeys.VkReturn, false), ours: false), "but the entry still misses some: its first Enter is kept");
        Assert.True(gate.Takes(new KeyStroke(CommitKeys.VkReturn, false), ours: false), "held down it repeats: kept too");
        Assert.True(gate.Takes(new KeyStroke(CommitKeys.VkEscape, false), ours: false), "Esc is dropped once");
        Assert.True(!gate.Takes(new KeyStroke(CommitKeys.VkEscape, false), ours: false), "and the second time it is meant");
        world.Now += 500;
        gate.LookForPause();
        Assert.True(gate.IgnoresKeys, "the next Enter enters");
        Assert.True(world.KeptFor == 3, $"{world.KeptFor} lost");
    }

    /// <summary>The Enter kept is the last key of a play-back: it has come, and isn't one more that is lost.</summary>
    [Fact]
    public void AnEnterKeptAtTheEndOfAPlayBack_IsKeptOnce()
    {
        var world = new StillWorld();
        var gate = new GateKeeper(world);
        gate.Hold();
        gate.Takes(new KeyStroke('A', false), ours: false);
        gate.Takes(new KeyStroke(CommitKeys.VkReturn, false), ours: false);
        gate.Release(gate.HoldNumber);
        // Shift doesn't come up: after ten tries the A goes through with it, which marks the entry.
        world.ShiftWasDown = true;
        for (var tries = 0; world.KeptFor == 0 && tries < 20; tries++)
        {
            var sent = world.Sent.ToList();
            world.Sent.Clear();
            foreach (var k in sent)
                gate.Takes(k, ours: true);
            if (world.KeptFor == 0)
                gate.LookAgain();
        }

        Assert.True(world.KeptFor == 1, "the Enter was kept");
        world.Now += 500;
        gate.LookForPause();
        Assert.True(gate.IgnoresKeys, "the next Enter enters");
    }

    /// <summary>One typing. The user's keys go to the window in front; two threads take them, in turns.</summary>
    internal sealed partial class Typing : IKeyWorld
    {
        private const ushort Equal = 0xBB;
        private const ushort Enter = CommitKeys.VkReturn;
        private const ushort Esc = CommitKeys.VkEscape;
        private const ushort LShift = CommitKeys.VkLShift;
        private const ushort RShift = CommitKeys.VkRShift;
        private const ushort LCtrl = CommitKeys.VkLControl;
        private const ushort RCtrl = CommitKeys.VkRControl;
        private const ushort LAlt = CommitKeys.VkLMenu;
        private const ushort AltGr = CommitKeys.VkRMenu;
        private const ushort Caps = 0x14;
        private const ushort LWin = CommitKeys.VkLWin;
        private static readonly Typed Click = new(CommitKeys.Click.Vk, false, false, false, false);

        private enum Who
        {
            Excel,
            Overlay,
            Other
        }

        private enum From
        {
            User,
            Batch,
            PlayBack,
            LetGo
        }

        private readonly record struct Event(ushort Vk, bool Up, From From, int Number, bool Caps, bool Alt, HashSet<ushort>? Sync = null, bool Enters = false, int Book = 0, bool First = false, int At = 0, bool Back = false)
        {
            public bool IsClick => Vk == Click.Vk;
        }

        /// <summary>A key as typed, or as it arrived.</summary>
        private readonly record struct Typed(ushort Vk, bool Shift, bool Ctrl, bool Alt, bool Caps);

        private readonly bool _toGrid;
        private readonly Random _random;
        private readonly GateKeeper _gate;
        private readonly StringBuilder _log = new();

        // Windows
        private readonly Dictionary<Who, Queue<Event>> _queues = new() { [Who.Excel] = new(), [Who.Overlay] = new() };
        private readonly HashSet<ushort> _down = new(); // by every event so far
        private readonly HashSet<ushort> _state = new(); // by the events taken, kept by the gate or not
        private readonly HashSet<ushort> _seen = new(); // by the events that reached a program
        private Who _front = Who.Excel;
        private Who _ours = Who.Excel; // which of our windows has the keyboard once we're in front
        private int _noFrontUntil;

        /// <summary>Of Excel's two workbooks the one in front, and the one of the formula.</summary>
        private int _book = 1;
        private int _bookSince;
        private int _editIn = 1;

        /// <summary>The workbook a formula just entered by a click leads to.</summary>
        private int _clickLeadsTo;
        private bool _wasAway;
        private bool _capsNow; // by every event so far
        private bool _capsTaken; // by the newest event taken
        private int _events;
        private readonly bool _swallows;

        /// <summary>Excel's call goes on: for releases, or for presses.</summary>
        private bool? _kind;
        private int _newest;
        private Who _running = Who.Excel;
        private readonly List<(int At, Who Who)> _looksDue = new();

        // The user
        private readonly Queue<(int Gap, Action Do)> _script = new();
        private readonly HashSet<ushort> _fingers = new();
        private readonly List<Typed> _typed = new();
        private int _letter;
        private int _nextKeyAt;
        private bool _lostAlt;
        private bool _userCaps;

        /// <summary>
        ///     In place of Ctrl: to AltGr Windows adds a left Ctrl of its own, and Ctrl pressed within milliseconds
        ///     of it can be taken for that one. Known, and left.
        /// </summary>
        private readonly bool _usesAltGr;

        // Excel and the overlay
        private readonly Queue<Action> _macros = new();
        private static readonly Queue<Action> NoMacros = new();
        private readonly Queue<Action> _posts = new();
        private readonly ForwardedKeys _forwarded = new();
        private readonly Queue<Action> _background = new();
        private readonly List<Typed> _arrived = new();
        private readonly List<ushort> _dropped = new();

        /// <summary>The overlay has taken a key from its queue, and is still at work on it.</summary>
        private Action? _inHand;

        /// <summary>A click's turn, until Excel does it: given up after a while.</summary>
        private (int Number, int Began)? _clickTurn;

        /// <summary>The clicks taken, and up to which the overlay has since taken the keys typed after.</summary>
        private int _clicks;
        private int _caughtUp;
        private bool _refusing;

        /// <summary>What is typed on coming back, before Excel has refused that commit, may go to either window.</summary>
        private bool _awayInCommit;

        /// <summary>For each time that happened: how many were typed when it did, and when Excel refused.</summary>
        private readonly List<(int Away, int Refused)> _overtakes = new();
        private string? _wrongDrop;
        private int _overlayBusyUntil;
        private Who _expected = Who.Excel; // the window this formula goes to

        /// <summary>Typed before another program came in front while the gate kept keys: some may still be on their way, without their Shift or Ctrl.</summary>
        private int _loose;
        private int _busyUntil;
        private int _excelRan = 1000;
        private int _excelBack = 1000;
        private int _overlayRan = 1000;
        private int _stallAt;
        private int _awayAt;
        private bool _editing;
        private bool _committing;
        private bool _opening;

        /// <summary>The overlay is editing for this one, and isn't done opening.</summary>
        private Opening? _begun;
        private bool _leaveNext;
        private string? _onSheet;
        private bool _last;
        private bool _excelEdits;
        private Action? _watch;
        private (Func<bool> Ready, Action<Action> OnReceiver, int Hold, string? DropWhy)? _release;
        private int _looks;

        /// <param name="swallows">Kept keys are swallowed, not emptied (<see cref="KeyGate.Swallow" />): goes wrong.</param>
        /// <param name="gaps">The user does something just as our keys are sent.</param>
        /// <param name="books">Another workbook of this Excel comes in front during commits.</param>
        /// <param name="moves">A click on the title bar takes the keyboard from the overlay during play-backs. Left out: with AltGr.</param>
        /// <param name="thereAndBack">See <see cref="ThereAndBackBetweenWorkbooks_SeldomGoesWrong" />.</param>
        /// <param name="toGrid">After a change of workbook the other one's grid has the keyboard, not the overlay.</param>
        public Typing(int seed, bool swallows = false, bool gaps = false, bool books = false, bool thereAndBack = false, bool moves = false, bool toGrid = false)
        {
            _toGrid = toGrid;
            _moves = moves;
            _books = books;
            _thereAndBack = thereAndBack;
            _gaps = gaps;
            _swallows = swallows;
            _random = new Random(seed);
            _usesAltGr = _random.Next(3) == 0 && !gaps && !moves;
            _gate = new GateKeeper(this);
            Write();
        }

        // ------------------------------------------------------------ IKeyWorld

        public int Now { get; private set; } = 1000;
        public bool OnExcelThread => _running == Who.Excel;
        public bool IsInCells => true;
        public FrontWindow Front => _front == Who.Other ? FrontWindow.Other : Now < _noFrontUntil ? FrontWindow.None : FrontWindow.Ours;
        public int ExcelRunsSince => Now - _excelRan > 1000 ? Now : _excelBack;
        public bool IsKeyWaiting => _queues[_running].Count > 0;
        public bool IsDown(ushort vk) => _down.Contains(vk);
        public bool WasDown(ushort vk) => _state.Contains(vk);

        public int Send(IReadOnlyList<KeyStroke> keys, bool playBack)
        {
            Note($"{(playBack ? "play" : "batch")}[{string.Join(" ", keys.Select(Show))}]");
            var sent = playBack && !_isScene && _random.Next(100) == 0 ? _random.Next(keys.Count) : keys.Count;
            if (sent < keys.Count)
                Note($"Windows took {sent}");
            // What the user does between our look at the keyboard and the send comes before these keys.
            if (_gaps && _random.Next(8) == 0)
                for (var n = _random.Next(1, 4); n > 0 && _script.Count > 0; n--)
                    _script.Dequeue().Do();
            // Windows has no "send if still in front": in that moment the other program gets them.
            if (playBack && _front == Who.Other && keys.Any(k => !k.Up))
            {
                _wentElsewhere = true;
                foreach (var k in keys.Where(k => !k.Up && !CommitKeys.IsModifier(k.Vk) && k.Vk != Caps))
                    if (Find(k.Vk) is >= 0 and var i)
                    {
                        _accounted.Add(i);
                        _elsewhere.Add(i);
                    }
            }

            var meant = new HashSet<ushort>();
            var moveAt = _moves && playBack && _front == Who.Overlay && _editing && !_committing && _random.Next(3) == 0 ? _random.Next(keys.Count) : -1;
            foreach (var k in keys.Take(sent))
            {
                if (moveAt-- == 0)
                {
                    Note("a click on the title bar");
                    _moved++;
                    _front = _ours = Who.Excel;
                }

                if (!playBack && CommitKeys.KindOf(k.Vk) is var kind and not 0)
                    _ = k.Up ? meant.Remove(kind) : meant.Add(kind);
                else if (!playBack && !k.Up)
                    _meant[_events + 1] = new HashSet<ushort>(meant);
                // With a right Alt Windows presses, and lets go, a left Ctrl of its own (AltGr).
                if (k.Vk == AltGr)
                    Inject(LCtrl, k.Up, From.User);
                Inject(k.Vk, k.Up, playBack ? From.PlayBack : From.Batch);
            }

            return sent;
        }

        public void LetGo(IReadOnlyList<KeyStroke> keys)
        {
            Note($"lets go [{string.Join(" ", keys.Select(Show))}]");
            foreach (var k in keys)
                Inject(k.Vk, k.Up, From.LetGo);
        }

        public void LookAgainIn(int ms) => _looksDue.Add((Now + ms, _running));

        public void Dropped(IReadOnlyList<KeyStroke> keys, string why)
        {
            Note($"dropped {keys.Count} ({why})");
            _dropped.AddRange(keys.Select(k => k.Vk));
            _isUntold |= keys.Any(k => !k.Up && !CommitKeys.IsModifier(k.Vk));
            foreach (var i in keys.Select(k => Find(k.Vk)).Where(i => i >= 0).ToList())
                LoseAt(i);
            if (why == GateKeeper.TypedOn)
            {
                _typedOn = true;
                return;
            }

            if (why != GateKeeper.Refused)
                HasHole();

            // Only after a refusal, or with another program in front, or Alt's release lost. And what goes is
            // all that was typed since, without a gap: everything typed before it has arrived.
            if (!(why == GateKeeper.Refused && _refusing) && !(_clicked && why == "another cell was clicked first") && !(why == "another program is in front" && (_front == Who.Other || _loose > 0))
                && !(why is "the play-back never came" or "another program got them" && _wentElsewhere) && !(why == GateKeeper.OrderUnknown && (_bookSince != 0 || _clicked || _moved > 0)) && why is not (ClickFailed or GateKeeper.ClickLate or GateKeeper.KeyLate or GateKeeper.EnterLate) && !(why == GateKeeper.KeyboardTaken && (_moved > 2 || _overlayBusyUntil > Now - 3000)) && !(why == "the overlay didn't open" && _lostClick) && !(why == "another window came in front" && _switchedBook) && !_lostAlt)
                _wrongDrop ??= $"{keys.Count} key(s): {why}";
            else if (why is GateKeeper.Refused or ClickFailed && !_wentElsewhere && Seen - keys.Count is var at && _loose <= at
                     && keys.Where((k, i) => at + i >= _typed.Count || _typed[at + i].Vk != k.Vk).Any())
                _wrongDrop ??= "other keys than those typed since the refused Enter, or the click";
        }

        private const string ClickFailed = "after a click that couldn't be done";

        public void Log(string message) => Note(message);

        public long Window => _book;
        public long LastWindow => _book;
        public int WindowSince => _bookSince;
        public long WindowBefore => _bookSince == 0 ? 0 : 3 - _book;
        public bool IsOverlayOpen => (_opening || _editing) && !_committing;
        public bool IsSettled => !_opening && !_committing;
        public bool HasOverlayKeyboard => _front == Who.Overlay;

        public void LookOnOverlay(bool takeKeyboard) => _posts.Enqueue(() =>
        {
            if (takeKeyboard && _editing && !_committing)
                Focus(Who.Overlay);
            LookAgainIn(5);
        });

        public bool IsEntryOpen => _excelEdits || _opening || _editing;
        private const int FreeMs = 30;
        public int ExcelFreeAt { get; private set; }
        public int OverlayFreeAt { get; private set; }

        public void Lost(int keys, bool afterEnter)
        {
            _isUntold = false;
            Note($"{keys} lost{(afterEnter ? " after Enter" : "")}");
            // Those that went to another program: the gate never had them.
            foreach (var i in _elsewhere)
                LoseAt(i);
            if (_elsewhere.Count > 0)
                HasHole();
            _elsewhere.Clear();
        }

        public void Kept(int missing, int typedOn, bool again)
        {
            _isUntold = false;
            Note($"Enter kept for {missing}, {typedOn} typed on");
            if (typedOn == 0)
                _keptAt = _typed.Count - 1;
        }

        /// <summary>How many were typed when an Enter of this entry was kept for its missing keys; -1: none since the last loss.</summary>
        private int _keptAt = -1;

        /// <summary>Excel refused it: the text is whole, but the keys typed on are gone.</summary>
        private bool _isRefused;

        private void HasHole()
        {
            _keptAt = -1;
            _isRefused = false;
        }

        private void NewEntry()
        {
            _entry.Clear();
            HasHole();
        }

        // ------------------------------------------------------------ nothing of a burst runs on once a key of it is lost

        private const int PauseMs = 500;

        /// <summary>The letters that came for the cell now being edited.</summary>
        private readonly List<ushort> _entry = new();
        private readonly List<int> _typedAt = new();

        /// <summary>The workbooks each key can be for: two while a formula entered in the other one is on its way back.</summary>
        private readonly List<int[]> _typedFor = new();
        private int _typedIn;
        private int _goesBackTo;

        /// <summary>It was pressed with the overlay open: on a formula whose own = may have been dropped.</summary>
        private bool _opens;
        private bool _switchedBook;
        private bool _switchedKeeping;
        private readonly bool _thereAndBack;
        private bool AreKeysWaiting => !_gate.IsIdle || _queues.Values.Any(q => q.Count > 0);

        /// <summary>A click led to the other workbook: which of the two an = typed soon after is for, nobody can tell.</summary>
        private bool _pointsOver;
        private string? _wrongBook;

        private void NoteTyped(ushort vk, bool enters)
        {
            _typedAt.Add(Now);
            _typedFor.Add(_goesBackTo == 0 ? new[] { _book } : new[] { _goesBackTo, _book, _opens ? _editIn : _book });
            if (vk == Equal)
                _typedIn = _typedFor[_typedFor.Count - 1][0];
            else if (vk is Enter or Esc && _typedIn != 0)
                (_goesBackTo, _opens) = (_typedIn, _editing || _opening);
            else if (enters)
                _goesBackTo = _book;
        }

        private void BookInFront(int book)
        {
            if (_book == book)
                return;
            (_book, _bookSince) = (book, Now);
            _switchedBook = true;
        }

        /// <summary>When the user last went to the other workbook, and when they typed the Enter or Esc last dealt with.</summary>
        private int _wentAt;
        private int _enteredAt;

        /// <summary>Excel goes back to the formula's workbook: not when the user left it after the Enter.</summary>
        private bool GoesBack()
        {
            if (_gate.HasLeftSinceEnter)
            {
                Note("the user stays in the other workbook");
                return false;
            }

            if (_book != _editIn && _wentAt > _enteredAt)
                _wrongBook ??= $"the user went to workbook {_book} at {_wentAt}, after the Enter of {_enteredAt}, {PulledBack}";
            BookInFront(_editIn);
            return true;
        }

        private void OtherBook()
        {
            if (_front == Who.Other || _excelEdits || _watch is not null)
                return;
            if (_switchedKeeping && !_thereAndBack)
                return;
            _switchedKeeping = AreKeysWaiting;
            BookInFront(3 - _book);
            _wentAt = Now;
            if (_toGrid && _front == Who.Overlay)
                _front = _ours = Who.Excel;
            _goesBackTo = 0;
            Note($"workbook {_book} in front");
        }
        private readonly HashSet<int> _accounted = new();
        private readonly List<int> _elsewhere = new();

        /// <summary>The last key typed that is lost, or that was typed when Excel refused; -1: none.</summary>
        private int _lost = -1;
        private bool _typedOn;
        private bool _clicked;
        private bool _clickWaits;
        private bool _cameBack;

        // Another program in front, as both threads see it.
        private int? _leftAt;
        private int? _backAt;

        /// <summary>Clicks that only brought the user back: no part of a formula.</summary>
        private readonly HashSet<int> _ignored = new();
        private bool _lostClick;
        private int Seen => _arrived.Count + _dropped.Count + _ignored.Count;
        private string? _hole;

        private void LoseAt(int typed)
        {
            _accounted.Add(typed);
            _lost = Math.Max(_lost, typed);
        }

        /// <summary>Which of the typed keys this is: the first of its kind not seen yet.</summary>
        private int Find(ushort vk)
        {
            for (var i = 0; i < _typed.Count; i++)
                if (_typed[i].Vk == vk && !_accounted.Contains(i))
                    return i;
            return -1;
        }

        private bool PausedBetween(int first, int then) =>
            Enumerable.Range(first + 1, Math.Max(0, then - first)).Any(i => _typedAt[i] - _typedAt[i - 1] >= PauseMs);

        /// <summary>The key that came last.</summary>
        private int _lastCame;

        private void NoteArrival(ushort vk, bool playedBack = false)
        {
            if (Find(vk) is not (>= 0 and var i))
                return;
            // One = is like another: this one may have been typed for here.
            var isForHere = Enumerable.Range(0, _typed.Count).Any(k => _typed[k].Vk == vk && (k == i || !_accounted.Contains(k)) && _typedFor[k].Contains(_book));
            _accounted.Add(i);
            _lastCame = i;
            // Not kept, it goes where Excel has the keyboard when it gets to it, as without us.
            if (playedBack && _running == Who.Excel && !_editing && !_excelEdits && vk != Click.Vk && vk is not (Enter or Esc) && !isForHere && (!_pointsOver || _thereAndBack))
                _wrongBook ??= $"{Name(vk)} came to workbook {_book} at {Now}";
            // One Enter is like another, and = and a click too: see CheckEntry.
            if (vk is not (Enter or Esc or Equal) && vk != Click.Vk && _lost >= 0 && i > _lost && !PausedBetween(_lost, i))
                _hole ??= $"{Name(vk)} came, typed on after a key that was lost";
        }

        /// <summary>Which of the typed are clicks that enter the formula.</summary>
        private readonly HashSet<int> _enterClicks = new();

        private void CheckEntry()
        {
            // Told of it, and then a pause: this Enter is meant.
            if ((_isRefused && PausedBetween(_lost, _typed.Count - 1)) || (_keptAt >= 0 && PausedBetween(_keptAt, _typed.Count - 1)))
                return;
            // One of the formulas typed has just these letters.
            var letters = new List<ushort>();
            foreach (var (t, at) in _typed.Select((t, at) => (t, at)))
                if (_ignored.Contains(at))
                    continue;
                else if (t.Vk is Enter or Esc || _enterClicks.Contains(at))
                {
                    if (letters.SequenceEqual(_entry))
                        return;
                    letters.Clear();
                }
                else if (t.Vk != Equal)
                    letters.Add(t.Vk);
                else if (letters.All(l => l == Click.Vk))
                    letters.Clear(); // clicked before this formula
            _hole ??= $"entered with only {(_entry.Count == 0 ? "=" : string.Join(" ", _entry.Select(Name)))}";
        }

        // ------------------------------------------------------------ the user

        private int Gap() => _gap ?? _random.Next(10) switch { < 5 => _random.Next(3), < 9 => _random.Next(25), _ => _random.Next(200) };

        private void Press(ushort vk) => _script.Enqueue((Gap(), () =>
        {
            _fingers.Add(vk);
            var toUs = _front != Who.Other;
            if (vk == Caps)
                _userCaps = !_userCaps;
            if (vk == AltGr)
            {
                _fingers.Add(LCtrl);
                Inject(LCtrl, false, From.User);
            }

            Note($"user {Show(new KeyStroke(vk, false))}");
            Inject(vk, false, From.User);
            if (toUs && _front != Who.Other && !CommitKeys.IsModifier(vk) && vk != Caps)
            {
                NoteTyped(vk, enters: false);
                _typed.Add(new Typed(vk, _fingers.Contains(LShift) || _fingers.Contains(RShift), _fingers.Contains(LCtrl) || _fingers.Contains(RCtrl),
                    _fingers.Contains(AltGr), _userCaps));
            }
        }));

        private void Let(ushort vk) => _script.Enqueue((Gap(), () =>
        {
            _fingers.Remove(vk);
            if (vk == AltGr)
            {
                _fingers.Remove(LCtrl);
                Inject(LCtrl, true, From.User);
            }

            Note($"user {Show(new KeyStroke(vk, true))}");
            Inject(vk, true, From.User);
        }));

        /// <param name="enters">On a finished formula: it enters it, as Enter would.</param>
        private void ClickSheet(bool enters = false) => _script.Enqueue((Gap(), () => ClickNow(enters)));

        /// <param name="back">It brings the user back from another program.</param>
        private void ClickNow(bool enters, bool back = false)
        {
            if (_front == Who.Other)
                return;
            // On the other workbook, seen beside this one: the first click only brings it in front.
            var on = !_isScene && !enters && Now - _bookSince > 300 && _random.Next(8) == 0 ? 3 - _book : _book;
            Note("user clicks");
            if (enters)
                _enterClicks.Add(_typed.Count);
            _typed.Add(Click);
            NoteTyped(Click.Vk, enters);
            if (on != _book)
            {
                _goesBackTo = on;
                _switchedBook = true;
                _pointsOver = true;
            }

            // Right after coming back by Alt+Tab nobody can tell it from one that brought the user back.
            back |= _backAt is { } since && Now - since < 200;
            _queues[Who.Excel].Enqueue(new Event(Click.Vk, false, From.User, ++_events, _capsNow, false, Enters: enters, Book: on, First: on != _book, At: _typed.Count - 1, Back: back));
        }

        private void Key(ushort vk, ushort modifier = 0)
        {
            if (modifier != 0)
            {
                Press(modifier);
                if (_random.Next(8) == 0)
                    Press(modifier); // held down, it repeats
            }

            Press(vk);
            if (vk != Caps && !CommitKeys.IsModifier(vk) && _random.Next(20) == 0)
                Press(vk); // so do letters, = and Enter
            if (modifier != 0 && _random.Next(2) == 0)
            {
                Let(modifier);
                Let(vk);
            }
            else
            {
                Let(vk);
                if (modifier != 0)
                    Let(modifier);
            }
        }

        private ushort Letter() => "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789"[_letter++ % 36];

        private void Write()
        {
            for (var formula = _random.Next(1, 5); formula > 0; formula--)
            {
                if (_random.Next(8) == 0)
                    Pause();
                Key(Equal);
                for (var n = _random.Next(1, 8); n > 0; n--)
                    switch (_random.Next(53))
                    {
                        case < 14:
                            Key(Letter());
                            break;
                        case < 30:
                            Key(Letter(), _random.Next(2) == 0 ? LShift : RShift);
                            break;
                        case < 32:
                            Key(Letter(), _usesAltGr ? AltGr : _random.Next(2) == 0 ? LCtrl : RCtrl);
                            break;
                        case 32:
                            Key(LAlt);
                            break;
                        case 33:
                            Key(LWin);
                            break;
                        case 34:
                            AltTab();
                            Key(Letter()); // the other program's
                            _script.Enqueue((_random.Next(600), () => { }));
                            AltTab();
                            if (_random.Next(2) == 0)
                            {
                                // Back, a look, and Enter: some of it can be gone.
                                Pause();
                                Key(Enter);
                                n = 1;
                            }

                            break;
                        case 35:
                            // Both Shifts, and two capitals under one.
                            Press(LShift);
                            Press(RShift);
                            Key(Letter());
                            Let(LShift);
                            Key(Letter());
                            Let(RShift);
                            break;
                        case 36 when _random.Next(4) == 0:
                            // Win+L: the release goes to the locked screen. Tapped again in the end.
                            _script.Enqueue((Gap(), () =>
                            {
                                Note("Alt down, its release lost");
                                _lostAlt = true;
                                Inject(LAlt, false, From.User);
                            }));
                            break;
                        case 40 or 41:
                            Key(_gaps ? Letter() : Caps);
                            break;
                        case 44:
                            Pause();
                            break;
                        case 42:
                            Key(Letter(), _usesAltGr ? AltGr : (ushort)0);
                            break;
                        case 43:
                            _script.Enqueue((0, () => _overlayBusyUntil = Now + _random.Next(8) switch { 0 => 6000, < 3 => 1500, _ => _random.Next(300) }));
                            break;
                        case >= 51:
                            SwitchBook();
                            break;
                        case >= 45:
                            ClickSheet();
                            break;
                        default:
                            _script.Enqueue((0, () => _busyUntil = Now + _random.Next(20) switch { 0 when !_gaps => 11000, < 4 => 2500, _ => _random.Next(300) }));
                            break;
                    }

                switch (_random.Next(14))
                {
                    case >= 12:
                        ClickSheet(enters: true);
                        break;
                    case 0:
                        Key(Enter, _random.Next(2) == 0 ? LShift : RShift);
                        break;
                    case 1:
                        Key(Enter, _usesAltGr ? LShift : LCtrl);
                        break;
                    case 2:
                        if (_random.Next(3) == 0)
                            Key(Esc);
                        Key(Esc);
                        break;
                    default:
                        Key(Enter);
                        break;
                }

                if (_random.Next(8) == 0)
                    SwitchBook();
                if (!_gaps || _random.Next(4) != 0)
                    continue;
                AltTab();
                _script.Enqueue((_random.Next(600), () => { }));
                AltTab();
            }
        }

        /// <summary>The user stops for a moment, and Excel or the overlay can be busy right through it.</summary>
        private void Pause()
        {
            if (_random.Next(2) == 0)
                _script.Enqueue((0, () => _ = _random.Next(2) == 0 ? _busyUntil = Now + _random.Next(2500) : _overlayBusyUntil = Now + _random.Next(2500)));
            _script.Enqueue((_random.Next(300, 2000), () => { }));
        }

        private void SwitchBook()
        {
            Press(LAlt);
            _script.Enqueue((Gap(), OtherBook));
            Let(LAlt);
            // What was typed just before can still be anywhere; but nobody types on in the other one before seeing it.
            _script.Enqueue((_random.Next(150, 600), () => { }));
        }

        private void AltTab()
        {
            Press(LAlt);
            _script.Enqueue((Gap(), () =>
            {
                // Windows takes the Tab itself.
                _front = _front == Who.Other ? _ours : Who.Other;
                _noFrontUntil = Now + _random.Next(15);
                _wasAway |= _front == Who.Other;
                _cameBack |= _front != Who.Other;
                if (_gaps && _front == Who.Other)
                    _state.Remove(LAlt); // our keys still waiting have it only in their own message
                if (_front == Who.Other && !_gate.IsIdle)
                    _loose = _typed.Count;
                Note(_front == Who.Other ? "another program in front" : "back in front");
                if (_front != Who.Other && _random.Next(4) == 0)
                {
                    Note("by a click");
                    _clicked = true;
                    if (_random.Next(2) == 0)
                        ClickNow(enters: false, back: true); // on a cell
                    else
                        _clickWaits = true; // until Excel gets to it
                }
            }));
            Let(LAlt);
        }

        // ------------------------------------------------------------ Windows

        private bool IsAltDown => _down.Contains(LAlt) || _down.Contains(AltGr);

        private void Inject(ushort vk, bool up, From from)
        {
            vk = vk switch { CommitKeys.VkShift => LShift, CommitKeys.VkControl => LCtrl, _ => vk };
            _capsNow ^= vk == Caps && !up && !_down.Contains(vk);
            if (up)
                _down.Remove(vk);
            else
                _down.Add(vk);
            if (_front == Who.Other)
                return;
            if (_wasAway)
            {
                // What changed while we weren't in front, our queue hears of now.
                _wasAway = false;
                _queues[_front].Enqueue(new Event(vk, up, from, ++_events, _capsNow, IsAltDown, new HashSet<ushort>(_down)));
                return;
            }

            _queues[_front].Enqueue(new Event(vk, up, from, ++_events, _capsNow, IsAltDown));
        }

        private void Focus(Who window)
        {
            _ours = window;
            if (_front == Who.Other || _front == window)
                return;
            _front = window;
            if (_random.Next(3) == 0)
                _noFrontUntil = Now + _random.Next(12);
        }

        /// <summary>
        ///     Windows gives a click to Excel only once all older keys are taken, and a key only once all older
        ///     clicks are: the two threads share one input queue.
        /// </summary>
        private bool CanTake()
        {
            if (_isScene)
                return true; // measured: a click that waits for a busy Excel doesn't hold up the overlay's keys
            var next = _queues[_running].Peek();
            return !_queues.Values.SelectMany(q => q).Any(e => e.Number < next.Number && (e.IsClick || next.IsClick));
        }

        /// <summary>The mouse hook.</summary>
        private void TakeClick(Event click)
        {
            _clicked |= _cameBack; // the gate can't tell it from the click that brought the window back
            _gate.NoteClick();
            // The formula bar's own hook asks this.
            if ((_editing || _opening) && !_committing && GateKeeper.OriginOf(_leftAt, _backAt, ExcelFreeAt, Now) is var origin and not ClickOrigin.Ordinary)
            {
                Note($"  a click when back: {origin}");
                if (origin == ClickOrigin.Unknown)
                {
                    _lostClick = true;
                    _gate.LoseClick();
                    return;
                }

                _accounted.Add(click.At);
                _ignored.Add(click.At);
                if (!click.Back)
                    _hole ??= "a click made before leaving was taken for one that brings the user back";
                return;
            }

            if (_gate.IsIdle && !_editing && !_opening)
            {
                if (click.First)
                    BookInFront(click.Book);
                Clicked(click.Enters); // Excel's own
                return;
            }

            Note("  Excel kept the click");
            void Turn(int number) => _background.Enqueue(() =>
            {
                _clickTurn = (number, Now);
                _macros.Enqueue(() => Do(number));
            });
            void Do(int number)
            {
                if (_clickTurn?.Number != number)
                    return;
                _clickTurn = null;
                if (_gate.PutBack(number, _opening || _committing))
                    return;
                if (click.Book != _book && !click.First && _front != Who.Other)
                    _wrongBook ??= "a click was done with the other workbook in front";
                var done = _isScene || _random.Next(12) != 0;
                Note(done ? "  the click is done" : "  the click can't be done");
                if (done && click.First)
                    BookInFront(click.Book);
                if (done)
                    Clicked(click.Enters);
                if (!_editing)
                {
                    OnceOverlayHasItsKeys(() => _gate.EndTurn(number, done));
                    return;
                }

                if (done && click.Enters)
                {
                    _clickLeadsTo = click.Book;
                    _posts.Enqueue(EntersByClick);
                }

                _posts.Enqueue(() => _gate.EndTurn(number, done));
            }

            _gate.KeepClick(Turn, _committing, click.Book);
            var number = ++_clicks;
            _background.Enqueue(() => _caughtUp = number);
        }

        private void OnceOverlayHasItsKeys(Action onExcel) => _background.Enqueue(() => _macros.Enqueue(() =>
        {
            if (_caughtUp == _clicks)
                onExcel();
            else
                OnceOverlayHasItsKeys(onExcel);
        }));

        private void Clicked(bool enters)
        {
            _arrived.Add(Click);
            NoteArrival(Click.Vk);
            if (!enters && ((_editing && !_committing) || _excelEdits))
            {
                _entry.Add(Click.Vk);
            }
            else if (enters && !_editing && _excelEdits)
            {
                _excelEdits = false; // a click in Excel's own edit isn't checked for what the entry misses
            }
        }

        private void EntersByClick()
        {
            if (_gate.KeepsMove())
                return;
            CheckEntry();
            Enters();
        }

        private void Enters(bool entering = false)
        {
            _committing = true;
            if (!entering)
                _enteredAt = int.MaxValue; // by a click: not looked at here
            _gate.Hold(entering);
            _macros.Enqueue(Commit);
        }

        /// <summary>The running thread takes its next key: the gate's hook, then the program.</summary>
        private void Take()
        {
            var queue = _queues[_running];
            if (_kind is null && queue.Peek().IsClick)
            {
                TakeClick(queue.Dequeue());
                return;
            }

            // Excel asks for a message of the kind it saw first, press or release. If the gate swallows that
            // one, the same call goes on to the next of its kind.
            var e = _running == Who.Excel && _kind is { } up ? queue.First(x => !x.IsClick && x.Up == up) : queue.Peek();
            _queues[_running] = new Queue<Event>(queue.Where(x => x.Number != e.Number));
            if (_running == Who.Excel)
                _kind = null;
            // The two threads share one key state: an older event can't turn the lock back.
            if (e.Number > _newest)
                (_newest, _capsTaken) = (e.Number, e.Caps);
            if (e.Sync is { } then)
            {
                foreach (var m in CommitKeys.Modifiers.Where(m => m != e.Vk))
                    foreach (var view in new[] { _state, _seen })
                        if (then.Contains(m))
                            view.Add(m);
                        else
                            view.Remove(m);
            }

            if (e.Up)
                _state.Remove(e.Vk);
            else
                _state.Add(e.Vk);
            var key = new KeyStroke(e.Vk, e.Up);
            if (e.From == From.Batch)
            {
                if (_books && _book == _editIn && _front != Who.Other && !e.Up && _random.Next(8) == 0)
                {
                    BookInFront(3 - _editIn);
                    _bookBackAt = Now + 1 + _random.Next(600);
                    Note("another workbook in front");
                }

                // An F2 that comes when its commit is over opens nothing (ExcelEditCommit.MayOpen).
                if (_gate.TakesBatchKey(key, e.Alt, refused: key is { Vk: CommitKeys.VkF2, Up: false } && _watch is null))
                {
                    Note($"  Excel isn't given {Show(key)}");
                    return;
                }

                if (_book != _editIn && !e.Up && !CommitKeys.IsModifier(e.Vk))
                    _wrongKeys ??= $"{Show(key)} of a commit went to the other workbook";
                if (_meant.TryGetValue(e.Number, out var meant))
                {
                    if (e.Alt || !meant.SetEquals(_state.Select(CommitKeys.KindOf).Where(k => k != 0)))
                        _wrongKeys ??= $"{Show(key)} of a commit came with {string.Join(" ", _state.Where(CommitKeys.IsModifier).Select(m => Show(new KeyStroke(m, false))))}";
                    if (_down.Contains(LAlt))
                        _wrongKeys ??= $"Excel took {Show(key)} of a commit with Alt just pressed";
                    if (!_done.Add(key.Vk))
                        _wrongKeys ??= $"{Show(key)} came twice in one commit";
                }
            }
            if (e.From == From.User && !e.Up && (!_gate.IsIdle || e.Vk is Enter or Esc))
                _gate.NoteTyped(key);
            if (e.From is not (From.LetGo or From.Batch) && !_gate.IgnoresKeys && _gate.Takes(key, e.From == From.PlayBack, e.Alt))
            {
                Note($"  {_running} kept {Show(key)}");
                if (_swallows && _running == Who.Excel && _queues[Who.Excel].Any(x => !x.IsClick && x.Up == e.Up))
                    _kind = e.Up;
                return;
            }

            if (e.Up)
                _seen.Remove(e.Vk);
            else
                _seen.Add(e.Vk);
            if (e.Up || CommitKeys.IsModifier(e.Vk) || e.Vk == Caps)
                return;
            if (e.From == From.Batch)
            {
                _excelEdits = e.Vk == CommitKeys.VkF2 || (_excelEdits && e.Vk is not (Enter or Esc or CommitKeys.VkTab));
                return;
            }

            // The formula bar's own hook: with the overlay editing, a key in the grid goes there. It counts
            // once it is in the formula; an overlay that no longer edits ignores it.
            if (_running == Who.Excel && (_opening || _begun?.IsGivenUp == false))
            {
                Note($"  Excel sent {Show(key)} on to the overlay");
                return;
            }

            // A formula is open, and the other workbook's grid had the keyboard as the key was typed.
            if (_toGrid && _running == Who.Excel && _editing && !_committing && e.From == From.User)
            {
                var onEditor = _front == Who.Overlay || _random.Next(3) == 0; // it took the keyboard just now
                var owner = KeyOwners.Of(onEditor ? WindowKind.Editor : WindowKind.Sheet, onEditor ? WindowKind.Editor : WindowKind.ExcelMain, false,
                    OverlayFreeAt - _wentAt > 0 && Now - OverlayFreeAt <= 300);
                if (onEditor)
                    Focus(Who.Overlay);
                if (owner == KeyOwner.Excel)
                {
                    _onSheet ??= $"{Show(key)} was left to Excel, and";
                    return;
                }

                Note($"  Excel gives {Show(key)} to {owner}");
                var given = new Typed(e.Vk, _state.Contains(LShift) || _state.Contains(RShift), _state.Contains(LCtrl) || _state.Contains(RCtrl), _state.Contains(AltGr), _capsTaken);
                if (owner == KeyOwner.Nobody)
                    _gate.LoseKey(key);
                else
                    _posts.Enqueue(() => _forwarded.Add(() =>
                    {
                        if (_editing && !_committing && !_gate.IsDropping)
                            Arrive(given, e.From);
                        else
                            _gate.LoseKey(key);
                    }, _queues[Who.Overlay].Count > 0 && _front != Who.Overlay, _background.Enqueue));
                return;
            }

            if (_moves && _running == Who.Excel && _editing && !_committing && e.From == From.User)
            {
                Note($"  Excel handed {Show(key)} to the overlay");
                var handed = new Typed(e.Vk, _state.Contains(LShift) || _state.Contains(RShift), _state.Contains(LCtrl) || _state.Contains(RCtrl), _state.Contains(AltGr), _capsTaken);
                Focus(_running = Who.Overlay);
                Arrive(handed, e.From);
                return;
            }

            bool Is(ICollection<ushort> view, ushort a, ushort b) => view.Contains(a) || view.Contains(b);
            var typed = new Typed(e.Vk, Is(_state, LShift, RShift), Is(_state, LCtrl, RCtrl), _state.Contains(AltGr), _capsTaken);
            Note($"  {_running} got {Show(typed)}");
            if (e.From == From.PlayBack && (_state.Contains(LAlt) || (e.Alt && !_usesAltGr)) && !_lostAlt)
                _wrongKeys ??= Show(typed) + " was played back with Alt down";
            if (Seen >= _loose && (Is(_seen, LShift, RShift) != typed.Shift || Is(_seen, LCtrl, RCtrl) != typed.Ctrl))
                _unheard ??= $"{Show(typed)} came while the program had not heard of Shift or Ctrl changing";
            if (_running == Who.Overlay)
            {
                _inHand = () => Arrive(typed, e.From);
                if (_random.Next(8) == 0)
                    _overlayBusyUntil = Now + _random.Next(60);
            }
            else
                Arrive(typed, e.From);
        }

        private void Arrive(Typed typed, From from)
        {
            _arrived.Add(typed);
            NoteArrival(typed.Vk, from == From.PlayBack);
            if (_editing && _running != _expected && _arrived.Count > _loose && !_awayInCommit)
                _onSheet ??= Show(typed) + $" came to {_running}, its formula is in {_expected}, and";
            Act(typed);
        }

        private readonly bool _books;
        private readonly bool _moves;

        /// <summary>How often a click took the keyboard from the overlay since it opened.</summary>
        private int _moved;

        /// <summary>The user went to the other workbook during a commit, and is back in the formula's before typing on; 0: no.</summary>
        private int _bookBackAt;

        private string? _unheard;

        /// <summary>The modifiers each key of a commit was meant to have, by its event's number.</summary>
        private readonly Dictionary<int, HashSet<ushort>> _meant = new();

        /// <summary>The keys Excel got for this commit.</summary>
        private readonly HashSet<ushort> _done = new();
        private string? _wrongKeys;
        private readonly bool _gaps;

        /// <summary>Another program came in front in the moment before a play-back: some of the text is gone, the rest has to work.</summary>
        private bool _wentElsewhere;

        // ------------------------------------------------------------ Excel and the overlay

        private void Act(Typed key)
        {
            void ToExcel(Action release)
            {
                _leaveNext = _gate.PutBack(Equal);
                release();
            }

            if (key.Vk is not (Enter or Esc or Equal) && ((_editing && !_committing) || _excelEdits))
                _entry.Add(key.Vk);
            if (key.Vk == Enter && ((_editing && !_committing) || (_running == Who.Excel && !_editing && _excelEdits)))
                CheckEntry();
            if (_editing && !_committing)
            {
                if (key.Vk == Enter)
                {
                    _enteredAt = _typedAt[_lastCame];
                    Enters(entering: true);
                }
                else if (key.Vk == Esc)
                {
                    _enteredAt = _typedAt[_lastCame];
                    _gate.Hold(entering: true);
                    _editing = false;
                    Focus(Who.Excel);
                    _macros.Enqueue(() =>
                    {
                        GoesBack();
                        _gate.LeadOn(_editIn);
                        ReleaseToExcel();
                    });
                }
            }
            else if (_running == Who.Excel && !_editing && _excelEdits)
            {
                if (key.Vk is Enter or Esc)
                {
                    _excelEdits = false;
                    BookInFront(_editIn);
                }
            }
            else if (_running == Who.Excel && !_editing && key is { Vk: Equal, Shift: false, Ctrl: false })
            {
                if (_leaveNext || (!_isScene && _random.Next(10) == 0))
                {
                    _leaveNext = false;
                    _excelEdits = true; // the overlay doesn't take it: Excel's own edit
                    NewEntry();
                    _editIn = _book;
                    _expected = Who.Excel;
                    return;
                }

                _gate.Hold();
                _opening = true;
                _gate.EditWindow = _editIn = _book;
                if (!_isScene && _random.Next(8) == 0)
                    _overlayBusyUntil = Now + _random.Next(1500);
                var opens = _isScene || _random.Next(12) != 0;
                var fails = !_isScene && _random.Next(25) == 0; // after it took the keyboard
                var opening = new Opening(() => Now, isClickKept: () => _gate.IsClickKept);
                _expected = Who.Overlay;
                _arrived.RemoveAt(_arrived.Count - 1); // counted once it's in one of the two
                var came = _lastCame;
                _accounted.Remove(came);
                _typedFor[came] = new[] { _book }; // Excel took it here
                _release = (() => opening.IsSettled && (!IsKeyWaiting || _looks >= 50), release =>
                {
                    _opening = false;
                    if (opening.IsOpen)
                    {
                        _posts.Enqueue(release);
                        return;
                    }

                    Note("the overlay didn't open");
                    _gate.TurnBack();
                    if (_front != Who.Other)
                        BookInFront(_editIn);
                    Focus(Who.Excel);
                    if (!opening.TookKeyboard)
                    {
                        ToExcel(release);
                        return;
                    }

                    var taken = false;
                    _background.Enqueue(() => taken = true);
                    _release = (() => taken && _caughtUp == _clicks && (!IsKeyWaiting || _looks >= 50), ToExcel, _gate.HoldNumber, null);
                    _looks = 0;
                }, _gate.HoldNumber, null);
                _looks = 0;
                _posts.Enqueue(() =>
                {
                    if (!opening.Start())
                        return;
                    _begun = opening;
                    Stuck();
                    _posts.Enqueue(() =>
                    {
                        var focused = opens && opening.TakeKeyboard();
                        if (focused)
                            Focus(Who.Overlay);
                        Stuck();
                        _posts.Enqueue(() =>
                        {
                            _begun = null;
                            if (focused && !fails)
                            {
                                opening.Opened();
                                _arrived.Add(key);
                                _accounted.Add(came);
                                _editing = true;
                                _committing = false;
                                _moved = 0;
                                NewEntry();
                                return;
                            }

                            opening.Fail();
                        });
                    });

                    void Stuck()
                    {
                        if (!_isScene && _random.Next(40) == 0)
                            _overlayBusyUntil = Now + _random.Next(6500);
                    }
                });
            }
            else if (!_editing && !key.Ctrl && key.Vk is not (Enter or Esc) && _arrived.Count >= _loose && _dropped.Count == 0 && !_last && !_awayInCommit)
            {
                _onSheet ??= Show(key);
            }
        }

        private List<ushort> Modifiers() => CommitKeys.Modifiers.Where(IsDown).ToList();

        private bool Batch(Func<List<ushort>, List<KeyStroke>> keys)
        {
            var modifiers = Modifiers();
            if (Front != FrontWindow.Ours || _book != _editIn || CommitKeys.Switching.Any(IsDown))
                return false;
            return _gate.SendBatch(keys(modifiers.Concat(_gate.UpsHeldBack()).Concat(new[] { Enter }.Where(IsDown)).Distinct().ToList()), modifiers);
        }

        private void Commit()
        {
            Focus(Who.Excel);
            _done.Clear();
            if (!GoesBack() || !Batch(CommitKeys.OpenEdit))
            {
                Written(); // directly
                return;
            }

            var filled = false; // the text has been sent
            var looks = 0;
            var steps = new Queue<Func<List<ushort>, List<KeyStroke>>>(new Func<List<ushort>, List<KeyStroke>>[]
            {
                m => CommitKeys.Fill(m, CommitKeys.Content.Paste), m => CommitKeys.Finish(m, FinishKey.Enter)
            });
            var refuse = !_isScene && _random.Next(6) == 0;
            var away = false;
            var switching = -1;
            _watch = () =>
            {
                if ((Front == FrontWindow.Other || _book != _editIn || _gate.IsBatchElsewhere) && !away)
                {
                    away = true;
                    _awayInCommit = true;
                    _overtakes.Add((_typed.Count, _typed.Count));
                }

                if (Front == FrontWindow.Other)
                    _gate.HoldOn(); // what comes after Enter is dropped with the refusal

                // In its edit Excel can only be got out of it once the user is back.
                if (away && Front != FrontWindow.Ours && (_excelEdits || (!_gate.BatchDelivered && looks++ < 50)))
                    return;
                if (away)
                {
                    _excelEdits = false;
                    _watch = null;
                    if (refuse)
                    {
                        Refused();
                        return;
                    }

                    // The cell is written directly.
                    Written();
                    _overtakes[_overtakes.Count - 1] = (_overtakes[_overtakes.Count - 1].Away, _typed.Count);
                    _awayInCommit = false;
                    return;
                }

                if (Front == FrontWindow.None)
                    return;
                if (!CommitKeys.Switching.Any(IsDown))
                    switching = -1;
                else if (switching < 0)
                    switching = Now;
                if (switching >= 0)
                {
                    if (Now - switching <= GateKeeper.ForgottenMs)
                        return;
                    _excelEdits = false;
                    _watch = null;
                    Refused();
                    return;
                }

                if (!_gate.BatchDelivered)
                {
                    if (IsKeyWaiting || looks++ < 50)
                        return;
                    // The batch went to another program, in front for a moment.
                    _excelEdits = false;
                    _watch = null;
                    if (filled)
                        Refused();
                    else
                        Written();
                    return;
                }

                looks = 0;
                if (_gate.BatchRest is { Count: > 0 } rest)
                {
                    _gate.HoldOn();
                    Batch(m => CommitKeys.LetGo(m).Concat(rest).ToList());
                    return;
                }

                if (steps.Count > 0)
                {
                    _gate.HoldOn();
                    if (Batch(steps.Peek()))
                    {
                        steps.Dequeue();
                        filled = true;
                    }

                    return;
                }

                _watch = null;
                if (refuse)
                    Refused();
                else
                    Written();
            };
        }

        private void Refused()
        {
            // The overlay first takes what was typed before Excel had the keyboard.
            var taken = false;
            _background.Enqueue(() => taken = true);
            _release = (() => taken && _caughtUp == _clicks, _ => BackToOverlay(), 0, null);
            _looks = 0;
        }

        private void BackToOverlay()
        {
            _gate.Hold();
            _clickLeadsTo = 0;
            _opening = true;
            _refusing = true;
            _posts.Enqueue(() =>
            {
                Note("refused");
                _committing = false;
                NewEntry();
                _isRefused = true;
                _lost = Math.Max(_lost, _typed.Count - 1);
                Focus(Who.Overlay);
                _opening = false;
                if (_random.Next(4) == 0)
                    _busyUntil = Now + _random.Next(2500);
            });
            _release = (() => !_opening && (!IsKeyWaiting || _looks >= 50), release => _posts.Enqueue(() =>
            {
                release();
                _refusing = false;
                if (_awayInCommit)
                    _overtakes[_overtakes.Count - 1] = (_overtakes[_overtakes.Count - 1].Away, _typed.Count);
                _awayInCommit = false;
            }), _gate.HoldNumber, "refused");
            _looks = 0;
        }

        private void Written()
        {
            _written++;
            _posts.Enqueue(() => _editing = _committing = false);
            if (_clickLeadsTo != 0)
                BookInFront(_clickLeadsTo);
            if (_clickLeadsTo != 0)
                _gate.LeadTo(_clickLeadsTo);
            else
                _gate.LeadOn(_editIn);
            _clickLeadsTo = 0;
            ReleaseToExcel();
        }

        private void ReleaseToExcel()
        {
            var taken = false;
            _background.Enqueue(() => taken = true);
            _release = (() => taken && _caughtUp == _clicks, release => release(), _gate.HoldNumber, null);
            _looks = 0;
        }

        private void ExcelTimers()
        {
            _watch?.Invoke();
            if (_release is not { } r)
                return;
            _looks++;
            if (!r.Ready() || _gate.IsPlayBackComing)
                return;
            _release = null;
            r.OnReceiver(() => _gate.Release(r.Hold, r.DropWhy));
        }

        // ------------------------------------------------------------ running it

        private void Step()
        {
            if (_front != Who.Other)
                _backAt ??= _leftAt is null ? null : Now;
            else if (_leftAt is null || _backAt is not null)
                (_leftAt, _backAt) = (Now, null);
            Now += _random.Next(3);
            _switchedKeeping &= AreKeysWaiting;
            if (_bookBackAt != 0 && Now >= _bookBackAt)
            {
                _bookBackAt = 0;
                BookInFront(_editIn);
            }

            if (_script.Count > 0 && _bookBackAt == 0 && Now >= _nextKeyAt && _random.Next(2) == 0)
            {
                _script.Dequeue().Do();
                if (_script.Count > 0)
                    _nextKeyAt = Now + _script.Peek().Gap;
                return;
            }

            if (_front != Who.Other || !_queues.Values.All(q => q.Count == 0) || Now < _busyUntil || Now < _overlayBusyUntil)
                _awayAt = Now;
            else if (Now - _awayAt > 200)
                NoteLeftDown("in the other program");

            _running = _random.Next(2) == 0 ? Who.Excel : Who.Overlay;
            if (Now < (_running == Who.Excel ? _busyUntil : _overlayBusyUntil))
                return;
            if (_running == Who.Excel)
            {
                if (Now - _excelRan > 1000)
                    _excelBack = Now;
                _excelRan = Now;
            }

            if (_running == Who.Excel && _clickWaits)
            {
                _clickWaits = false;
                _gate.NoteClick();
                return;
            }

            if (_running == Who.Overlay)
                _overlayRan = Now;
            if (Now - _stallAt >= 100)
                _gate.LookAway();
            if (_running == Who.Excel && Now - _stallAt >= 100)
            {
                _stallAt = Now;
                _gate.LookForStall(_committing, hung: Now - _overlayRan > 500);
            }

            if (_queues[_running].Count == 0 && !(_running == Who.Overlay && _inHand is not null))
            {
                // By a timer, so not each time.
                if (_running == Who.Excel && Now - ExcelFreeAt >= FreeMs)
                    ExcelFreeAt = Now;
                else if (_running == Who.Overlay && Now - OverlayFreeAt >= FreeMs)
                    OverlayFreeAt = Now;
                _gate.LookForPause();
            }

            if (_queues[_running].Count == 0 && _looksDue.FindIndex(l => l.Who == _running && Now >= l.At) is var due and >= 0)
            {
                _looksDue.RemoveAt(due);
                NoteFree();
                _gate.LookAgain();
                return;
            }

            var posts = _running != Who.Excel ? _posts : _excelEdits && _watch is null ? NoMacros : _macros; // none while Excel edits
            if (_running == Who.Overlay && _inHand is { } act)
            {
                _inHand = null;
                act();
            }
            else if (posts.Count > 0)
            {
                NoteFree();
                posts.Dequeue()();
            }
            else if (_queues[_running].Count > 0 && CanTake())
                Take();
            else if (_running == Who.Excel)
                ExcelTimers();
            else if (_background.Count > 0)
                _background.Dequeue()();
            else if (_clickTurn is { } turn && Now - turn.Began > 9000)
            {
                _clickTurn = null;
                _gate.EndTurn(turn.Number, done: false);
            }
        }

        /// <summary>Our own work begins on a thread, and looks whether a key waits there.</summary>
        private void NoteFree()
        {
            if (_queues[_running].Count > 0 || (_running == Who.Overlay && _inHand is not null))
                return;
            if (_running == Who.Excel)
                ExcelFreeAt = Now;
            else
                OverlayFreeAt = Now;
        }

        private void Settle()
        {
            for (var i = 0; i < (_lostAlt ? 30000 : 2000); i++)
            {
                Step();
                if (Now < _busyUntil || Now < _overlayBusyUntil || _posts.Count > 0 || _begun is not null || _clickTurn is not null)
                    i = 0; // not at rest yet
            }
        }

        public string? Run()
        {
            while (_script.Count > 0)
                Step();
            if (_lostAlt)
            {
                Settle();
                Now += 11000;
                _excelRan = Now;
                Inject(LAlt, true, From.User);
            }

            Settle();
            _excelRan = Now += 11000; // whatever waits for a rescue gets it
            Settle();
            // The next key after it all is an ordinary one.
            _last = true;
            Key(Letter());
            while (_script.Count > 0)
                Step();
            Settle();
            return Check() is { } fault ? fault + "\n" + _log : null;
        }

        /// <summary>A Shift, Ctrl or Alt is down that the user isn't holding.</summary>
        private void NoteLeftDown(string where)
        {
            var left = _down.Where(m => CommitKeys.IsModifier(m) && !_fingers.Contains(m)).ToList();
            if (left.Count > 0 && !_lostAlt)
                _wrongKeys ??= $"{string.Join(" ", left.Select(m => Show(new KeyStroke(m, false))))} left down {where}";
        }

        private string? Check()
        {
            NoteLeftDown("at the end");
            foreach (var i in _ignored.OrderByDescending(i => i))
            {
                _typed.RemoveAt(i);
                _loose -= i < _loose ? 1 : 0;
                for (var n = 0; n < _overtakes.Count; n++)
                    _overtakes[n] = (_overtakes[n].Away - (i < _overtakes[n].Away ? 1 : 0), _overtakes[n].Refused - (i < _overtakes[n].Refused ? 1 : 0));
            }

            foreach (var (view, name) in new[] { (_down, "Windows"), (_state, "the thread"), (_seen, "the program") })
                if (view.Where(CommitKeys.IsModifier).ToList() is { Count: > 0 } stuck)
                    return $"STUCK for {name}: {string.Join(" ", stuck.Select(m => Show(new KeyStroke(m, false))))}";
            if (_hole is not null)
                return "HOLE: " + _hole;
            if (_wrongBook is not null)
                return "WRONG WORKBOOK: " + _wrongBook;
            if (_wrongKeys is not null)
                return "WRONG KEYS: " + _wrongKeys;
            if (!_gate.IsIdle)
                return "HELD: the gate isn't open again";
            if (_capsNow != _userCaps || _capsTaken != _userCaps)
                return $"CAPS LOCK: {_capsNow}, for the thread {_capsTaken}, the user has it {_userCaps}";
            if (_wrongDrop is not null)
                return "DROPPED " + _wrongDrop;
            if ((_wentElsewhere || _typedOn) && (_arrived.Count == 0 || _arrived[_arrived.Count - 1].Vk != _typed[_typed.Count - 1].Vk))
                return "DEAD: the last key didn't arrive";
            if (!_wentElsewhere && !(_typedOn ? _typed.Select(t => t.Vk).OrderBy(v => v).SequenceEqual(_arrived.Select(t => t.Vk).Concat(_dropped).OrderBy(v => v)) : Interleaved()))
                return $"KEYS: typed {string.Join(" ", _typed.Select(Show))}\n  arrived {string.Join(" ", _arrived.Select(Show))}\n  dropped {_dropped.Count}";
            if (_onSheet is not null && !_wentElsewhere)
                return $"LOOSE: {_onSheet} came outside any edit";
            return _unheard is null ? null : "UNHEARD: " + _unheard;
        }

        /// <summary>
        ///     What was typed is what arrived and what was dropped, each in order. One exception: another
        ///     program came in front during a commit. Until Excel has refused that one, what is typed on coming
        ///     back can overtake what was still on its way; each of the two stays in order.
        /// </summary>
        private bool Interleaved()
        {
            if (_typed.Count != _arrived.Count + _dropped.Count)
                return false;
            var reach = new HashSet<int> { 0 }; // how many have arrived of the typed so far
            var from = 0;
            foreach (var (back, refused) in _overtakes.Append((_typed.Count, _typed.Count)))
            {
                reach = Merged(reach, from, back, refused);
                from = refused;
            }

            return reach.Contains(_arrived.Count);
        }

        /// <summary>The typed keys from..back and back..to, each in order, one among the other.</summary>
        private HashSet<int> Merged(HashSet<int> reach, int from, int back, int to)
        {
            var at = new HashSet<(int First, int Second, int Arrived)>(reach.Select(a => (from, back, a)));
            for (var n = from; n < to; n++)
            {
                var next = new HashSet<(int, int, int)>();
                foreach (var (first, second, a) in at)
                {
                    if (first < back)
                        Take(first, (first + 1, second));
                    if (second < to)
                        Take(second, (first, second + 1));

                    void Take(int i, (int First, int Second) then)
                    {
                        if (a < _arrived.Count && (i < _loose ? _arrived[a].Vk == _typed[i].Vk : _arrived[a] == _typed[i]))
                            next.Add((then.First, then.Second, a + 1));
                        if (n - a is var d && d >= 0 && d < _dropped.Count && _dropped[d] == _typed[i].Vk)
                            next.Add((then.First, then.Second, a));
                    }
                }

                at = next;
            }

            return new HashSet<int>(at.Select(x => x.Arrived));
        }

        private void Note(string what) => _log.Append($"  {Now} {what}\n");

        private static string Show(Typed k) => (k.Caps ? "Caps+" : "") + (k.Alt ? "AltGr+" : "") + (k.Ctrl ? "Ctrl+" : "") + (k.Shift ? "Shift+" : "") + Name(k.Vk);

        private static string Show(KeyStroke k) => Name(k.Vk) + (k.Up ? "^" : "v");

        private static string Name(ushort vk) => vk switch
        {
            Equal => "=",
            0x01 => "Click",
            Enter => "Enter",
            Esc => "Esc",
            LShift => "LShift",
            RShift => "RShift",
            LCtrl => "LCtrl",
            RCtrl => "RCtrl",
            LAlt => "Alt",
            AltGr => "AltGr",
            Caps => "CapsLock",
            LWin => "Win",
            >= 0x30 and <= 0x5A => ((char)vk).ToString(),
            _ => vk.ToString("X")
        };
    }
}
