using System.Text;

using LambdaBoss.FormulaBar.Undo;

using Xunit;

namespace LambdaBoss.Tests;

/// <summary>
///     The key gate through thousands of random typings, on a small model of Windows, Excel and the
///     overlay: formulas typed on without a pause, both Shifts, Ctrl, Alt, Win, refused formulas,
///     other programs coming in front, Excel or the overlay busy, an overlay that doesn't open, Caps Lock,
///     AltGr, keys held down, keys Windows won't take, releases that never come, clicks on the sheet. Each
///     seed is one typing.
/// </summary>
public class KeyGateRandomTests
{
    [Fact]
    public void EveryKeyArrivesOnceInOrder_AndNoModifierStaysDown() => AllRight(pressesPass: false);

    /// <summary>
    ///     A known fault, seen in Excel at 5 to 12 ms a key. Excel takes all waiting presses before the
    ///     releases between them, and a letter typed after Shift came up gets Shift. About one typing in
    ///     six goes wrong here.
    /// </summary>
    [Fact(Skip = "Known fault: needs the order the keys were typed in (the next pull request on #543)")]
    public void EveryKeyArrivesInOrder_WhenPressesPassReleases() => AllRight(pressesPass: true);

    [Fact]
    public void AClickAfterALostPlayBack_StillGetsItsTurn()
    {
        var world = new StillWorld();
        var gate = new GateKeeper(world);
        gate.Hold();
        gate.Takes(new KeyStroke(0x41, false), ours: false);
        gate.Release(gate.HoldNumber);
        world.Now += 3000; // the A went to another window
        var turns = 0;
        gate.KeepClick(_ => turns++, committing: false);
        gate.LookForLost();
        Assert.Equal(1, turns);
    }

    /// <summary>Nothing happens in it but time.</summary>
    private sealed class StillWorld : IKeyWorld
    {
        public int Now { get; set; } = 1000;
        public bool OnExcelThread => true;
        public FrontWindow Front => FrontWindow.Ours;
        public int ExcelRunsSince => 0;
        public bool IsKeyWaiting => false;
        public bool IsDown(ushort vk) => false;
        public bool WasDown(ushort vk) => false;
        public int Send(IReadOnlyList<KeyStroke> keys, bool playBack) => keys.Count;
        public void LookAgainIn(int ms) { }
        public void Dropped(IReadOnlyList<KeyStroke> keys, string why) { }
        public void Log(string message) { }
    }

    private static void AllRight(bool pressesPass)
    {
        var faults = Enumerable.Range(1, 6000).Select(seed => (seed, fault: new Typing(seed, pressesPass).Run())).Where(r => r.fault is not null).ToList();

        Assert.True(faults.Count == 0, $"{faults.Count} of 6000 typings went wrong, first:\n"
                                       + string.Join("\n", faults.Take(5).Select(f => $"seed {f.seed}: {f.fault}")));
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
            PlayBack
        }

        private readonly record struct Event(ushort Vk, bool Up, From From, int Number, bool Caps, HashSet<ushort>? Sync = null, bool Enters = false)
        {
            public bool IsClick => Vk == Click.Vk;
        }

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
        private readonly bool _pressesPass;
        private bool _pressesOnly;
        private int _newest;
        private Who _running = Who.Excel;
        private int _lookAt = -1;
        private Who _looker;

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

        /// <param name="pressesPass">Excel now and then takes all waiting presses before the releases between them.</param>
        public Typing(int seed, bool pressesPass = false)
        {
            _pressesPass = pressesPass;
            _random = new Random(seed);
            _usesAltGr = _random.Next(3) == 0;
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
            foreach (var k in keys.Take(sent))
            {
                // With a right Alt Windows presses, and lets go, a left Ctrl of its own (AltGr).
                if (k.Vk == AltGr)
                    Inject(LCtrl, k.Up, From.User);
                Inject(k.Vk, k.Up, playBack ? From.PlayBack : From.Batch);
            }

            return sent;
        }

        public void LookAgainIn(int ms) => (_lookAt, _looker) = (Now + ms, _running);

        public void Dropped(IReadOnlyList<KeyStroke> keys, string why)
        {
            Note($"dropped {keys.Count} ({why})");
            _dropped.AddRange(keys.Select(k => k.Vk));
            // Only after a refusal, or with another program in front, or Alt's release lost. And what goes is
            // all that was typed since, without a gap: everything typed before it has arrived.
            if (!(why == "refused" && _refusing) && why != ClickFailed && !(why == "another program is in front" && (_front == Who.Other || _loose > 0)) && !_lostAlt)
                _wrongDrop ??= $"{keys.Count} key(s): {why}";
            else if ((why == "refused" || why == ClickFailed) && _arrived.Count + _dropped.Count - keys.Count is var at && _loose <= at
                     && keys.Where((k, i) => at + i >= _typed.Count || _typed[at + i].Vk != k.Vk).Any())
                _wrongDrop ??= "other keys than those typed since the refused Enter, or the click";
        }

