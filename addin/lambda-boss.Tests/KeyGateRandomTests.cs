using System.Text;

using LambdaBoss.FormulaBar.Undo;

using Xunit;

namespace LambdaBoss.Tests;

/// <summary>
///     The key gate through thousands of random typings, on a small model of Windows, Excel and the
///     overlay: formulas typed on without a pause, both Shifts, Ctrl, Alt, Win, refused formulas,
///     other programs coming in front, Excel busy, releases that never come. Each seed is one typing.
/// </summary>
public class KeyGateRandomTests
{
    [Fact]
    public void EveryKeyArrivesOnceInOrder_AndNoModifierStaysDown()
    {
        var faults = Enumerable.Range(1, 6000).Select(seed => (seed, fault: new Typing(seed).Run())).Where(r => r.fault is not null).ToList();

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

        private readonly record struct Event(ushort Vk, bool Up, From From, HashSet<ushort>? Sync = null);

        /// <summary>A key as typed, or as it arrived.</summary>
        private readonly record struct Typed(ushort Vk, bool Shift, bool Ctrl);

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

        // Excel and the overlay
        private readonly Queue<Action> _macros = new();
        private readonly Queue<Action> _posts = new();
        private readonly Queue<Action> _background = new();
        private readonly List<Typed> _arrived = new();
        private readonly List<ushort> _dropped = new();
        private bool _mayDrop;

        /// <summary>Typed before another program came in front while the gate kept keys: some may still be on their way, without their Shift or Ctrl.</summary>
        private int _loose;
        private int _busyUntil;
        private int _excelRan = 1000;
        private int _excelBack = 1000;
        private bool _editing;
        private bool _committing;
        private bool _opening;
        private bool _excelEdits;
        private Action? _watch;
        private (Func<bool> Ready, Action<Action> OnReceiver, int Hold, string? DropWhy)? _release;
        private int _looks;

        public Typing(int seed)
        {
            _random = new Random(seed);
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
            foreach (var k in keys)
                Inject(k.Vk, k.Up, playBack ? From.PlayBack : From.Batch);
            return keys.Count;
        }

        public void LookAgainIn(int ms) => (_lookAt, _looker) = (Now + ms, _running);

        public void Dropped(IReadOnlyList<KeyStroke> keys, string why)
        {
            Note($"dropped {keys.Count} ({why})");
            _dropped.AddRange(keys.Select(k => k.Vk));
            _mayDrop |= why is "refused" or "another program is in front" || _lostAlt;
        }

        public void Log(string message) => Note(message);

        // ------------------------------------------------------------ the user

        private int Gap() => _random.Next(10) switch { < 5 => _random.Next(3), < 9 => _random.Next(25), _ => _random.Next(200) };

        private void Press(ushort vk) => _script.Enqueue((Gap(), () =>
        {
            _fingers.Add(vk);
            var toUs = _front != Who.Other;
            Note($"user {Show(new KeyStroke(vk, false))}");
            Inject(vk, false, From.User);
            if (toUs && _front != Who.Other && !CommitKeys.IsModifier(vk))
                _typed.Add(new Typed(vk, _fingers.Contains(LShift) || _fingers.Contains(RShift), _fingers.Contains(LCtrl) || _fingers.Contains(RCtrl)));
        }));

        private void Let(ushort vk) => _script.Enqueue((Gap(), () =>
        {
            _fingers.Remove(vk);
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
                    switch (_random.Next(40))
                    {
                        case < 14:
                            Key(Letter());
                            break;
                        case < 30:
                            Key(Letter(), _random.Next(2) == 0 ? LShift : RShift);
                            break;
                        case < 32:
                            Key(Letter(), _random.Next(2) == 0 ? LCtrl : RCtrl);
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
                        default:
                            _script.Enqueue((0, () => _busyUntil = Now + _random.Next(20) switch { 0 => 11000, < 4 => 2500, _ => _random.Next(300) }));
                            break;
                    }

                switch (_random.Next(12))
                {
                    case 0:
                        Key(Enter, _random.Next(2) == 0 ? LShift : RShift);
                        break;
                    case 1:
                        Key(Enter, LCtrl);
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
                _queues[_front].Enqueue(new Event(vk, up, from, new HashSet<ushort>(_down)));
                return;
            }

            _queues[_front].Enqueue(new Event(vk, up, from));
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
            var e = _queues[_running].Dequeue();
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
            else if (!_gate.IsIdle && _gate.Takes(key, e.From == From.PlayBack))
            {
                Note($"  {_running} kept {Show(key)}");
                return;
            }

            if (e.Up)
                _seen.Remove(e.Vk);
            else
                _seen.Add(e.Vk);
            if (e.Up || CommitKeys.IsModifier(e.Vk))
                return;
            if (e.From == From.Batch)
            {
                _excelEdits = e.Vk == CommitKeys.VkF2 || (_excelEdits && e.Vk is not (Enter or Esc or CommitKeys.VkTab));
                return;
            }

            bool Is(ICollection<ushort> view, ushort a, ushort b) => view.Contains(a) || view.Contains(b);
            var typed = new Typed(e.Vk, Is(_state, LShift, RShift), Is(_state, LCtrl, RCtrl));
            Note($"  {_running} got {Show(typed)}");
            if (_arrived.Count + _dropped.Count >= _loose && (Is(_seen, LShift, RShift) != typed.Shift || Is(_seen, LCtrl, RCtrl) != typed.Ctrl))
                _unheard ??= $"{Show(typed)} came while the program had not heard of Shift or Ctrl changing";
            _arrived.Add(typed);
            Act(typed);
        }

        private string? _unheard;

        // ------------------------------------------------------------ Excel and the overlay

        private void Act(Typed key)
        {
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
            else if (_running == Who.Excel && !_editing && key is { Vk: Equal, Shift: false, Ctrl: false })
            {
                _gate.Hold();
                _opening = true;
                _release = (() => !_opening && (!IsKeyWaiting || _looks >= 50), release => _posts.Enqueue(release), _gate.HoldNumber, null);
                _looks = 0;
                _posts.Enqueue(() =>
                {
                    _editing = true;
                    _committing = false;
                    Focus(Who.Overlay);
                    _opening = false;
                });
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
            _release = (() => taken, _ => BackToOverlay(), 0, null);
            _looks = 0;
        }

        private void BackToOverlay()
        {
            _gate.Hold();
            _opening = true;
            _posts.Enqueue(() =>
            {
                Note("refused");
                _committing = false;
                Focus(Who.Overlay);
                _opening = false;
            });
            _release = (() => !_opening && (!IsKeyWaiting || _looks >= 50), release => _posts.Enqueue(release), _gate.HoldNumber, "refused");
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
            if (_script.Count > 0 && Now >= _nextKeyAt && _random.Next(2) == 0)
            {
                _script.Dequeue().Do();
                if (_script.Count > 0)
                    _nextKeyAt = Now + _script.Peek().Gap;
                return;
            }

            _running = _random.Next(2) == 0 ? Who.Excel : Who.Overlay;
            if (_running == Who.Excel && Now < _busyUntil)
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
            while (Now < _busyUntil)
                Step();
            for (var i = 0; i < (_lostAlt ? 30000 : 2000); i++)
                Step();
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
            if (_dropped.Count > 0 && !_mayDrop)
                return "DROPPED without a reason";
            if (!Interleaved())
                return $"KEYS: typed {string.Join(" ", _typed.Select(Show))}\n  arrived {string.Join(" ", _arrived.Select(Show))}\n  dropped {_dropped.Count}";
            return _unheard is null ? null : "UNHEARD: " + _unheard;
        }

        /// <summary>What was typed is what arrived and what was dropped, each in order.</summary>
        private bool Interleaved()
        {
            if (_typed.Count != _arrived.Count + _dropped.Count)
                return false;
            var reach = new HashSet<int> { 0 }; // how many have arrived of the first i typed
            for (var i = 0; i < _typed.Count; i++)
            {
                var next = new HashSet<int>();
                foreach (var a in reach)
                {
                    if (a < _arrived.Count && (i < _loose ? _arrived[a].Vk == _typed[i].Vk : _arrived[a] == _typed[i]))
                        next.Add(a + 1);
                    if (i - a < _dropped.Count && _dropped[i - a] == _typed[i].Vk)
                        next.Add(a);
                }

                reach = next;
            }

            return reach.Count > 0;
        }

        private void Note(string what) => _log.Append($"  {Now} {what}\n");

        private static string Show(Typed k) => (k.Ctrl ? "Ctrl+" : "") + (k.Shift ? "Shift+" : "") + Name(k.Vk);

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
            LWin => "Win",
            >= 0x30 and <= 0x5A => ((char)vk).ToString(),
            _ => vk.ToString("X")
        };
    }
}
