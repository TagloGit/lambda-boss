namespace LambdaBoss.FormulaBar.Undo;

/// <summary>Who has the window in front.</summary>
internal enum FrontWindow
{
    /// <summary>None, for a moment, between two windows.</summary>
    None,
    Ours,
    Other
}

/// <summary>A click taken while another program is or was in front: what it was for.</summary>
internal enum ClickOrigin
{
    /// <summary>Made with the workbook in front.</summary>
    Ordinary,

    /// <summary>It brought the user back from the other program, and that is all it does.</summary>
    BringsBack,

    /// <summary>Excel was busy, and takes it too late to tell.</summary>
    Unknown
}

/// <summary>What the key gate needs to know of Windows, and can ask of it.</summary>
internal interface IKeyWorld
{
    int Now { get; }

    /// <summary>The thread now running is Excel's, not the overlay's.</summary>
    bool OnExcelThread { get; }

    FrontWindow Front { get; }

    /// <summary>The keyboard is in a workbook's cells, Excel's own edit or the overlay; not in a dialog, say.</summary>
    bool IsInCells { get; }

    /// <summary>
    ///     Since when Excel's thread comes round without long gaps; now, while it's in one (a long
    ///     calculation). What it is to do is late then, not forgotten.
    /// </summary>
    int ExcelRunsSince { get; }

    /// <summary>A key waits for the thread now running.</summary>
    bool IsKeyWaiting { get; }

    /// <summary>The key is down, by every event so far.</summary>
    bool IsDown(ushort vk);

    /// <summary>The key was down when the thread now running took its last key.</summary>
    bool WasDown(ushort vk);

    /// <summary>Presses keys, with our scan code; how many were sent.</summary>
    int Send(IReadOnlyList<KeyStroke> keys, bool playBack);

    /// <summary>Lets go of modifiers that were played back. The gate doesn't hear of it when they come.</summary>
    void LetGo(IReadOnlyList<KeyStroke> keys);

    /// <summary>Calls <see cref="GateKeeper.LookAgain" /> after so long, on the thread now running.</summary>
    void LookAgainIn(int ms);

    /// <summary>These keys of the user's are given up.</summary>
    void Dropped(IReadOnlyList<KeyStroke> keys, string why);

    /// <summary>The window in front, when it is ours: a workbook's, with the overlay and dialogs over it.</summary>
    long Window { get; }

    /// <summary>The workbook's window in front, or the last one that was while another program is; 0: none yet.</summary>
    long LastWindow { get; }

    /// <summary>Since when it is that one; not too early.</summary>
    int WindowSince { get; }

    /// <summary>The workbook's window in front before that one; 0: none.</summary>
    long WindowBefore { get; }

    /// <summary>The overlay isn't opening, and no commit is running.</summary>
    bool IsSettled { get; }

    /// <summary>A cell is being edited, in the overlay (or about to be) or, asked on its thread, by Excel itself.</summary>
    bool IsEntryOpen { get; }

    /// <summary>The overlay has a formula open and isn't committing it: what is typed is for that, whichever workbook is in front.</summary>
    bool IsOverlayOpen { get; }

    /// <summary>The overlay's window has the keyboard.</summary>
    bool HasOverlayKeyboard { get; }

    /// <summary>
    ///     Calls <see cref="GateKeeper.LookAgain" /> on the overlay's thread once that has no key waiting; before
    ///     that, if asked, the overlay takes the keyboard, as soon as no mouse button is down.
    /// </summary>
    void LookOnOverlay(bool takeKeyboard);

    /// <summary>When Excel's thread last came round with no key and no click waiting.</summary>
    int ExcelFreeAt { get; }

    /// <summary>The same for the overlay's.</summary>
    int OverlayFreeAt { get; }

    /// <summary>So many keys are gone in all, for the user to know; or all were typed after the Enter of a refused formula.</summary>
    void Lost(int keys, bool afterEnter);

    /// <summary>An Enter was kept: so many keys of its entry are gone, and so many typed on after it were dropped.</summary>
    void Kept(int missing, int typedOn, bool again);

    void Log(string message);
}

/// <summary>
///     What <see cref="KeyGate" /> decides: which keys are kept, when, and what is played back. No
///     Windows calls, so a test can run it through any order of events. One caller at a time.
/// </summary>
internal sealed class GateKeeper
{
    /// <summary>A hold this old was forgotten.</summary>
    public const int ForgottenMs = 10000;

    /// <summary>Keys played back this long ago, and no longer on their way, went somewhere else.</summary>
    private const int LostMs = 2000;
    private const int SwitchLookMs = 20;

    /// <summary>The reason of a <see cref="Drop" /> after a refused formula.</summary>
    public const string Refused = "refused";

    /// <summary>Two threads took the keys, and which was typed first can't be told.</summary>
    public const string OrderUnknown = "their order can't be told";

    /// <summary>Typed on after lost keys.</summary>
    public const string TypedOn = "typed on after lost keys";
    private const string ClickFailed = "after a click that couldn't be done";

    /// <summary>Why a click isn't used: see <see cref="LoseClick" />.</summary>
    public const string ClickLate = "after a click that came to nothing";
    private const string LeftWindow = "another window came in front";
    private const int AwayLookMs = 50;

    /// <summary>The same, when the thread that gets them has looked and has no key waiting: with another program in front, and after it.</summary>
    private const int GoneMs = 60;
    private const int GoneOursMs = 500;
    private const int RefusalsAllowed = 10;

    private enum Mode
    {
        Open,
        Holding,
        PlayingBack
    }

    private readonly IKeyWorld _world;
    private readonly HeldKeys _held = new();
    private readonly KeyTurns _turnsOfKeys = new();

    /// <summary>The letters kept since keeping began; so many of them have been played back.</summary>
    private readonly List<KeyTurns.Typed> _told = new();
    private int _toldPlayed;

    /// <summary>So many have their place before every key to come: see <see cref="HeldKeys.HandOver" />.</summary>
    private int _toldHanded;

    /// <summary>Keys were lost because of their order: that of a Shift's press and release can't be told either.</summary>
    private bool _isOrderLost;

    /// <summary>Keys being played back when a hold began again: typed before any in <see cref="_held" />.</summary>
    private readonly HeldKeys _heldAgain = new();
    private readonly List<ushort> _released = new();

    /// <summary>
    ///     The modifiers down for the next key the program gets, or when none has come yet, for the first
    ///     held one. Not as Windows has them: it counts the keys kept here too.
    /// </summary>
    private HashSet<ushort> _downAtFirst = new();

    /// <summary>The modifiers the user holds once all that is being played back has come.</summary>
    private HashSet<ushort> _downAfter = new();

    /// <summary>
    ///     Modifiers played back as pressed that Windows had as let go. Their release is on its way, in
    ///     front of the play-back, or else it went to another program and never comes.
    /// </summary>
    private readonly HashSet<ushort> _releaseDue = new();

    /// <summary>Modifiers we let go for a key typed before the user pressed them: Windows having them up says nothing.</summary>
    private readonly HashSet<ushort> _letGoByUs = new();

    /// <summary>Modifiers a play-back pressed and none has let go since: their release can still be among the kept keys.</summary>
    private readonly HashSet<ushort> _pressedByUs = new();

    /// <summary>Modifiers the play-back now coming lets go, which were up when it was sent.</summary>
    private readonly HashSet<ushort> _playedUp = new();

    /// <summary>
    ///     The locks that aren't as they were for the first held key. Every press turns Windows' lock over,
    ///     kept here or not.
    /// </summary>
    private readonly HashSet<ushort> _turned = new();

    /// <summary>
    ///     Modifiers whose release was kept here when the gate gave up with another program in front: this
    ///     program still has them as down.
    /// </summary>
    private readonly HashSet<ushort> _upsUnheard = new();

    /// <summary>Shift and Ctrl were compared with Windows at the end of this hold.</summary>
    private bool _evened;

    /// <summary>Times in a row Windows took none of the keys.</summary>
    private int _refusals;

    private volatile Mode _mode = Mode.Open;
    private int _since;
    private int _since0;
    private int _batchLeft;
    private int _playBackLeft;
    private int _playedAt;
    private bool _playedToExcel;

    /// <summary>What was sent and hasn't come yet, each with its place in the play-back.</summary>
    private readonly List<(int At, KeyStroke Key)> _coming = new();

    private IReadOnlyList<KeyStroke> _sent = Array.Empty<KeyStroke>();

