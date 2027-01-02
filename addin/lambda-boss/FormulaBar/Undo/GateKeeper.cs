namespace LambdaBoss.FormulaBar.Undo;

/// <summary>Who has the window in front.</summary>
internal enum FrontWindow
{
    /// <summary>None, for a moment, between two windows.</summary>
    None,
    Ours,
    Other
}

/// <summary>What the key gate needs to know of Windows, and can ask of it.</summary>
internal interface IKeyWorld
{
    int Now { get; }

    /// <summary>The thread now running is Excel's, not the overlay's.</summary>
    bool OnExcelThread { get; }

    FrontWindow Front { get; }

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

    /// <summary>Calls <see cref="GateKeeper.LookAgain" /> after so long, on the thread now running.</summary>
    void LookAgainIn(int ms);

    /// <summary>These keys of the user's are given up.</summary>
    void Dropped(IReadOnlyList<KeyStroke> keys, string why);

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
    private const int RefusalsAllowed = 10;
    private const string PlayBackNeverCame = "the play-back never came";

    private enum Mode
    {
        Open,
        Holding,
        PlayingBack
    }

    private readonly IKeyWorld _world;
    private readonly HeldKeys _held = new();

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
    private int _batchLeft;
    private int _playBackLeft;
    private int _playedAt;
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
    private readonly List<Action<int>> _clicks = new();

    /// <summary>The click whose turn it is, and the keys after it wait for; 0: none.</summary>
    private int _turn;
    private int _turns;
    private Action<int>? _turnOf;
    private int _turnHold;

    /// <summary>It was told to go ahead: if the gate gives up now, that click isn't among what is lost.</summary>
    private bool _turnGoes;

    /// <summary>Another hold began during this turn, and its release has come.</summary>
    private bool _releasedInTurn;

    public GateKeeper(IKeyWorld world) => _world = world;

    /// <summary>Counts the holds: a release meant for one before this mustn't end it.</summary>
    public int HoldNumber { get; private set; }

    /// <summary>Nothing is kept or on its way. Any thread.</summary>
    public bool IsIdle => _mode == Mode.Open;

    /// <summary>A key needs no look at all. Any thread.</summary>
    public bool IgnoresKeys => IsIdle && _upsUnheard.Count == 0;

    /// <summary>The batch's keys have all reached Excel.</summary>
    public bool BatchDelivered => Volatile.Read(ref _batchLeft) <= 0;

    /// <summary>Keys played back are still on their way.</summary>
    public bool IsPlayBackComing => _playBackLeft > 0 && !PlayBackLost();

    private bool IsSwitching => CommitKeys.Switching.Any(_world.IsDown);

    /// <summary>Keeps every key from now on. On the thread that is giving the keyboard away.</summary>
    public void Hold()
    {
        _fromExcel = _world.OnExcelThread;
        HoldNumber++;
        _releasedInTurn = false;
        _heldAgain.HandOver();
        _held.HandOver();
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
        _heldAgain.HandOver();
        _held.HandOver();
    }

