using System.Text;

using LambdaBoss.FormulaBar.Undo;

using Xunit;

namespace LambdaBoss.Tests;

/// <summary>
///     The key gate through thousands of random typings, on a small model of Windows, Excel and the
///     overlay: formulas typed on without a pause, both Shifts, Ctrl, Alt, Win, refused formulas,
///     other programs coming in front, Excel or the overlay busy, an overlay that doesn't open, Caps Lock,
///     AltGr, keys held down, keys Windows won't take, releases that never come. Each seed is one typing.
/// </summary>
public class KeyGateRandomTests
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

    private static void AllGoRight(bool gaps, bool books = false)
    {
        var faults = Enumerable.Range(1, 6000).Select(seed => (seed, fault: new Typing(seed, gaps: gaps, books: books).Run())).Where(r => r.fault is not null).ToList();

        Assert.True(faults.Count == 0, $"{faults.Count} of 6000 typings went wrong, first:\n"
                                       + string.Join("\n", faults.Take(5).Select(f => $"seed {f.seed}: {f.fault}")));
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
            foreach (var k in world.Sent.ToList())
                gate.Takes(k, ours: true);
            if (world.KeptFor == 0)
                gate.LookAgain();
        }

        Assert.True(world.KeptFor == 1, "the Enter was kept");
        world.Now += 500;
        gate.LookForPause();
        Assert.True(gate.IgnoresKeys, "the next Enter enters");
    }

    /// <summary>Nothing happens in it, and no key waits.</summary>
    private sealed class StillWorld : IKeyWorld
    {
        public int KeptFor { get; private set; }
        public bool IsEntryOpen => true;
        public int Now { get; set; } = 1000;
        public bool OnExcelThread => true;
        public FrontWindow Front => FrontWindow.Ours;
        public int ExcelRunsSince => 0;
        public bool IsKeyWaiting => false;
        public long Window => 1;
        public bool IsSettled => true;
        public int ExcelFreeAt => Now;
        public int OverlayFreeAt => Now;
        public bool IsDown(ushort vk) => false;
        public bool ShiftWasDown { get; set; }
        public IReadOnlyList<KeyStroke> Sent { get; private set; } = Array.Empty<KeyStroke>();
        public bool WasDown(ushort vk) => ShiftWasDown && vk == CommitKeys.VkLShift;

        public int Send(IReadOnlyList<KeyStroke> keys, bool playBack)
        {
            Sent = keys.ToList();
            return keys.Count;
        }

        public void LookAgainIn(int ms) { }
        public void Dropped(IReadOnlyList<KeyStroke> keys, string why) { }
        public void Lost(int keys, bool afterEnter) { }
        public void Kept(int missing, int typedOn, bool again) => (KeptFor, ShiftWasDown) = (missing, false);
        public void Log(string message) { }
    }

    /// <summary>One typing. The user's keys go to the window in front; two threads take them, in turns.</summary>
    internal sealed class Typing : IKeyWorld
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
            PlayBack
        }

        private readonly record struct Event(ushort Vk, bool Up, From From, int Number, bool Caps, bool Alt, HashSet<ushort>? Sync = null);

        /// <summary>A key as typed, or as it arrived.</summary>
        private readonly record struct Typed(ushort Vk, bool Shift, bool Ctrl, bool Alt, bool Caps);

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
        private readonly Queue<Action> _posts = new();
        private readonly Queue<Action> _background = new();
        private readonly List<Typed> _arrived = new();
        private readonly List<ushort> _dropped = new();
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
        public Typing(int seed, bool swallows = false, bool gaps = false, bool books = false)
        {
            _books = books;
            _gaps = gaps;
            _swallows = swallows;
            _random = new Random(seed);
            _usesAltGr = _random.Next(3) == 0 && !gaps;
            _gate = new GateKeeper(this);
            Write();
        }

        // ------------------------------------------------------------ IKeyWorld

        public int Now { get; private set; } = 1000;
        public bool OnExcelThread => _running == Who.Excel;
        public FrontWindow Front => _front == Who.Other ? FrontWindow.Other : Now < _noFrontUntil ? FrontWindow.None : FrontWindow.Ours;
        public int ExcelRunsSince => Now - _excelRan > 1000 ? Now : _excelBack;
        public bool IsKeyWaiting => _queues[_running].Count > 0;
        public bool IsDown(ushort vk) => _down.Contains(vk);
        public bool WasDown(ushort vk) => _state.Contains(vk);

        public int Send(IReadOnlyList<KeyStroke> keys, bool playBack)
        {
            Note($"{(playBack ? "play" : "batch")}[{string.Join(" ", keys.Select(Show))}]");
            var sent = playBack && _random.Next(100) == 0 ? _random.Next(keys.Count) : keys.Count;
            if (sent < keys.Count)
                Note($"Windows took {sent}");
            // What the user does between our look at the keyboard and the send comes before these keys.
            if (_gaps && _random.Next(8) == 0)
                for (var n = _random.Next(1, 4); n > 0 && _script.Count > 0; n--)
                    _script.Dequeue().Do();
            // Windows has no "send if still in front": in that moment the other program gets them.
            if (playBack && _front == Who.Other)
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
            foreach (var k in keys.Take(sent))
            {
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

        public void LookAgainIn(int ms) => _looksDue.Add((Now + ms, _running));

        public void Dropped(IReadOnlyList<KeyStroke> keys, string why)
        {
            Note($"dropped {keys.Count} ({why})");
            _dropped.AddRange(keys.Select(k => k.Vk));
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
            if (!(why == "refused" && _refusing) && !(_clicked && why == "another cell was clicked first") && !(why == "another program is in front" && (_front == Who.Other || _loose > 0))
                && !(why is "the play-back never came" or "another program got them" && _wentElsewhere) && !(why == "another window came in front" && _switchedBook) && !_lostAlt)
                _wrongDrop ??= $"{keys.Count} key(s): {why}";
            else if (why == "refused" && !_wentElsewhere && _arrived.Count + _dropped.Count - keys.Count is var at && _loose <= at
                     && keys.Where((k, i) => at + i >= _typed.Count || _typed[at + i].Vk != k.Vk).Any())
                _wrongDrop ??= "other keys than those typed since the refused Enter";
        }

        public void Log(string message) => Note(message);

        public long Window => _book;
        public bool IsSettled => !_opening && !_committing;
        public bool IsEntryOpen => _excelEdits || _opening || _editing;
        public int ExcelFreeAt { get; private set; }
        public int OverlayFreeAt { get; private set; }

        public void Lost(int keys, bool afterEnter)
        {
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
        private readonly HashSet<int> _accounted = new();
        private readonly List<int> _elsewhere = new();

        /// <summary>The last key typed that is lost, or that was typed when Excel refused; -1: none.</summary>
        private int _lost = -1;
        private bool _typedOn;
        private bool _clicked;
        private bool _clickWaits;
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

        private void NoteArrival(ushort vk)
        {
            if (Find(vk) is not (>= 0 and var i))
                return;
            _accounted.Add(i);
            // One Enter is like another, and = too: see CheckEntry.
            if (vk is not (Enter or Esc or Equal) && _lost >= 0 && i > _lost && !PausedBetween(_lost, i))
                _hole ??= $"{Name(vk)} came, typed on after a key that was lost";
        }

        private void CheckEntry()
        {
            // Told of it, and then a pause: this Enter is meant.
            if ((_isRefused && PausedBetween(_lost, _typed.Count - 1)) || (_keptAt >= 0 && PausedBetween(_keptAt, _typed.Count - 1)))
                return;
            // One of the formulas typed has just these letters.
            var letters = new List<ushort>();
            foreach (var t in _typed)
                if (t.Vk is Enter or Esc)
                {
                    if (letters.SequenceEqual(_entry))
                        return;
                    letters.Clear();
                }
                else if (t.Vk != Equal)
                    letters.Add(t.Vk);
            _hole ??= $"entered with only {(_entry.Count == 0 ? "=" : string.Join("", _entry.Select(v => (char)v)))}";
        }

        // ------------------------------------------------------------ the user

        private int Gap() => _random.Next(10) switch { < 5 => _random.Next(3), < 9 => _random.Next(25), _ => _random.Next(200) };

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
                _typedAt.Add(Now);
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
                    switch (_random.Next(45))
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
                        default:
                            _script.Enqueue((0, () => _busyUntil = Now + _random.Next(20) switch { 0 when !_gaps => 11000, < 4 => 2500, _ => _random.Next(300) }));
                            break;
                    }

                switch (_random.Next(12))
                {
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

        private void AltTab()
        {
            Press(LAlt);
            _script.Enqueue((Gap(), () =>
            {
                // Windows takes the Tab itself.
                _front = _front == Who.Other ? _ours : Who.Other;
                _noFrontUntil = Now + _random.Next(15);
                _wasAway |= _front == Who.Other;
                if (_gaps && _front == Who.Other)
                    _state.Remove(LAlt); // our keys still waiting have it only in their own message
                if (_front == Who.Other && !_gate.IsIdle)
                    _loose = _typed.Count;
                Note(_front == Who.Other ? "another program in front" : "back in front");
                if (_front != Who.Other && _random.Next(4) == 0)
                {
                    Note("by a click");
                    _clicked = true;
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

        /// <summary>The running thread takes its next key: the gate's hook, then the program.</summary>
        private void Take()
        {
            var queue = _queues[_running];
            // Excel asks for a message of the kind it saw first, press or release. If the gate swallows that
            // one, the same call goes on to the next of its kind.
            var e = _running == Who.Excel && _kind is { } up ? queue.First(x => x.Up == up) : queue.Peek();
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
                if (_books && _book == 1 && _front != Who.Other && !e.Up && _random.Next(8) == 0)
                {
                    (_book, _bookBackAt, _switchedBook) = (2, Now + _random.Next(600), true);
                    Note("another workbook in front");
                }

                if (_gate.TakesBatchKey(key, e.Alt))
                {
                    Note($"  Excel isn't given {Show(key)}");
                    return;
                }

                if (_book != 1 && !e.Up && !CommitKeys.IsModifier(e.Vk))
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
            else if (!_gate.IgnoresKeys && _gate.Takes(key, e.From == From.PlayBack, e.Alt))
            {
                Note($"  {_running} kept {Show(key)}");
                if (_swallows && _running == Who.Excel && _queues[Who.Excel].Any(x => x.Up == e.Up))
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

            bool Is(ICollection<ushort> view, ushort a, ushort b) => view.Contains(a) || view.Contains(b);
            var typed = new Typed(e.Vk, Is(_state, LShift, RShift), Is(_state, LCtrl, RCtrl), _state.Contains(AltGr), _capsTaken);
            Note($"  {_running} got {Show(typed)}");
            if (e.From == From.PlayBack && (_state.Contains(LAlt) || (e.Alt && !_usesAltGr)) && !_lostAlt)
                _wrongKeys ??= Show(typed) + " was played back with Alt down";
            if (_arrived.Count + _dropped.Count >= _loose && (Is(_seen, LShift, RShift) != typed.Shift || Is(_seen, LCtrl, RCtrl) != typed.Ctrl))
                _unheard ??= $"{Show(typed)} came while the program had not heard of Shift or Ctrl changing";
            _arrived.Add(typed);
            NoteArrival(e.Vk);
            if (_editing && _running != _expected && _arrived.Count > _loose && !_awayInCommit)
                _onSheet ??= Show(typed) + $" came to {_running}, its formula is in {_expected}, and";
            Act(typed);
        }

        private readonly bool _books;

        /// <summary>The workbook in front; the formulas are all in 1, and the user is back there before typing on.</summary>
        private int _book = 1;
        private int _bookBackAt;
        private bool _switchedBook;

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
                _leaveNext = true;
                _gate.PutBack(Equal);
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
                    _committing = true;
                    _gate.Hold();
                    _macros.Enqueue(Commit);
                }
                else if (key.Vk == Esc)
                {
                    _gate.Hold();
                    _editing = false;
                    Focus(Who.Excel);
                    _macros.Enqueue(ReleaseToExcel);
                }
            }
            else if (_running == Who.Excel && !_editing && _excelEdits)
            {
                if (key.Vk is Enter or Esc)
                    _excelEdits = false;
            }
            else if (_running == Who.Excel && !_editing && key is { Vk: Equal, Shift: false, Ctrl: false })
            {
                if (_leaveNext || _random.Next(10) == 0)
                {
                    _leaveNext = false;
                    _excelEdits = true; // the overlay doesn't take it: Excel's own edit
                    NewEntry();
                    _expected = Who.Excel;
                    return;
                }

                _gate.Hold();
                _opening = true;
                if (_random.Next(8) == 0)
                    _overlayBusyUntil = Now + _random.Next(1500);
                var opens = _random.Next(12) != 0;
                var fails = _random.Next(25) == 0; // after it took the keyboard
                var opening = new Opening(() => Now);
                _expected = Who.Overlay;
                _arrived.RemoveAt(_arrived.Count - 1); // counted once it's in one of the two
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
                    Focus(Who.Excel);
                    if (!opening.TookKeyboard)
                    {
                        ToExcel(release);
                        return;
                    }

                    var taken = false;
                    _background.Enqueue(() => taken = true);
                    _release = (() => taken && (!IsKeyWaiting || _looks >= 50), ToExcel, _gate.HoldNumber, null);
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
                                _editing = true;
                                _committing = false;
                                NewEntry();
                                return;
                            }

                            opening.Fail();
                        });
                    });

                    void Stuck()
                    {
                        if (_random.Next(40) == 0)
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
            if (Front != FrontWindow.Ours || _book != 1 || CommitKeys.Switching.Any(IsDown))
                return false;
            return _gate.SendBatch(keys(modifiers.Concat(_gate.UpsHeldBack()).Concat(new[] { Enter }.Where(IsDown)).Distinct().ToList()), modifiers);
        }

        private void Commit()
        {
            Focus(Who.Excel);
            _done.Clear();
            if (!Batch(CommitKeys.OpenEdit))
            {
                Written(); // directly
                return;
            }

            var filled = false;
            var looks = 0;
            var refuse = _random.Next(6) == 0;
            var away = false;
            var switching = -1;
            _watch = () =>
            {
                if ((Front == FrontWindow.Other || _book != 1 || _gate.IsBatchElsewhere) && !away)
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

                if (!filled)
                {
                    _gate.HoldOn();
                    filled = Batch(m => CommitKeys.Fill(m, CommitKeys.Content.Paste, FinishKey.Enter));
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
            _release = (() => taken, _ => BackToOverlay(), 0, null);
            _looks = 0;
        }

        private void BackToOverlay()
        {
            _gate.Hold();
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
            _posts.Enqueue(() => _editing = _committing = false);
            ReleaseToExcel();
        }

        private void ReleaseToExcel()
        {
            var taken = false;
            _background.Enqueue(() => taken = true);
            _release = (() => taken, release => release(), _gate.HoldNumber, null);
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
            Now += _random.Next(3);
            if (_book != 1 && Now >= _bookBackAt)
                _book = 1;
            if (_script.Count > 0 && _book == 1 && Now >= _nextKeyAt && _random.Next(2) == 0)
            {
                _script.Dequeue().Do();
                if (_script.Count > 0)
                    _nextKeyAt = Now + _script.Peek().Gap;
                return;
            }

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

            if (_queues[_running].Count == 0)
            {
                if (_running == Who.Excel)
                    ExcelFreeAt = Now;
                else
                    OverlayFreeAt = Now;
                _gate.LookForPause();
            }

            if (_queues[_running].Count == 0 && _looksDue.FindIndex(l => l.Who == _running && Now >= l.At) is var due and >= 0)
            {
                _looksDue.RemoveAt(due);
                _gate.LookAgain();
                return;
            }

            var posts = _running == Who.Excel ? _macros : _posts;
            if (posts.Count > 0)
                posts.Dequeue()();
            else if (_queues[_running].Count > 0)
                Take();
            else if (_running == Who.Excel)
                ExcelTimers();
            else if (_background.Count > 0)
                _background.Dequeue()();
        }

        private void Settle()
        {
            for (var i = 0; i < (_lostAlt ? 30000 : 2000); i++)
            {
                Step();
                if (Now < _busyUntil || Now < _overlayBusyUntil || _posts.Count > 0 || _begun is not null)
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

        private string? Check()
        {
            foreach (var (view, name) in new[] { (_down, "Windows"), (_state, "the thread"), (_seen, "the program") })
                if (view.Where(CommitKeys.IsModifier).ToList() is { Count: > 0 } stuck)
                    return $"STUCK for {name}: {string.Join(" ", stuck.Select(m => Show(new KeyStroke(m, false))))}";
            if (_hole is not null)
                return "HOLE: " + _hole;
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