    /// <summary>So many of them went through to the program.</summary>
    private int _passed;

    /// <summary>Some of this play-back went to Excel, though it was for the overlay: the rest is kept again.</summary>
    private bool _isAstray;

    /// <summary>When the overlay was asked to take the keyboard back; null: it wasn't.</summary>
    private int? _askedAt;
    private int? _regainedAt;
    private bool _isTaking;
    private int _asks;

    /// <summary>A double click takes the keyboard away twice. After that the user wants to be elsewhere.</summary>
    private const int AsksAllowed = 2;
    private const int KeyboardMs = 2000;
    private bool _wasOtherInFront;

    /// <summary>A play-back waits for the user to come back from another program: releases may have gone there.</summary>
    private bool _isAway;

    private bool _isBack;
    private bool _isClicked;
    private int _backAt;

    /// <summary>The window the kept keys are for; 0: not known.</summary>
    private long _home;
    private int _homeLooks;

    /// <summary>Some of the kept keys were typed in another workbook than the rest.</summary>
    private bool _isMixed;

    /// <summary>An Enter, Tab or Esc typed is on its way, or what it does is.</summary>
    private bool _isEntering;

    /// <summary>The workbook window it was typed in; 0: can't be told.</summary>
    private long _enteredIn;

    /// <summary>The one all letters after it were typed in; 0: from several, or can't be told. Null: none yet.</summary>
    private long? _nextIn;

    /// <summary>Of the keys being played back, the letters still to come.</summary>
    private int _comingLetters;
    private bool _enterComing;
    private bool _releaseAsked;

    /// <summary>The held keys are given up once the last of the play-back has come: why.</summary>
    private string? _dropWhy;

    /// <summary>Times in a row a play-back found no window in front.</summary>
    private int _frontLooks;

    /// <summary>Times in a row a play-back waited for the release of a kept Alt or Win that is on its way.</summary>
    private int _upLooks;

    /// <summary>When a release began to wait for Alt or Win to come up; null: none is waiting.</summary>
    private int? _switchingSince;

    /// <summary>The keyboard is going from Excel to the overlay, not back.</summary>
    private bool _fromExcel;

    /// <summary>What to do for each <see cref="CommitKeys.Click" /> in <see cref="_held" />, in order.</summary>
    private readonly List<KeptTurn> _clicks = new();

    /// <param name="Do">See <see cref="KeyGate.KeepClick" />.</param>
    /// <param name="Window">The one clicked; 0: not known.</param>
    /// <param name="Front">The one then in front: for a first click on another workbook, not the same.</param>
    private sealed record KeptTurn(Action<int> Do, long Window, long Front);

    /// <summary>The click whose turn it is, and the keys after it wait for; 0: none.</summary>
    private int _turn;
    private int _turns;
    private KeptTurn? _turnOf;
    private int _turnHold;

    /// <summary>It was told to go ahead: if the gate gives up now, that click isn't among what is lost.</summary>
    private bool _turnGoes;
    private int _gone;

    /// <summary>Another hold began during this turn, and its release has come.</summary>
    private bool _releasedInTurn;

    public GateKeeper(IKeyWorld world) => _world = world;

    /// <summary>What comes from now on is typed after all that is kept.</summary>
    private void HandOverKept()
    {
        _held.HandOver();
        _toldHanded = _told.Count;
    }

    /// <summary>Counts the holds: a release meant for one before this mustn't end it.</summary>
    public int HoldNumber { get; private set; }

    /// <summary>For the log. Any thread.</summary>
    public string State => $"{_mode}, release asked {_releaseAsked}, away {_isAway}, turn {_turn}, still coming {_playBackLeft}";

    /// <summary>Nothing is kept or on its way. Any thread.</summary>
    public bool IsIdle => _mode == Mode.Open;

    /// <summary>A key needs no look at all. Any thread.</summary>
    public bool IgnoresKeys => IsIdle && _upsUnheard.Count == 0 && !_isDropping && _missing == 0;

    /// <summary>Typed keys were lost, and the user hasn't paused since: see <see cref="Lose" />.</summary>
    private volatile bool _isDropping;
    private int _lost;
    private bool _lostAfterEnter;

    /// <summary>The Enter itself is among them: the formula is whole, but still open.</summary>
    private bool _lostEnter;
    private int _lastPress;

    /// <summary>
    ///     Keys lost from the entry now open. It stays so after the pause, whatever is typed, until the
    ///     entry ends or an Enter was kept for it: the user may not have seen the message.
    /// </summary>
    private volatile int _missing;
    private int _escapes;

    /// <summary>The dropping began with an Enter kept for so many missing keys; 0: it didn't.</summary>
    private int _keptFor;
    private const int PauseMs = 500;

    /// <summary>Lost keys are being cleared up. Any thread.</summary>
    public bool IsDropping => _isDropping;

    /// <summary>The same, or the open entry misses some: <see cref="LookForPause" /> is needed. Any thread.</summary>
    public bool IsLosing => _isDropping || _missing > 0;

    /// <summary>The batch's keys have all reached Excel.</summary>
    public bool BatchDelivered => Volatile.Read(ref _batchLeft) <= 0;

    /// <summary>Keys played back are still on their way.</summary>
    public bool IsPlayBackComing => _playBackLeft > 0 && !PlayBackLost();

    /// <summary>
    ///     What Excel wasn't given of the last batch, to send again; empty: it got all. A key of it came
    ///     with a modifier it wasn't meant to have, pressed just before the batch was sent: with Alt, F2
    ///     is Save As. That key and those after it were kept from Excel.
    /// </summary>
    public IReadOnlyList<KeyStroke> BatchRest { get; private set; } = Array.Empty<KeyStroke>();

    /// <summary>
    ///     Excel took a key of the last batch after another of its windows had come in front: that key and
    ///     those after it were kept from it, or a formula would go into the other workbook.
    /// </summary>
    public bool IsBatchElsewhere { get; private set; }

    private long _batchWindow;
    private IReadOnlyList<KeyStroke> _batch = Array.Empty<KeyStroke>();

    /// <summary>The modifiers of the batch itself that Excel has as down.</summary>
    private readonly HashSet<ushort> _batchDown = new();

    /// <summary>Times in a row a play-back was taken back for a modifier.</summary>
    private int _takenBack;

    private bool IsSwitching => CommitKeys.Switching.Any(_world.IsDown);

    /// <summary>Keeps every key from now on. On the thread that is giving the keyboard away.</summary>
    /// <param name="entering">By the Enter or Esc noted last: see <see cref="HasLeftSinceEnter" />.</param>
    public void Hold(bool entering = false)
    {
        _isEntering &= entering || _mode != Mode.Open;
        _fromExcel = _world.OnExcelThread;
        _home = _world.Front == FrontWindow.Ours ? _world.Window : 0;
        if (_home != 0 && EditWindow != 0 && !_fromExcel && (_mode == Mode.PlayingBack || !IsSinceWindow(_world.OverlayFreeAt)))
            _home = EditWindow; // this Enter can be from before the user went to the other workbook
        HoldNumber++;
        _asks = 0;
        _releasedInTurn = false;
        if (_mode != Mode.Open)
            _turnsOfKeys.Move(toExcel: !_fromExcel, _world.Now);
        _heldAgain.HandOver();
        HandOverKept();
        HoldOn();
    }

    /// <summary>
    ///     The same hold goes on, but the keyboard goes back from the overlay to Excel: what Excel takes
    ///     from now on was typed after what the overlay has taken.
    /// </summary>
    public void TurnBack()
    {
        if (_mode != Mode.Holding)
            return;
        _fromExcel = false;
        _turnsOfKeys.Move(toExcel: true, _world.Now);
        _heldAgain.HandOver();
        HandOverKept();
    }

    /// <summary>A click waits for the keys before it.</summary>
    public bool IsClickKept => _clicks.Count > 0;

    /// <summary>The key that began this hold is to be played back too, before all others. False: it is lost.</summary>
    public bool PutBack(ushort vk)
    {
        if (_mode != Mode.Holding || _isDropping)
        {
            _world.Dropped(new[] { new KeyStroke(vk, false) }, TypedOn);
            Lose(1, "the overlay didn't open");
            return false;
        }

        _heldAgain.PutFirst(new KeyStroke(vk, true));
        _heldAgain.PutFirst(new KeyStroke(vk, false));
        return true;
    }