    /// <summary>The key that began this hold is to be played back too, before all others.</summary>
    public void PutBack(ushort vk)
    {
        if (_mode != Mode.Holding)
            return;
        _heldAgain.PutFirst(new KeyStroke(vk, true));
        _heldAgain.PutFirst(new KeyStroke(vk, false));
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
            _upLooks = 0;
        }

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
        if (dropWhy is not null)
            Drop(dropWhy);
        else if (_turn != 0)
            _releasedInTurn = true;
        else
            PlayBack();
    }

    /// <summary>
    ///     A click on the sheet. Every key typed before it has left Windows' queue by now: it is kept here,
    ///     or its thread is at work on it. So its turn comes after the kept ones, and it starts by waiting
    ///     for that thread.
    /// </summary>
    /// <param name="turn">See <see cref="KeyGate.KeepClick" />.</param>
    /// <param name="committing">The keyboard is on its way to Excel, though nothing was kept any more.</param>
    public void KeepClick(Action<int> turn, bool committing)
    {
        if (_playBackLeft == 0)
            Rescue();
        var open = _mode == Mode.Open;
        if (open)
        {
            _fromExcel = !committing;
            HoldOn(); // no new number: a release still to come is then not too old to count
        }

        _held.Add(CommitKeys.Click, onFirstThread: false);
        _held.HandOver();
        _clicks.Add(turn);
        if (open)
            PlayBack();
    }

    /// <summary>
    ///     After a click, asked on the overlay's thread, which the click's own can't speak for: when the
    ///     keys played back before it are lost, it still gets its turn. True: too early to tell, ask again.
    /// </summary>
    public bool LookForLost()
    {
        if (_mode != Mode.PlayingBack || _clicks.Count == 0)
            return false;
        if (!PlayBackLost())
            return true;
        var last = _held.Count > 0 && _held[_held.Count - 1] == CommitKeys.Click ? _clicks[_clicks.Count - 1] : null;
        if (last is not null)
        {
            _held.RemoveLast();
            _clicks.RemoveAt(_clicks.Count - 1);
        }

        GiveUp(PlayBackNeverCame);
        if (last is not null)
            KeepClick(last, committing: false);
        return false;
    }

    public void EndTurn(int turn, bool done)
    {
        if (_turn != turn || turn == 0)
            return;
        var wait = HoldNumber != _turnHold && !_releasedInTurn;
        EndTurn();
        if (!done)
            Drop("after a click that couldn't be done");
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
            _turnGoes = true;
            return false;
        }

        _held.PutFirst(CommitKeys.Click);
        _clicks.Insert(0, _turnOf!);
        EndTurn();
        return true;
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
        _turnOf(_turn);
    }

    /// <summary>A release that had to wait looks again.</summary>
    public void LookAgain()
    {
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
        Volatile.Write(ref _batchLeft, keys.Count);
        return _world.Send(keys, playBack: false) == keys.Count;
    }

    /// <summary>A key of a batch reached Excel. Any thread.</summary>
    public void NoteBatchKey() => Interlocked.Decrement(ref _batchLeft);

    /// <summary>Modifiers let go while the gate held: Excel has to hear of it before the next key.</summary>
    public List<ushort> UpsHeldBack() => CommitKeys.UpsHeldBack(_heldAgain.Concat(_held));

    /// <summary>A key, not of a batch, reached this thread. True: the gate keeps it.</summary>
    /// <param name="key">Which.</param>
    /// <param name="ours">It was played back.</param>
    public bool Takes(KeyStroke key, bool ours)
    {
        if (_mode == Mode.Open)
        {
            _upsUnheard.Remove(key.Vk);
            return false;
        }

        if (!ours)
            Rescue();
        if (_mode == Mode.Holding || (_mode == Mode.PlayingBack && !ours))
        {
            (ours ? _heldAgain : _held).Add(key, _world.OnExcelThread == _fromExcel);
            if (!key.Up && CommitKeys.IsLock(key.Vk) && !_turned.Remove(key.Vk))
                _turned.Add(key.Vk);
            if (ours)
                _playBackLeft--; // the last one: the timer plays them back
            else if (_mode == Mode.PlayingBack && !key.Up && CommitKeys.IsLock(key.Vk))
                Wait(5); // typed before the play-back was sent, and now the wrong way round for it: play that again
            return true;
        }

        if (_mode == Mode.PlayingBack)
        {
            _downAtFirst = CommitKeys.DownAfter(_downAtFirst, new[] { key });
            if (--_playBackLeft <= 0)
                PlayBack(); // what was typed during the play-back; none: the gate opens
        }

        return false;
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
            GiveUp(PlayBackNeverCame);
        }
    }

    /// <summary>Something went wrong: the keyboard is the user's.</summary>
    public void Fail() => _mode = Mode.Open;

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
        Report(why);
        EndTurn();
        _clicks.Clear();
        _heldAgain.RemoveLetters();
        _held.RemoveLetters();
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
        Report(why);
        var kept = _heldAgain.Concat(_held).ToList();
        var user = _playBackLeft > 0 ? CommitKeys.DownAfter(_downAfter, _held) : CommitKeys.DownAfter(_downAtFirst, kept);
        user.ExceptWith(_releaseDue);
        var ours = _world.Front == FrontWindow.Ours;
        var up = CommitKeys.Modifiers.Where(m => !user.Contains(m)
                                                 && (_releaseDue.Contains(m) || ((ours || _world.IsDown(m)) && kept.Any(k => k.Vk == m)) || (_playBackLeft > 0 && _world.IsDown(m))))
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
        _switchingSince = null;
        _playBackLeft = 0;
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
            sent += Math.Max(0, _world.Send(keys.Skip(sent).ToList(), playBack: true));
        return sent;
    }

    private void Report(string why)
    {
        var letters = _heldAgain.Concat(_held).Where(k => !k.Up && !CommitKeys.IsModifier(k.Vk) && !CommitKeys.IsLock(k.Vk)).ToList();
        if (_turn != 0 && !_turnGoes)
            letters.Insert(0, CommitKeys.Click);
        if (letters.Count > 0)
            _world.Dropped(letters, why);
    }

    /// <summary>
    ///     Keys played back haven't come and aren't waiting on this thread. While Excel is busy they
    ///     do wait, behind it (the overlay's too, behind a click), and are not lost.
    /// </summary>
    private bool PlayBackLost()
    {
        var age = _world.Now - _playedAt;
        return _playBackLeft > 0 && ((age > ForgottenMs && _world.Now - _world.ExcelRunsSince > ForgottenMs) || (age > LostMs && !_world.IsKeyWaiting));
    }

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
        // All of the last play-back has come, and with it every key typed before: a release still not
        // here went to another program.
        foreach (var m in _releaseDue.Where(m => !_held.Any(k => k.Vk == m && k.Up)).ToList())
            _held.PutFirst(new KeyStroke(m, true));
        _releaseDue.Clear();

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
        if (acts && front == FrontWindow.None && _frontLooks++ < 10)
        {
            Wait(5);
            return;
        }

        _frontLooks = 0;
        if (acts && front != FrontWindow.Ours)
        {
            GiveUp("another program is in front");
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

        // As Windows has it now: what we send changes it.
        var downAfter = CommitKeys.DownAfter(_downAtFirst, held);
        downAfter.ExceptWith(CommitKeys.Switching.Where(m => !_world.IsDown(m)));
        var upNow = CommitKeys.Modifiers.Where(m => !_world.IsDown(m)).ToList();

        var sent = Math.Max(0, _world.Send(keys, playBack: true));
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
        foreach (var m in keys.Where(k => CommitKeys.IsModifier(k.Vk)).GroupBy(k => k.Vk))
            if (!m.Last().Up)
                _letGoByUs.Remove(m.Key);
            else if (!upNow.Contains(m.Key))
                _letGoByUs.Add(m.Key);
        _turned.ExceptWith(keys.Where(k => !k.Up).Select(k => k.Vk));
        Played(first.Count);
        _mode = Mode.PlayingBack;
        _playedAt = _world.Now;
        _playBackLeft = sent;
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
        _releaseAsked = false;
        _refusals = 0;
        _upLooks = 0;
    }
}
