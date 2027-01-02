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

    /// <summary>When a release began to wait for Alt or Win to come up; null: none is waiting.</summary>
    private int? _switchingSince;

    /// <summary>The keyboard is going from Excel to the overlay, not back.</summary>
    private bool _fromExcel;

    public GateKeeper(IKeyWorld world) => _world = world;

    /// <summary>Counts the holds: a release meant for one before this mustn't end it.</summary>
    public int HoldNumber { get; private set; }

    /// <summary>Nothing is kept or on its way: a key needs no look. Any thread.</summary>
    public bool IsIdle => _mode == Mode.Open;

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
        _heldAgain.HandOver();
        _held.HandOver();
        HoldOn();
    }

    /// <summary>Goes on keeping keys, for as long again.</summary>
    public void HoldOn()
    {
        if (_mode == Mode.Open)
            _downAtFirst = new HashSet<ushort>(CommitKeys.Modifiers.Where(_world.WasDown));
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
        if (dropWhy is null)
            PlayBack();
        else
            Drop(dropWhy);
    }

    /// <summary>A release that had to wait looks again.</summary>
    public void LookAgain()
    {
        if (_mode != Mode.Holding)
            return;
        if (_dropWhy is { } why)
            Drop(why);
        else if (_releaseAsked && !IsPlayBackComing)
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
            return false;
        if (_mode == Mode.Holding && !IsPlayBackComing && _world.Now - _since > ForgottenMs
            && _world.Now - _world.ExcelRunsSince > ForgottenMs)
        {
            _world.Log("FormulaBar: keys held for 10 s: letting them go");
            if (IsSwitching)
                GiveUp("held for 10 s");
            else
                PlayBack();
        }

        if (!ours && PlayBackLost() && (_mode == Mode.PlayingBack || _releaseAsked))
        {
            _world.Log($"FormulaBar: {_playBackLeft} key(s) played back never came: the keyboard is the user's again");
            GiveUp("the play-back never came");
        }

        if (_mode == Mode.Holding || (_mode == Mode.PlayingBack && !ours))
        {
            (ours ? _heldAgain : _held).Add(key, _world.OnExcelThread == _fromExcel);
            if (ours)
                _playBackLeft--; // the last one: the timer plays them back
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
        _mode = Mode.Open;
        _releaseAsked = false;
        _dropWhy = null;
        _switchingSince = null;
        _playBackLeft = 0;
        _heldAgain.Clear();
        _held.Clear();
        _released.Clear();
        _releaseDue.Clear();
        _letGoByUs.Clear();
        if (up.Count > 0)
            _world.Send(up, playBack: true);
    }

    private void Report(string why)
    {
        var letters = _heldAgain.Concat(_held).Where(k => !k.Up && !CommitKeys.IsModifier(k.Vk)).ToList();
        if (letters.Count > 0)
            _world.Dropped(letters, why);
    }

    /// <summary>
    ///     Keys played back haven't come and aren't waiting on this thread. While Excel is busy they
    ///     do wait, behind it, and are not lost.
    /// </summary>
    private bool PlayBackLost()
    {
        var age = _world.Now - _playedAt;
        return _playBackLeft > 0 && (age > ForgottenMs || (age > LostMs && !_world.IsKeyWaiting));
    }

    private void Wait(int ms)
    {
        _releaseAsked = true;
        _mode = Mode.Holding;
        _world.LookAgainIn(ms);
    }

    private void PlayBack()
    {
        // All of the last play-back has come, and with it every key typed before: a release still not
        // here went to another program.
        foreach (var m in _releaseDue.Where(m => !_held.Any(k => k.Vk == m && k.Up)).ToList())
            _held.PutFirst(new KeyStroke(m, true));
        _releaseDue.Clear();

        var held = _heldAgain.Concat(_held).ToList();
        var keys = CommitKeys.PlayBack(_downAtFirst, held, _world.IsDown, _released);
        // Taken by both threads in turn, Alt's or Win's press can have come after its release.
        foreach (var m in CommitKeys.Switching.Where(m => !_world.IsDown(m) && _world.WasDown(m) && keys.All(k => k.Vk != m)))
            keys.Insert(0, new KeyStroke(m, true));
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
        if (keys.Count > 0 && front == FrontWindow.None && _frontLooks++ < 10)
        {
            Wait(5);
            return;
        }

        _frontLooks = 0;
        if (keys.Count > 0 && front != FrontWindow.Ours)
        {
            GiveUp("another program is in front");
            return;
        }

        _downAfter = CommitKeys.DownAfter(_downAtFirst, held);
        _downAfter.ExceptWith(CommitKeys.Switching.Where(m => !_world.IsDown(m)));
        _releaseDue.UnionWith(_downAfter.Where(m => !_released.Contains(m) && !_letGoByUs.Contains(m) && !_world.IsDown(m)));
        foreach (var m in keys.Where(k => CommitKeys.IsModifier(k.Vk)).GroupBy(k => k.Vk))
            if (!m.Last().Up)
                _letGoByUs.Remove(m.Key);
            else if (_world.IsDown(m.Key))
                _letGoByUs.Add(m.Key);
        _switchingSince = null;
        _released.Clear();
        _heldAgain.Clear();
        _held.Clear();
        _releaseAsked = false;
        _playBackLeft = 0;
        if (keys.Count == 0)
        {
            _releaseDue.Clear();
            _letGoByUs.Clear();
            _mode = Mode.Open;
            return;
        }

        _mode = Mode.PlayingBack;
        _playedAt = _world.Now;
        _playBackLeft = keys.Count;
        if (_world.Send(keys, playBack: true) != keys.Count)
        {
            _mode = Mode.Open; // Windows refused (a locked desktop): don't wait for them
            _playBackLeft = 0;
            _releaseDue.Clear();
        }
        else if (keys.Any(k => !k.Up && !CommitKeys.IsModifier(k.Vk)))
            _world.Log($"FormulaBar: {keys.Count(k => !k.Up)} key(s) typed meanwhile played back");
    }
}