    /// <summary>Goes on keeping keys, for as long again.</summary>
    public void HoldOn()
    {
        if (_mode == Mode.Open)
        {
            _turned.Clear();
            _upsUnheard.RemoveWhere(m => _world.IsDown(m) || !_world.WasDown(m));
            _downAtFirst = new HashSet<ushort>(CommitKeys.Modifiers.Where(m => _world.WasDown(m) && !_upsUnheard.Contains(m)));
            _evened = false;
            _isMixed = false;
            _upLooks = 0;
            _isAway = _isBack = _isClicked = false;
            _asks = 0;
            _told.Clear();
            _toldPlayed = _toldHanded = 0;
            _isOrderLost = false;
            _since0 = _world.Now;
            _turnsOfKeys.Begin(_fromExcel, _world.Now);
            _turnsOfKeys.Move(toExcel: !_fromExcel, _world.Now);
        }

        _askedAt = null;
        _since = _world.Now;
        _releaseAsked = false;
        _dropWhy = null;
        _switchingSince = null;
        _mode = Mode.Holding;
    }

    /// <summary>
    ///     Plays the kept keys back and opens the gate; or, with <paramref name="dropWhy" />, gives up the
    ///     letters among them. On the thread that gets them.
    /// </summary>
    public void Release(int hold, string? dropWhy = null)
    {
        if (_mode != Mode.Holding || HoldNumber != hold)
            return;
        _turnsOfKeys.Arrived(_world.Now);
        if (dropWhy is not null)
            Drop(dropWhy);
        else if (_turn != 0 && (_turnGoes || _heldAgain.All(k => k.Up || CommitKeys.IsModifier(k.Vk))))
            _releasedInTurn = true;
        else
        {
            if (_turn != 0)
                PutTurnBack(); // the = before the click is to be played again first
            PlayBack();
        }
    }

    /// <summary>
    ///     A click on the sheet. Every key typed before it has left Windows' queue by now: it is kept here,
    ///     or its thread is at work on it. So its turn comes after the kept ones, and it starts by waiting
    ///     for that thread.
    /// </summary>
    /// <param name="turn">See <see cref="KeyGate.KeepClick" />.</param>
    /// <param name="committing">The keyboard is on its way to Excel, though nothing was kept any more.</param>
    /// <param name="window">The workbook window clicked; 0: not known.</param>
    public void KeepClick(Action<int> turn, bool committing, long window = 0)
    {
        NotePress();
        if (_playBackLeft == 0)
            Rescue();
        if (_isDropping)
        {
            _world.Dropped(new[] { CommitKeys.Click }, TypedOn);
            Lose(1, TypedOn);
            return;
        }

        var open = _mode == Mode.Open;
        if (open)
        {
            _fromExcel = !committing;
            _home = _world.Front == FrontWindow.Ours ? _world.Window : 0;
            HoldOn(); // no new number: a release still to come is then not too old to count
            if (!committing)
                _turnsOfKeys.Arrived(_world.Now); // the editor has the keyboard already
        }
        else
        {
            NoteWindow(window);
            if (_home == 0)
                _home = window;
        }

        _held.Add(CommitKeys.Click, onFirstThread: false);
        HandOverKept();
        // One that can be older than the change of window was made in its own.
        var isFirst = _world.Front == FrontWindow.Ours && _world.Window != window && IsSinceWindow(_world.ExcelFreeAt);
        _clicks.Add(new KeptTurn(turn, window, isFirst ? _world.Window : window));
        if (open)
            PlayBack();
    }

    /// <summary>A click of an open entry comes to nothing: lost like a key, and the kept ones with it.</summary>
    public void LoseClick()
    {
        if (_isDropping)
        {
            _world.Dropped(new[] { CommitKeys.Click }, TypedOn);
            Lose(1, TypedOn);
            return;
        }

        _held.Add(CommitKeys.Click, onFirstThread: false);
        Lose(0, ClickLate);
    }

    public const string KeyLate = "it came to Excel as the overlay took the keyboard";

    /// <summary>The same of an Enter: nothing is missing from the entry. An Esc or a Tab can have been for a suggestion.</summary>
    public const string EnterLate = "an Enter: " + KeyLate;

    /// <summary>A key of an open entry that can't be put in its place: lost, and what is typed on with it.</summary>
    public void LoseKey(KeyStroke key)
    {
        var why = key.Vk == CommitKeys.VkReturn ? EnterLate : KeyLate;
        _world.Dropped(new[] { key }, why);
        Lose(1, why);
    }

    /// <summary>Was the click now taken made before the user left for another program, by coming back, or after that?</summary>
    /// <param name="left">When another program was last seen to come in front; null: never.</param>
    /// <param name="back">When ours was again; null: not yet.</param>
    /// <param name="freeAt">When Excel's thread last had no click waiting: this one was made after that.</param>
    public static ClickOrigin OriginOf(int? left, int? back, int freeAt, int now)
    {
        if (left is not { } away || (back is { } since && freeAt - since > 0))
            return ClickOrigin.Ordinary;
        return freeAt - away > 0 && (back is null || now - back < 200) ? ClickOrigin.BringsBack : ClickOrigin.Unknown;
    }

    public void EndTurn(int turn, bool done)
    {
        if (_turn != turn || turn == 0)
        {
            if (done || turn == 0 || turn != _gone)
                return;
            _world.Dropped(new[] { CommitKeys.Click }, ClickFailed); // the gate was opened meanwhile
            Lose(1, ClickFailed);
            return;
        }

        var wait = HoldNumber != _turnHold && !_releasedInTurn;
        var window = _turnOf!.Window;
        EndTurn();
        if (done && window != 0)
            _home = window; // not the one now in front: the user may have gone on to another
        if (!done)
        {
            _held.PutFirst(CommitKeys.Click); // lost like a key, and the rest with it
            Drop(ClickFailed);
        }
        else if (!wait) // else the release of that other hold plays them
            PlayBack();
    }

    /// <summary>See <see cref="KeyGate.PutBack(int, bool)" />. True too when the turn is over.</summary>
    public bool PutBack(int turn, bool busy)
    {
        if (_turn != turn || turn == 0)
            return true;
        if (_releasedInTurn || (HoldNumber == _turnHold && !busy))
        {
            if (_turnOf is { Window: not 0 } click && _world.Front == FrontWindow.Ours && _world.Window != click.Window && _world.Window != click.Front)
            {
                _world.Log("FormulaBar: another window came in front before a click was done");
                EndTurn(turn, done: false);
                return true;
            }

            _turnGoes = true;
            _gone = turn;
            return false;
        }

        PutTurnBack();
        return true;
    }

    private void PutTurnBack()
    {
        _held.PutFirst(CommitKeys.Click);
        _clicks.Insert(0, _turnOf!);
        EndTurn();
    }

    private void EndTurn()
    {
        _turn = 0;
        _turnOf = null;
        _turnGoes = false;
        _releasedInTurn = false;
    }

    private void StartTurn()
    {
        _turnOf = _clicks[0];
        _clicks.RemoveAt(0);
        _held.RemoveFirst(1);
        _turn = ++_turns;
        _turnHold = HoldNumber;
        _since = _world.Now;
        _mode = Mode.Holding;
        _releaseAsked = false;
        _turnOf.Do(_turn);
    }

    private const int StallTicks = 50;
    private const int HungTicks = 200;
    private (int Hold, int Sends, bool Hung) _stallMark;
    private int _sends;
    private int _stalls;

    /// <summary>Why keys were given up that nothing took, though both threads were free.</summary>
    public const string Stalled = "nothing took them for 5 s";

    /// <summary>
    ///     Every 100 ms, on Excel's thread when it comes round: keys kept for 5 s without being sent on are given
    ///     up, with the message. Not counted: another program in front, a click's turn and a held Alt, which have
    ///     limits of their own, and <paramref name="busy" />.
    /// </summary>
    /// <param name="busy">A commit is on its way, or a dialog is the user's to answer.</param>
    /// <param name="hung">The overlay's thread doesn't come round. A slow first edit takes 8 s at times, so this gets 20 s.</param>
    public void LookForStall(bool busy, bool hung)
    {
        if (IsIdle || busy || _turn != 0 || _world.Front != FrontWindow.Ours || IsSwitching || _stallMark != (HoldNumber, _sends, hung))
        {
            _stallMark = (HoldNumber, _sends, hung);
            _stalls = 0;
            return;
        }

        if (++_stalls < (hung ? HungTicks : StallTicks))
            return;
        _stalls = 0;
        _world.Log(hung ? $"FormulaBar: the editor's thread hangs, keys kept for 20 s: {State}" : $"FormulaBar: keys kept for 5 s: {State}");
        GiveUp(hung ? "the editor's thread hangs" : Stalled);
    }