        private const string ClickFailed = "after a click that couldn't be done";

        public void Log(string message) => Note(message);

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
                _typed.Add(new Typed(vk, _fingers.Contains(LShift) || _fingers.Contains(RShift), _fingers.Contains(LCtrl) || _fingers.Contains(RCtrl),
                    _fingers.Contains(AltGr), _userCaps));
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
        private void ClickSheet(bool enters = false) => _script.Enqueue((Gap(), () =>
        {
            if (_front == Who.Other)
                return;
            Note("user clicks");
            _typed.Add(Click);
            _queues[Who.Excel].Enqueue(new Event(Click.Vk, false, From.User, ++_events, _capsNow, Enters: enters));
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
                Key(Equal);
                for (var n = _random.Next(1, 8); n > 0; n--)
                    switch (_random.Next(50))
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
                            Key(Caps);
                            break;
                        case 42:
                            Key(Letter(), _usesAltGr ? AltGr : (ushort)0);
                            break;
                        case 43:
                            _script.Enqueue((0, () => _overlayBusyUntil = Now + _random.Next(8) switch { 0 => 6000, < 3 => 1500, _ => _random.Next(300) }));
                            break;
                        case >= 44:
                            ClickSheet();
                            break;
                        default:
                            _script.Enqueue((0, () => _busyUntil = Now + _random.Next(20) switch { 0 => 11000, < 4 => 2500, _ => _random.Next(300) }));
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
                        Key(Esc);
                        break;
                    default:
                        Key(Enter);
                        break;
                }
            }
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
                if (_front == Who.Other && !_gate.IsIdle)
                    _loose = _typed.Count;
                Note(_front == Who.Other ? "another program in front" : "back in front");
            }));
            Let(LAlt);
        }

        // ------------------------------------------------------------ Windows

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
                _queues[_front].Enqueue(new Event(vk, up, from, ++_events, _capsNow, new HashSet<ushort>(_down)));
                return;
            }

            _queues[_front].Enqueue(new Event(vk, up, from, ++_events, _capsNow));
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
            var next = _queues[_running].Peek();
            return !_queues.Values.SelectMany(q => q).Any(e => e.Number < next.Number && (e.IsClick || next.IsClick));
        }

        /// <summary>The mouse hook.</summary>
        private void TakeClick(Event click)
        {
            if (_gate.IsIdle && !_editing && !_opening)
            {
                _arrived.Add(Click); // Excel's own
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
                var done = _random.Next(12) != 0;
                Note(done ? "  the click is done" : "  the click can't be done");
                if (done)
                    _arrived.Add(Click);
                else
                    _dropped.Add(Click.Vk);
                if (!_editing)
                {
                    OnceOverlayHasItsKeys(() => _gate.EndTurn(number, done));
                    return;
                }

                if (done && click.Enters)
                    _posts.Enqueue(Enters);
                _posts.Enqueue(() => _gate.EndTurn(number, done));
            }

            _gate.KeepClick(Turn, _committing);
            var number = ++_clicks;
            _background.Enqueue(() =>
            {
                _caughtUp = number;
                _gate.LookForLost();
            });
        }

        private void OnceOverlayHasItsKeys(Action onExcel) => _background.Enqueue(() => _macros.Enqueue(() =>
        {
            if (_caughtUp == _clicks)
                onExcel();
            else
                OnceOverlayHasItsKeys(onExcel);
        }));

        private void Enters()
        {
            _committing = true;
            _gate.Hold();
            _macros.Enqueue(Commit);
        }

        /// <summary>The running thread takes its next key: the gate's hook, then the program.</summary>
        private void Take()
        {
            var queue = _queues[_running];
            if (queue.Peek().IsClick)
            {
                TakeClick(queue.Dequeue());
                return;
            }

            // Excel now and then asks for presses only. Each one the gate keeps is none for Excel, so the
            // same call goes on to the next, past the releases in between.
            if (_pressesPass && _running == Who.Excel && !_pressesOnly && _random.Next(12) == 0 && queue.All(x => x.From != From.Batch))
                _pressesOnly = !queue.Peek().Up;
            var e = _running == Who.Excel && _pressesOnly ? queue.First(x => !x.Up) : queue.Peek();
            _queues[_running] = new Queue<Event>(queue.Where(x => x.Number != e.Number));
            if (_running == Who.Excel)
                _pressesOnly &= _queues[_running].Any(x => !x.Up);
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
                _gate.NoteBatchKey();
            else if (!_gate.IgnoresKeys && _gate.Takes(key, e.From == From.PlayBack))
            {
                Note($"  {_running} kept {Show(key)}");
                return;
            }

            if (_running == Who.Excel)
                _pressesOnly = false;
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
            if (_arrived.Count + _dropped.Count >= _loose && (Is(_seen, LShift, RShift) != typed.Shift || Is(_seen, LCtrl, RCtrl) != typed.Ctrl))
                _unheard ??= $"{Show(typed)} came while the program had not heard of Shift or Ctrl changing";
            if (_running == Who.Overlay)
            {
                _inHand = () => Arrive(typed);
                if (_random.Next(8) == 0)
                    _overlayBusyUntil = Now + _random.Next(60);
            }
            else
                Arrive(typed);
        }

        private void Arrive(Typed typed)
        {
            _arrived.Add(typed);
            if (_editing && _running != _expected && _arrived.Count > _loose && !_awayInCommit)
                _onSheet ??= Show(typed) + $" came to {_running}, its formula is in {_expected}, and";
            Act(typed);
        }

        private string? _unheard;

        // ------------------------------------------------------------ Excel and the overlay

        private void Act(Typed key)
        {
            void ToExcel(Action release)
            {
                _leaveNext = true;
                _gate.PutBack(Equal);
                release();
            }

            if (_editing && !_committing)
            {
                if (key.Vk == Enter)
                {
                    Enters();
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
                                _editing = true;
                                _committing = false;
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
            if (Front != FrontWindow.Ours || CommitKeys.Switching.Any(IsDown))
                return false;
            return _gate.SendBatch(keys(modifiers.Concat(_gate.UpsHeldBack()).Concat(new[] { Enter }.Where(IsDown)).Distinct().ToList()), modifiers);
        }

        private void Commit()
        {
            Focus(Who.Excel);
            if (!Batch(CommitKeys.OpenEdit))
            {
                Written(); // directly
                return;
            }

            var filled = false;
            var refuse = _random.Next(6) == 0;
            var away = false;
            var switching = -1;
            _watch = () =>
            {
                if (Front == FrontWindow.Other && !away)
                {
                    away = true;
                    _awayInCommit = true;
                    _overtakes.Add((_typed.Count, _typed.Count));
                    _gate.Drop("another program is in front");
                }

                if (away && Front != FrontWindow.Ours)
                    return;
                if (away)
                {
                    _excelEdits = false;
                    _watch = null;
                    Refused();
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
                    return;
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
            _release = (() => taken && _caughtUp == _clicks, _ => BackToOverlay(), 0, null);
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
                Focus(Who.Overlay);
                _opening = false;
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
            Now += _random.Next(3);
            if (_script.Count > 0 && Now >= _nextKeyAt && _random.Next(2) == 0)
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

            if (_lookAt >= 0 && Now >= _lookAt && _looker == _running && _queues[_running].Count == 0)
            {
                _lookAt = -1;
                _gate.LookAgain();
                return;
            }

            var posts = _running == Who.Excel ? _macros : _posts;
            if (_running == Who.Overlay && _inHand is { } act)
            {
                _inHand = null;
                act();
            }
            else if (posts.Count > 0)
                posts.Dequeue()();
            else if (_queues[_running].Count > 0 && CanTake())
                Take();
            else if (_running == Who.Excel)
                ExcelTimers();
            else if (_background.Count > 0)
                _background.Dequeue()();
            else if (_clickTurn is { } turn && Now - turn.Began > 9000)
            {
                _clickTurn = null;
                _dropped.Add(Click.Vk);
                _gate.EndTurn(turn.Number, done: false);
            }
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

        private string? Check()
        {
            foreach (var (view, name) in new[] { (_down, "Windows"), (_state, "the thread"), (_seen, "the program") })
                if (view.Where(CommitKeys.IsModifier).ToList() is { Count: > 0 } stuck)
                    return $"STUCK for {name}: {string.Join(" ", stuck.Select(m => Show(new KeyStroke(m, false))))}";
            if (!_gate.IsIdle)
                return "HELD: the gate isn't open again";
            if (_capsNow != _userCaps || _capsTaken != _userCaps)
                return $"CAPS LOCK: {_capsNow}, for the thread {_capsTaken}, the user has it {_userCaps}";
            if (_wrongDrop is not null)
                return "DROPPED " + _wrongDrop;
            if (!Interleaved())
                return $"KEYS: typed {string.Join(" ", _typed.Select(Show))}\n  arrived {string.Join(" ", _arrived.Select(Show))}\n  dropped {_dropped.Count}";
            if (_onSheet is not null)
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