    /// <summary>A release that had to wait looks again.</summary>
    public void LookAgain()
    {
        if (_playBackLeft > 0 && _mode != Mode.Open && _world.OnExcelThread == _playedToExcel)
        {
            // Sent as another program came in front, the keys went there. Our queue is empty here, so they
            // aren't on their way: what the user types once back mustn't wait for them.
            var age = _world.Now - _playedAt;
            _wasOtherInFront |= _world.Front == FrontWindow.Other;
            if (PlayBackLost() || (_wasOtherInFront && AreFreeSince(_playedAt + GoneMs) && age > (_world.Front == FrontWindow.Other ? GoneMs : GoneOursMs)))
            {
                _world.Log($"FormulaBar: {_playBackLeft} key(s) played back went to another program");
                if (_world.Front == FrontWindow.Other && _mode == Mode.PlayingBack)
                {
                    GiveUp("another program is in front");
                    return;
                }

                if (_comingLetters > 0)
                    Lose(_comingLetters, "another program got them");
                _playBackLeft = 0;
                _downAtFirst = new HashSet<ushort>(_downAfter);
                if (_mode == Mode.PlayingBack)
                {
                    PlayBack();
                    return;
                }
            }
            else if (_mode == Mode.PlayingBack || (!_releaseAsked && _dropWhy is null))
            {
                _world.LookAgainIn(SwitchLookMs);
            }
        }

        if (_mode != Mode.Holding)
            return;
        if (_dropWhy is { } why)
            Drop(why);
        else if (_releaseAsked && IsPlayBackComing)
            _world.LookAgainIn(SwitchLookMs);
        else if (_releaseAsked)
            PlayBack();
    }

    public bool SendBatch(IReadOnlyList<KeyStroke> keys, IEnumerable<ushort> released)
    {
        _released.AddRange(released);
        _batch = keys;
        _batchDown.Clear();
        BatchRest = Array.Empty<KeyStroke>();
        IsBatchElsewhere = false;
        _batchWindow = _world.Window;
        Volatile.Write(ref _batchLeft, keys.Count);
        return _world.Send(keys, playBack: false) == keys.Count;
    }

    /// <summary>A key of a batch reached Excel. True: Excel isn't to have it, see <see cref="BatchRest" />.</summary>
    /// <param name="key">Which.</param>
    /// <param name="withAlt">See <see cref="Takes" />.</param>
    /// <param name="refused">Excel isn't on the cell it is for.</param>
    /// <param name="elsewhere">Another of Excel's windows has the keyboard.</param>
    public bool TakesBatchKey(KeyStroke key, bool withAlt, bool refused = false, bool elsewhere = false)
    {
        var at = _batch.Count - Interlocked.Decrement(ref _batchLeft) - 1;
        var kind = CommitKeys.KindOf(key.Vk);
        if (kind != 0 && key.Up)
            return !_batchDown.Remove(kind) && BatchRest.Count > 0; // one Excel saw pressed, it sees let go too
        if (BatchRest.Count > 0)
            return true;
        if (kind == 0 && !key.Up && (elsewhere || (_world.Front == FrontWindow.Ours && _world.Window != _batchWindow)))
        {
            IsBatchElsewhere = refused = true;
            _world.Log("FormulaBar: another workbook came in front before a commit's keys were taken: kept from it");
        }

        if (kind != 0)
            _batchDown.Add(kind);
        else if (!key.Up && (refused || !HasModifiers(_batchDown, withAlt) || IsPressedSince(key.Vk)) && at >= 0 && at < _batch.Count)
        {
            BatchRest = _batchDown.Select(m => new KeyStroke(m, false)).Concat(_batch.Skip(at)).ToList();
            if (!refused)
                _world.Log("FormulaBar: a modifier was pressed just before a commit's keys: they are sent again");
            return true;
        }

        return false;
    }

    /// <summary>
    ///     Pressed after the key was sent, so still behind it, but Excel looks at the keyboard itself: with
    ///     Alt just down, an F2 sent without it still opened Save As.
    /// </summary>
    private bool IsPressedSince(ushort vk) =>
        CommitKeys.Modifiers.Any(m => (vk == CommitKeys.VkF2 || CommitKeys.KindOf(m) == CommitKeys.VkMenu) && _world.IsDown(m));

    /// <summary>For the key now taken, just these modifiers are down.</summary>
    private bool HasModifiers(IEnumerable<ushort> meant, bool withAlt)
    {
        var down = new HashSet<ushort>(CommitKeys.Modifiers.Where(_world.WasDown).Select(CommitKeys.KindOf));
        if (withAlt)
            down.Add(CommitKeys.VkMenu);
        return down.SetEquals(meant.Select(CommitKeys.KindOf));
    }

    /// <summary>Modifiers let go while the gate held: Excel has to hear of it before the next key.</summary>
    public List<ushort> UpsHeldBack() => _isOrderLost
        ? _heldAgain.Concat(_held).Where(k => k.Up && CommitKeys.IsModifier(k.Vk) && !_world.IsDown(k.Vk)).Select(k => k.Vk).Distinct().ToList()
        : CommitKeys.UpsHeldBack(_heldAgain.Concat(_held));

    /// <summary>A key, not of a batch, reached this thread. True: the gate keeps it.</summary>
    /// <param name="key">Which.</param>
    /// <param name="ours">It was played back.</param>
    /// <param name="withAlt">
    ///     Its message says Alt was down. Once another program has come in front, the thread's key state no
    ///     longer does, and Excel goes by the message: F2 still opened Save As.
    /// </param>
    public bool Takes(KeyStroke key, bool ours, bool withAlt = false)
    {
        if (_mode == Mode.Open)
        {
            _upsUnheard.Remove(key.Vk);
            return IsTypedOn(key, ours);
        }

        if (!ours)
            Rescue();
        if (IsTypedOn(key, ours))
        {
            if (ours && _comingLetters > 0)
                _comingLetters--; // it has come: kept, not lost
            if (ours && --_playBackLeft <= 0 && _mode == Mode.PlayingBack)
                PlayBack();
            return true;
        }

        if (ours && !key.Up && IsLetter(key.Vk))
            _comingLetters--;
        var at = ours ? TakeComing(key) : -1;
        // A click on the title bar or the ribbon has taken the keyboard from the overlay: in the grid, the rest
        // of the formula would be typed into the cell. What comes here from now on was typed after what the
        // overlay has.
        if (_mode == Mode.PlayingBack && IsAstray(key, ours, at))
        {
            _isAstray = true;
            _fromExcel = false;
            _turnsOfKeys.Move(toExcel: true, _playedAt);
            HandOverKept();
            Wait(5);
        }

        // The user went to another workbook, or a dialog opened, just as it was sent: it waits with the rest,
        // and is then given up with them.
        if (ours && _mode == Mode.PlayingBack && !key.Up && IsLetter(key.Vk) && (IsElsewhere || IsInDialog))
            Wait(5);

        // A modifier pressed just before the play-back was sent: with Alt, a letter opens a menu.
        if (ours && _mode == Mode.PlayingBack && !key.Up && !CommitKeys.IsModifier(key.Vk) && !CommitKeys.IsLock(key.Vk))
        {
            // Alt and Win aren't always played back as they were: one missing is no fault, one too many is.
            if (HasModifiers(_downAtFirst.Where(m => !CommitKeys.Switching.Contains(m) || _world.WasDown(m) || (withAlt && CommitKeys.KindOf(m) == CommitKeys.VkMenu)), withAlt))
                _takenBack = 0;
            else if (_takenBack++ < RefusalsAllowed)
            {
                // It and the rest are played again, with the AltGr that was played for it.
                foreach (var m in CommitKeys.Switching.Where(m => _downAtFirst.Contains(m) && !_world.IsDown(m)).ToList())
                {
                    _downAtFirst.Remove(m);
                    _heldAgain.Add(new KeyStroke(m, false), _world.OnExcelThread == _fromExcel);
                }

                Wait(5);
            }
            else
            {
                _world.Log("FormulaBar: a key played back went through with a modifier it wasn't typed with");
                _missing = Math.Max(1, _missing); // its Enter is kept once
            }
        }

        if (_mode == Mode.Holding || (_mode == Mode.PlayingBack && !ours))
        {
            if (!ours && !key.Up && IsLetter(key.Vk))
            {
                NoteWindow(0);
                if (!IsOrderTold())
                {
                    _held.Add(key, _world.OnExcelThread == _fromExcel);
                    Lose(0, OrderUnknown);
                    _isOrderLost = true;
                    return true;
                }
            }

            (ours ? _heldAgain : _held).Add(key, _world.OnExcelThread == _fromExcel);
            if (!key.Up && CommitKeys.IsLock(key.Vk) && !_turned.Remove(key.Vk))
                _turned.Add(key.Vk);
            if (!ours && !key.Up && _playedUp.Contains(key.Vk))
                _letGoByUs.Add(key.Vk); // pressed just before we let it go
            if (!ours && !key.Up && !BatchDelivered && CommitKeys.IsModifier(key.Vk)
                && _batch.Skip(_batch.Count - _batchLeft).Any(k => k.Up && CommitKeys.Sided(k.Vk) == key.Vk))
                _released.Add(key.Vk); // the same, by the batch on its way
            if (ours)
                _playBackLeft--; // the last one: the timer plays them back
            else if (_mode == Mode.PlayingBack && !key.Up && CommitKeys.IsLock(key.Vk))
                Wait(5); // typed before the play-back was sent, and now the wrong way round for it: play that again
            return true;
        }

        if (_mode == Mode.PlayingBack)
        {
            _downAtFirst = CommitKeys.DownAfter(_downAtFirst, new[] { key });
            _passed++;
            if (--_playBackLeft <= 0)
                PlayBack(); // what was typed during the play-back; none: the gate opens
        }

        return false;
    }

    private int TakeComing(KeyStroke key)
    {
        var i = _coming.FindIndex(c => c.Key == key);
        if (i < 0)
            return -1;
        var at = _coming[i].At;
        _coming.RemoveAt(i);
        return at;
    }

    /// <summary>Played back for the overlay, it came to Excel; or to the overlay, but one before it did and is still waiting there.</summary>
    private bool IsAstray(KeyStroke key, bool ours, int at) =>
        ours && !_playedToExcel && at >= 0 && _world.IsOverlayOpen && _world.IsSettled
        && (_world.OnExcelThread || (!key.Up && IsLetter(key.Vk) && _coming.Any(c => c.At < at && !c.Key.Up && IsLetter(c.Key.Vk))));

    private static int Number(KeyStroke key) => key.Vk * 2 + (key.Up ? 1 : 0);

    /// <summary>The two threads took the keys in any order: back to the one they were sent in, after those that went through.</summary>
    private void PutInOrder()
    {
        _isAstray = false;
        // Something else among them was put there for a reason.
        if (!_heldAgain.Select(Number).OrderBy(n => n).SequenceEqual(_sent.Skip(_passed).Select(Number).OrderBy(n => n)))
            return;
        _heldAgain.Clear();
        // Alt and Win are never put back by themselves: see Takes.
        foreach (var m in CommitKeys.Switching.Where(m => _downAtFirst.Contains(m) && !_world.IsDown(m)).ToList())
        {
            _downAtFirst.Remove(m);
            _heldAgain.Add(new KeyStroke(m, false), onFirstThread: false);
        }

        foreach (var k in _sent.Skip(_passed))
            _heldAgain.Add(k, onFirstThread: false);
    }

    /// <summary>
    ///     The keys are for the overlay, and something else has the keyboard: it is asked to take it back, and
    ///     sends them then. True: not now.
    /// </summary>
    private bool IsKeyboardAway()
    {
        var hasIt = _world.HasOverlayKeyboard;
        if (!_world.IsOverlayOpen || !_world.IsSettled || (hasIt && !_world.OnExcelThread && _askedAt is null))
        {
            _askedAt = null;
            return false;
        }

        if (hasIt && !_world.OnExcelThread)
        {
            // Excel first takes what was typed while it had the keyboard: that goes along, in its place.
            _regainedAt ??= _world.Now;
            FromExcelAgain();
            if (_world.ExcelFreeAt - _regainedAt > 0)
            {
                _askedAt = _regainedAt = null;
                _turnsOfKeys.Arrived(_world.Now);
                return false;
            }

            Wait(SwitchLookMs);
            return true;
        }

        if (!hasIt && _regainedAt is not null)
            _askedAt = _regainedAt = null; // taken away once more
        _mode = Mode.Holding;
        _releaseAsked = true;
        if (_askedAt is not { } asked)
        {
            if (_asks++ >= AsksAllowed)
            {
                PutInOrder();
                GiveUp(KeyboardTaken);
                return true;
            }

            _askedAt = _world.Now;
            _regainedAt = null;
            _isTaking = false;
            _world.Log("FormulaBar: the keyboard went to Excel during a play-back: the editor takes it back");
            _world.LookOnOverlay(takeKeyboard: false);
        }
        else if (!_isTaking && !_world.OnExcelThread)
        {
            FromExcelAgain();
            _world.LookOnOverlay(takeKeyboard: true);
        }
        else if (!hasIt && _world.Now - asked > KeyboardMs)
        {
            GiveUp(KeyboardTaken);
        }
        else if (!_world.OnExcelThread)
        {
            _world.LookAgainIn(SwitchLookMs);
        }

        return true;
    }

    /// <summary>The overlay has taken all that was typed for it until now: what it gets next comes after Excel's.</summary>
    private void FromExcelAgain()
    {
        if (_isTaking)
            return;
        _isTaking = true;
        _fromExcel = true;
        _turnsOfKeys.Arrived(_world.Now);
        _turnsOfKeys.Move(toExcel: false, _world.Now);
        HandOverKept();
    }

    public const string KeyboardTaken = "the editor lost the keyboard";

    /// <summary>
    ///     A thread takes keys and clicks late when it is busy. Only when it has had none waiting since this
    ///     window came in front was the one it takes now made here.
    /// </summary>
    private bool IsSinceWindow(int freeAt) => freeAt - _world.WindowSince > 0;

    /// <summary>A letter typed by the user, on either thread: where was that?</summary>
    public void NoteTyped(KeyStroke key)
    {
        if (key.Up || !IsLetter(key.Vk))
            return;
        // Both threads: an older one, typed before the switch, can still wait for the other.
        var isHere = IsSinceWindow(_world.ExcelFreeAt) && IsSinceWindow(_world.OverlayFreeAt);
        var at = isHere || _world.WindowBefore == 0 ? _world.LastWindow : 0;
        if (_isEntering && (!IsIdle || !_world.IsSettled))
            _nextIn = _nextIn is null || _nextIn == at ? at : 0;
        else if (Enters(key))
            (_isEntering, _enteredIn, _nextIn) = (true, at, null);
    }

    /// <summary>
    ///     The user went to another workbook after the Enter or Esc now being dealt with, or it can't be told: they
    ///     stay there. Typed there, on a formula that points to it, it leads back to the formula's.
    /// </summary>
    public bool HasLeftSinceEnter => _isEntering && _enteredIn != _world.Window;

    /// <summary>The formula is in, or given up: where what was typed since goes.</summary>
    /// <param name="window">The formula's.</param>
    public void LeadOn(long window)
    {
        _home = window;
        if (HasLeftSinceEnter && _nextIn == _world.Window && _world.Front == FrontWindow.Ours)
            (_home, _isMixed) = (_world.Window, false); // all of it was typed there
        // The next formula can be among it, with its Enter.
        var coming = _playBackLeft > 0 ? _coming.Select(c => c.Key) : Enumerable.Empty<KeyStroke>();
        var kept = coming.Concat(_heldAgain).Concat(_held).Where(k => !k.Up && IsLetter(k.Vk)).ToList();
        var enter = kept.FindIndex(Enters);
        _isEntering = enter >= 0;
        _enteredIn = _nextIn ?? 0;
        _nextIn = enter >= 0 && enter < kept.Count - 1 ? _enteredIn : null;
    }

    /// <summary>Excel has gone to this window: what is kept is for there.</summary>
    public void LeadTo(long window) => _home = window;

    /// <summary>The window of the formula in the overlay: after it, Excel goes back there by itself.</summary>
    public long EditWindow { get; set; }

    /// <summary>A dialog, a pane or another window of Excel's has the keyboard, and would take them.</summary>
    private bool IsInDialog => _world.Front == FrontWindow.Ours && !_world.IsInCells;

    private int? _dialogSince;

    /// <summary>A dialog can be gone again at once.</summary>
    private const int DialogMs = 1000;

    /// <summary>Another workbook is in front than the one the kept keys are for, and would take them.</summary>
    private bool IsElsewhere => _home != 0 && _world.Front == FrontWindow.Ours && _world.Window != _home && !_world.IsOverlayOpen;

    /// <summary>A key or click is being kept: is it for where the others are for?</summary>
    /// <param name="clicked">The window clicked, if any.</param>
    private void NoteWindow(long clicked)
    {
        var last = _world.LastWindow; // the key can be from just before the user went to another program
        if (last == 0)
            return;
        var isHere = IsSinceWindow(_world.OnExcelThread ? _world.ExcelFreeAt : _world.OverlayFreeAt);
        if (_home == 0) // also with the overlay open: it may yet fail to open
            _home = clicked != 0 ? clicked : isHere || _world.WindowBefore == 0 ? last : _world.WindowBefore;
        // For the open formula, unless one of those before it enters that.
        if (_world.IsOverlayOpen && !_enterComing && !_heldAgain.Concat(_held).Any(Enters))
            return;
        bool IsStrange(long at) => at != 0 && at != _home && at != EditWindow && at != clicked && at != _turnOf?.Window && _clicks.All(c => c.Window != at);
        _isMixed |= IsStrange(last) || (!isHere && IsStrange(_world.WindowBefore));
    }

    /// <summary>The user does something, and what they did before has waited too long: it is let go, or given up.</summary>
    private void Rescue()
    {
        if (_mode == Mode.Holding && !IsPlayBackComing && _world.Now - _since > ForgottenMs
            && _world.Now - _world.ExcelRunsSince > ForgottenMs)
        {
            _world.Log("FormulaBar: keys held for 10 s: letting them go");
            if (IsSwitching)
                GiveUp("held for 10 s");
            else
                PlayBack();
        }

        if (PlayBackLost() && (_mode == Mode.PlayingBack || _releaseAsked))
        {
            _world.Log($"FormulaBar: {_playBackLeft} key(s) played back never came: the keyboard is the user's again");
            GiveUp("the play-back never came");
        }
    }

    /// <summary>
    ///     The mouse was pressed in one of our windows. Keys kept while the user was in another program were
    ///     for the cell they left: not for this one.
    /// </summary>
    public void NoteClick()
    {
        NotePress();
        // One that comes while the user is still away was made before they left: it keeps its place.
        if (!_isAway || _isClicked || _mode != Mode.Holding || _world.Front == FrontWindow.Other)
            return;
        _isClicked = true; // what comes after it is for where it leads
        _home = 0;
        Lose(_comingLetters, "another cell was clicked first");
    }

    /// <summary>The letter now taken has a place among those kept, and those already played back.</summary>
    private bool IsOrderTold()
    {
        var onExcel = _world.OnExcelThread;
        if (_world.WindowSince - _since0 >= 0)
            _turnsOfKeys.Loose(_world.WindowSince);
        var key = _turnsOfKeys.Of(onExcel, onExcel ? _world.ExcelFreeAt : _world.OverlayFreeAt, _world.Now);
        var isFirst = onExcel == _fromExcel;
        // Kept ones of the other thread: as HeldKeys puts them.
        var isTold = true;
        for (var i = 0; i < _told.Count && isTold; i++)
            isTold = _told[i].Excel == key.Excel || (isFirst && i >= _toldPlayed && i >= _toldHanded ? KeyTurns.IsBefore(key, _told[i]) : KeyTurns.IsBefore(_told[i], key));
        _told.Add(key);
        return isTold;
    }

    /// <summary>It goes the way of the lost keys it was typed with: see <see cref="Lose" />.</summary>
    private bool IsTypedOn(KeyStroke key, bool ours)
    {
        if (!_isDropping) // behind a click or other keys it waits first, and is looked at when played back
            return (_mode == Mode.Open || (ours && _mode == Mode.PlayingBack)) && IsKept(key);
        if (key.Up)
            return false;
        NotePress();
        if (!IsLetter(key.Vk) || (key.Vk == CommitKeys.VkEscape && ++_escapes > 1)) // pressed again, Esc is meant
            return false;
        _world.Dropped(new[] { key }, TypedOn);
        Lose(ours && _mode == Mode.Open ? 0 : 1, TypedOn); // 0: counted when the play-back was given up
        return true;
    }

    /// <summary>Something typed is kept, or still on its way back: it isn't even in an edit yet.</summary>
    public bool IsTypingKept => _comingLetters > 0 || _heldAgain.Concat(_held).Any(k => !k.Up && IsLetter(k.Vk));

    private static bool Enters(KeyStroke key) => !key.Up && key.Vk is CommitKeys.VkReturn or CommitKeys.VkTab or CommitKeys.VkEscape;

    private static bool IsLetter(ushort vk) => !CommitKeys.IsModifier(vk) && !CommitKeys.IsLock(vk);

    /// <summary>
    ///     Typed keys are gone, and the kept ones go with them: what was typed along with them makes no sense
    ///     without. A formula with a hole in it can be a valid one, with a wrong value. So everything more of
    ///     the same burst is dropped as it comes, its Enter too, until the user has paused.
    /// </summary>
    /// <param name="letters">How many, besides those kept here.</param>
    /// <param name="why">See <see cref="Refused" />: then what is typed on is dropped even if nothing is lost yet.</param>
    public void Lose(int letters, string why)
    {
        _comingLetters = 0;
        _isMixed = false;
        var kept = _heldAgain.Concat(_held).Where(k => !k.Up && IsLetter(k.Vk)).ToList();
        if (_turn != 0 && !_turnGoes)
        {
            kept.Insert(0, CommitKeys.Click);
            var noRelease = HoldNumber == _turnHold || _releasedInTurn;
            EndTurn();
            if (noRelease && _mode == Mode.Holding)
                Wait(5); // the turn's end would have opened the gate
        }

        _clicks.Clear();
        if (kept.Count > 0)
        {
            _heldAgain.RemoveLetters();
            _held.RemoveLetters();
            _world.Dropped(kept, why);
        }

        letters += kept.Count;
        if (letters == 0 && why != Refused)
            return;
        if (!_isDropping)
        {
            _lost = 0;
            _lostAfterEnter = true;
            _lostEnter = false;
            StartDropping();
        }

        _lostAfterEnter &= why is Refused or TypedOn or EnterLate;
        _lostEnter |= why == EnterLate;
        _lost += letters;
        if (!_lostAfterEnter)
        {
            _missing = _lost;
            _keptFor = 0;
        }

        Tell();
    }

    private void Tell(bool again = false)
    {
        if (_keptFor > 0)
            _world.Kept(_keptFor, _lost, again);
        else if (_lost > 0)
            _world.Lost(_lost, _lostAfterEnter && !_lostEnter);
    }

    private void StartDropping()
    {
        _escapes = _keptFor = 0;
        _lastPress = _world.Now;
        _isDropping = true;
    }

    /// <summary>The first key that would enter an entry with a hole in it: kept, and what is typed on with it.</summary>
    private bool IsKept(KeyStroke key)
    {
        if (_missing == 0 || key.Up || !IsLetter(key.Vk))
            return false;
        if (_world.OnExcelThread && !_world.IsEntryOpen)
        {
            _missing = 0;
            return false;
        }

        // With the arrows and their neighbours Excel enters a number or text typed in the cell.
        if (key.Vk is not (CommitKeys.VkReturn or CommitKeys.VkTab) && !(_world.OnExcelThread && key.Vk is >= 0x21 and <= 0x28))
            return false;
        _world.Dropped(new[] { key }, TypedOn);
        KeepEntry();
        return true;
    }

    /// <summary>An arrow or a click is about to enter the formula. True: it has a hole in it, and that is kept as its Enter would be.</summary>
    public bool KeepsMove()
    {
        if (_missing == 0)
            return false;
        KeepEntry();
        return true;
    }

    private void KeepEntry()
    {
        StartDropping();
        _keptFor = _missing;
        _missing = _lost = 0;
        _lostAfterEnter = true;
        _world.Log($"FormulaBar: entry kept: {_keptFor} key(s) or click(s) made for this cell are gone");
        Tell();
        Lose(0, TypedOn); // what is kept was typed or clicked after it
    }

    /// <summary>
    ///     Both threads have been without a waiting key since half a second after the last press came: what
    ///     comes from now on was pressed after a pause. And the overlay can show what was lost.
    /// </summary>
    public void LookForPause()
    {
        if (_missing > 0 && _world.OnExcelThread && !_world.IsEntryOpen)
            _missing = 0; // entered or discarded
        if (!_isDropping || !_world.IsSettled)
            return;
        if (AreFreeSince(_lastPress + PauseMs) || _world.ExcelFreeAt - _lastPress >= ForgottenMs)
            EndDropping();
    }

    /// <summary>A key or a mouse button was pressed: no pause yet.</summary>
    public void NotePress() => _lastPress = _world.Now;

    /// <summary>The bar is switched off.</summary>
    public void Forget()
    {
        EndDropping();
        _missing = 0;
    }

    /// <summary>The next key is an ordinary one.</summary>
    private void EndDropping()
    {
        Tell(again: true); // said before the overlay was open, nobody saw it
        _lost = _keptFor = 0;
        _isDropping = false;
    }

    /// <summary>Something went wrong: the keyboard is the user's.</summary>
    public void Fail()
    {
        var user = UserHolds();
        var ours = _pressedByUs.Where(m => !user.Contains(m) && _world.IsDown(m)).ToList();
        _mode = Mode.Open;
        Lose(_comingLetters, "a fault");
        EndTurn();
        _missing = Math.Max(1, _missing); // the key it came with still goes through
        _playBackLeft = 0;
        _isAway = _isBack = _releaseAsked = false;
        _dropWhy = null;
        _switchingSince = _askedAt = null;
        _heldAgain.Clear();
        _held.Clear();
        _released.Clear();
        _releaseDue.Clear();
        _letGoByUs.Clear();
        if (ours.Count > 0)
            LetGo(ours);
    }

    /// <summary>
    ///     Gives up the letters kept, and opens the gate. Shift and Ctrl end up as the user has them:
    ///     what they did meanwhile is still played back.
    /// </summary>
    public void Drop(string why)
    {
        if (_mode == Mode.Open)
            return;
        if (IsPlayBackComing)
        {
            // Those are among the letters to give up: let through, they'd end in the formula still open.
            _mode = Mode.Holding;
            _dropWhy = why;
            _world.LookAgainIn(SwitchLookMs);
            return;
        }

        if (_world.Front == FrontWindow.Other)
        {
            GiveUp(why);
            return;
        }

        _dropWhy = null;
        _isAway = _isBack = false;
        Lose(_comingLetters, why);
        _mode = Mode.Holding;
        PlayBack();
    }

    /// <summary>
    ///     Opens the gate at once and forgets everything. No key is pressed: the only ones sent let go of
    ///     a modifier the user has released, which we pressed or whose release we kept.
    /// </summary>
    public void GiveUp(string why)
    {
        if (_mode == Mode.Open)
            return;
        _dialogSince = null;
        Lose(_comingLetters, why);
        _isAway = _isBack = false;
        var kept = _heldAgain.Concat(_held).ToList();
        var user = UserHolds();
        var ours = _world.Front == FrontWindow.Ours;
        var up = CommitKeys.Modifiers.Where(m => !user.Contains(m)
                                                 && (_releaseDue.Contains(m) || ((ours || _world.IsDown(m)) && kept.Any(k => k.Vk == m)) || ((_playBackLeft > 0 || _pressedByUs.Contains(m)) && _world.IsDown(m))))
            .Select(m => new KeyStroke(m, true)).ToList();
        // Kept presses of a lock count: it ends as the user has it.
        foreach (var l in CommitKeys.Locks.Where(l => kept.Count(k => k.Vk == l && !k.Up) % 2 == 1 != _turned.Contains(l)))
            up.AddRange(new[] { new KeyStroke(l, true), new KeyStroke(l, false), new KeyStroke(l, true) });
        if (!ours)
            _upsUnheard.UnionWith(kept.Where(k => k.Up && CommitKeys.IsModifier(k.Vk) && !user.Contains(k.Vk)).Select(k => k.Vk));
        _mode = Mode.Open;
        EndTurn();
        _clicks.Clear();
        _releaseAsked = false;
        _dropWhy = null;
        _switchingSince = _askedAt = null;
        _playBackLeft = _comingLetters = 0;
        _heldAgain.Clear();
        _held.Clear();
        _released.Clear();
        _releaseDue.Clear();
        _letGoByUs.Clear();
        SendAll(up);
    }

    private int SendAll(List<KeyStroke> keys)
    {
        var sent = 0;
        for (var i = 0; i < RefusalsAllowed && sent < keys.Count; i++)
            sent += Math.Max(0, Send(keys.Skip(sent).ToList()));
        return sent;
    }

    private int Send(IReadOnlyList<KeyStroke> keys)
    {
        var sent = _world.Send(keys, playBack: true);
        foreach (var k in keys.Take(Math.Max(0, sent)).Where(k => CommitKeys.IsModifier(k.Vk)))
            if (k.Up)
                _pressedByUs.Remove(k.Vk);
            else
                _pressedByUs.Add(k.Vk);
        return sent;
    }

    /// <summary>The modifiers the user holds, by all that came from them.</summary>
    private HashSet<ushort> UserHolds()
    {
        var user = _playBackLeft > 0 ? CommitKeys.DownAfter(_downAfter, _held) : CommitKeys.DownAfter(_downAtFirst, _heldAgain.Concat(_held));
        user.ExceptWith(_releaseDue.Where(m => !_held.Any(k => k.Vk == m && k.Up))); // came already, and perhaps a press after it
        return user;
    }

    /// <summary>
    ///     Keys wait for the user to come back from another program. A Shift played back, its release among
    ///     them, would be down there: the = typed in it came out as +. It is pressed again when they go on.
    ///     Each thread, every 100 ms.
    /// </summary>
    public void LookAway()
    {
        if (_pressedByUs.Count == 0 || _world.Front != FrontWindow.Other)
            return;
        _pressedByUs.RemoveWhere(m => !_world.IsDown(m));
        if (IsIdle || _pressedByUs.Count == 0)
            return;
        var user = UserHolds();
        var ours = _pressedByUs.Where(m => !user.Contains(m)).ToList();
        if (ours.Count == 0)
            return;
        _world.Log($"FormulaBar: {ours.Count} modifier(s) played back let go for the other program");
        _letGoByUs.UnionWith(ours);
        LetGo(ours);
    }

    private void LetGo(List<ushort> ours)
    {
        _world.LetGo(ours.Select(m => new KeyStroke(m, true)).ToList());
        _pressedByUs.RemoveWhere(m => !_world.IsDown(m)); // down again, it's the user's; still down: at the next look
    }

    /// <summary>
    ///     Keys played back haven't come and aren't waiting on their thread, the one now running. While Excel is busy they
    ///     do wait, behind it (the overlay's too, behind a click), and are not lost.
    /// </summary>
    private bool PlayBackLost()
    {
        var age = _world.Now - _playedAt;
        // A busy Excel takes nothing, however long: they still wait behind the key it takes first. They can be
        // for Excel though the overlay sent them.
        return _playBackLeft > 0 && ((age > ForgottenMs && _world.Now - _world.ExcelRunsSince > ForgottenMs) || (age > LostMs && AreFreeSince(_playedAt + LostMs)));
    }

    /// <summary>Both threads have been without a waiting key or click at some time after this.</summary>
    private bool AreFreeSince(int then) => _world.ExcelFreeAt - then >= 0 && _world.OverlayFreeAt - then >= 0;

    private void Wait(int ms)
    {
        _releaseAsked = true;
        _mode = Mode.Holding;
        _world.LookAgainIn(ms);
    }

    /// <summary>What is kept, up to the first click; or that click's turn, when it is the first.</summary>
    private void PlayBack()
    {
        EndTurn();
        _enterComing = false;
        if (_comingLetters > 0)
            Lose(_comingLetters, "the play-back never came");
        _playBackLeft = 0;
        // Gone astray, it says nothing of what still waits for the other thread: first that one has to be free.
        if (_isAstray && _world.Front == FrontWindow.Ours && !IsInDialog && IsKeyboardAway())
            return;
        if (_heldAgain.Count > 0)
            PutInOrder();
        // All of the last play-back has come, and with it every key typed before: a release still not
        // here went to another program.
        foreach (var m in _releaseDue.Where(m => !_held.Any(k => k.Vk == m && k.Up)).ToList())
            _held.PutFirst(new KeyStroke(m, true));
        _releaseDue.Clear();

        if (_isAway && _world.Front == FrontWindow.Ours)
        {
            if (!_isBack)
            {
                _isBack = true;
                _since = _backAt = _world.Now;
            }

            if (_world.ExcelFreeAt - _backAt <= 0)
            {
                Wait(AwayLookMs); // a click that brought the window back comes first, when Excel gets to it: NoteClick
                return;
            }

            if (_home != 0 && !_isClicked && _world.Window != _home)
            {
                GiveUp(LeftWindow);
                return;
            }

            _isAway = _isBack = false;
            foreach (var m in CommitKeys.DownAfter(_downAtFirst, _heldAgain.Concat(_held)).Where(m => !_world.IsDown(m)))
                _held.Add(new KeyStroke(m, true), _world.OnExcelThread == _fromExcel);
        }

        var click = _clicks.Count > 0;
        var first = _held.TakeWhile(k => k != CommitKeys.Click).ToList();
        var held = _heldAgain.Concat(first).ToList();
        var down = CommitKeys.DownAfter(_downAtFirst, held);
        if (CommitKeys.Switching.Any(m => !_world.IsDown(m) && ((held.Count > 0 && down.Contains(m)) || (_world.IsKeyWaiting && _world.WasDown(m)))) && _upLooks++ < 10)
        {
            Wait(5); // played now, AltGr's letter would come without it
            return;
        }

        // How Windows has these says nothing of how they were for a key typed before the click.
        var unsure = _released.Concat(_letGoByUs).Concat(_held.Skip(first.Count).Select(k => k.Vk).Where(CommitKeys.IsModifier)).ToList();
        var keys = CommitKeys.PlayBack(_downAtFirst, held, _world.IsDown, unsure, _turned);
        // Taken by both threads in turn, Alt's or Win's press can have come after its release.
        foreach (var m in CommitKeys.Switching.Where(m => !_world.IsDown(m) && _world.WasDown(m) && !_downAtFirst.Contains(m)
                                                          && !keys.Where(k => k.Vk == m).Take(1).Any(k => k.Up)))
            keys.Insert(0, new KeyStroke(m, true));
        // Shift or Ctrl let go, and the program never heard: once, before the gate opens.
        if (held.Count == 0 && !click && !_evened && !_world.IsKeyWaiting)
        {
            _evened = true;
            keys.AddRange(CommitKeys.ShiftAndCtrl.Where(m => !_world.IsDown(m) && _world.WasDown(m) && keys.All(k => k.Vk != m))
                .Select(m => new KeyStroke(m, true)));
        }

        if (_isOrderLost)
            keys.AddRange(CommitKeys.DownAfter(_downAtFirst, held).Where(m => !_world.IsDown(m)).Select(m => new KeyStroke(m, true)));

        if (keys.Count > 0 && IsSwitching)
        {
            // Windows can think Alt or Win is down when it isn't (its release went to a locked screen).
            var now = _world.Now;
            _switchingSince ??= now;
            if (now - _switchingSince > ForgottenMs)
            {
                _world.Log("FormulaBar: Alt or Win down for 10 s: the keyboard is the user's again");
                GiveUp("Alt or Win down for 10 s");
                return;
            }

            Wait(SwitchLookMs); // look again once it's up, and see then who is in front
            return;
        }

        var front = _world.Front;
        var acts = keys.Count > 0 || click;
        // Another workbook of this Excel would take them: the user has gone there since.
        if ((_isMixed && front == FrontWindow.Ours && !_world.IsOverlayOpen) || (IsElsewhere && held.Any(k => !k.Up && IsLetter(k.Vk))))
        {
            if (!_isMixed && _homeLooks++ < 5)
            {
                Wait(SwitchLookMs); // only just on its way to the front, perhaps
                return;
            }

            _homeLooks = 0;
            Drop(LeftWindow);
            return;
        }

        _homeLooks = 0;
        if (acts && front == FrontWindow.None && _frontLooks++ < 10)
        {
            Wait(5);
            return;
        }

        _frontLooks = 0;
        if (acts && front != FrontWindow.Ours)
        {
            // Kept until the user is back. Given up, a formula would miss its middle: the keys after
            // these, its Enter too, can still be waiting for the overlay.
            _isClicked &= _isAway;
            _isAway = true;
            _isBack = false;
            _since = _world.Now; // not forgotten, however long the user stays away
            LookAway();
            Wait(AwayLookMs);
            return;
        }

        if (!acts || !IsInDialog)
        {
            _dialogSince = null;
        }
        else
        {
            // As Excel closes, the rest of a formula and its Enter would be the file's name, and Save.
            _dialogSince ??= _world.Now;
            if (_world.Now - _dialogSince < DialogMs)
                Wait(SwitchLookMs);
            else
                GiveUp("a dialog has the keyboard");
            return;
        }

        if (keys.Count == 0)
        {
            _letGoByUs.UnionWith(_released);
            Played(first.Count);
            _playBackLeft = 0;
            _releaseDue.Clear();
            if (click)
            {
                _downAtFirst = CommitKeys.DownAfter(_downAtFirst, held);
                StartTurn();
                return;
            }

            _letGoByUs.Clear();
            _mode = Mode.Open;
            return;
        }

        if (IsKeyboardAway())
            return;

        // As Windows has it now: what we send changes it.
        var downAfter = CommitKeys.DownAfter(_downAtFirst, held);
        downAfter.ExceptWith(CommitKeys.Switching.Where(m => !_world.IsDown(m)));
        var upNow = CommitKeys.Modifiers.Where(m => !_world.IsDown(m)).ToList();

        var sent = Math.Max(0, Send(keys));
        if (sent == 0)
        {
            // Windows refused (a locked desktop). Shift and Ctrl can change until the next try: nothing is settled yet.
            if (_refusals++ < RefusalsAllowed)
                Wait(SwitchLookMs);
            else
                GiveUp("Windows took no keys");
            return;
        }

        // A part only: the rest at once, before the user changes anything.
        sent += SendAll(keys.Skip(sent).ToList());

        _downAfter = downAfter;
        _releaseDue.UnionWith(downAfter.Where(m => !_released.Contains(m) && !_letGoByUs.Contains(m) && upNow.Contains(m)));
        _letGoByUs.UnionWith(_released); // for what is still kept
        _playedUp.Clear();
        foreach (var m in keys.Where(k => CommitKeys.IsModifier(k.Vk)).GroupBy(k => k.Vk))
            if (!m.Last().Up)
                _letGoByUs.Remove(m.Key);
            else if (upNow.Contains(m.Key))
                _playedUp.Add(m.Key);
            else
                _letGoByUs.Add(m.Key);
        _turned.ExceptWith(keys.Where(k => !k.Up).Select(k => k.Vk));
        Played(first.Count);
        _mode = Mode.PlayingBack;
        _playedAt = _world.Now;
        _sends++;
        _playedToExcel = _world.OnExcelThread;
        _isAstray = false;
        _passed = 0;
        _sent = keys.Take(sent).ToList();
        _coming.Clear();
        _coming.AddRange(keys.Take(sent).Select((k, i) => (i, k)));
        _wasOtherInFront = false;
        _enterComing = keys.Any(Enters);
        _comingLetters = keys.Take(sent).Count(k => !k.Up && IsLetter(k.Vk));
        _playBackLeft = sent;
        _world.LookAgainIn(SwitchLookMs);
        if (sent < keys.Count)
        {
            foreach (var k in keys.Skip(sent))
                _heldAgain.Add(k, onFirstThread: false);
            GiveUp("Windows took a part of the keys");
            return;
        }

        if (keys.Any(k => !k.Up && !CommitKeys.IsModifier(k.Vk)))
            _world.Log($"FormulaBar: {keys.Count(k => !k.Up)} key(s) typed meanwhile played back");
    }

    /// <summary>What was kept is on its way, or came to nothing: so many of <see cref="_held" />.</summary>
    private void Played(int count)
    {
        _switchingSince = null;
        _released.Clear();
        _heldAgain.Clear();
        _held.RemoveFirst(count);
        _toldPlayed = _told.Count;
        _releaseAsked = false;
        _refusals = 0;
        _upLooks = 0;
    }
}
