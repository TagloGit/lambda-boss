using LambdaBoss.FormulaBar.Undo;
using Xunit;

namespace LambdaBoss.Tests;

/// <summary>
///     What people do in a real workbook, one thing at a time and at their speed (60 to 120 ms a key), with
///     nothing else going wrong. "Busy" is 300 to 500 ms. Wrong: a formula or an order nobody typed, or keys
///     lost without a message. Lost: with one.
/// </summary>
public partial class KeyGateRandomTests
{
    private const int Tries = 1000;

    /// <summary>The order of keys on two threads. Meant to come: nothing wrong in any of them.</summary>
    [Theory]
    [InlineData(Scene.StraightOn, 0, 0)]
    [InlineData(Scene.StraightOnFast, 0, 0)]
    [InlineData(Scene.StraightOnBusy, 0, 0)]
    [InlineData(Scene.OtherBook, 0, 0)]
    [InlineData(Scene.OtherBookBusy, 0, 1)]
    [InlineData(Scene.OtherBookStuck, 30, 970)]
    public void Keys(Scene scene, int wrong, int lost) => Check(scene, wrong, lost);

    /// <summary>The overlay sticks for 0.7 to 2.5 s as the <c>=</c> is typed. The second: on in another workbook, often before the limit.</summary>
    [Theory]
    [InlineData(Scene.OpeningStuck, 0, 0)]
    [InlineData(Scene.OpeningStuckOtherBook, 0, 4)]
    [InlineData(Scene.OpeningStuckClick, 0, 0)]
    public void Openings(Scene scene, int wrong, int lost) => Check(scene, wrong, lost);

    /// <summary>
    ///     A click among the keys. With Excel busy most go wrong as it is today. Meant to come: none wrong, and no
    ///     more than 3 in 100 lost. With <see cref="Scene.EnterAgain" /> the formula then goes in as it stands.
    /// </summary>
    [Theory]
    [InlineData(Scene.ClickAfterEnter, 0, 0)]
    [InlineData(Scene.ClickAfterEnterBusyBefore, 430, 0)]
    [InlineData(Scene.ClickAfterEnterBusyAfter, 18, 0)]
    [InlineData(Scene.ClickInFormula, 0, 0)]
    [InlineData(Scene.ClickInFormulaBusy, 917, 0)]
    [InlineData(Scene.EnterAgain, 922, 0)]
    [InlineData(Scene.EnterAgainTooSoon, 922, 0)]
    public void Clicks(Scene scene, int wrong, int lost) => Check(scene, wrong, lost);

    private static void Check(Scene scene, int wrong, int lost)
    {
        var all = Enumerable.Range(1, Tries).Select(seed => (seed, result: new Typing(seed, scene).Play(scene))).ToList();
        var faults = all.Where(a => a.result.StartsWith("wrong")).ToList();
        Assert.True(faults.Count <= wrong, $"{faults.Count} of {Tries} went wrong, {wrong} known, first: seed {faults.FirstOrDefault()}");
        var gone = all.Count(a => a.result == "lost");
        Assert.True(gone <= lost, $"{gone} of {Tries} lost something, {lost} known");
    }

    public enum Scene
    {
        StraightOn, StraightOnFast, StraightOnBusy,
        OtherBook, OtherBookBusy, OtherBookStuck,
        ClickAfterEnter, ClickAfterEnterBusyBefore, ClickAfterEnterBusyAfter,
        ClickInFormula, ClickInFormulaBusy,
        EnterAgain, EnterAgainTooSoon,
        OpeningStuck, OpeningStuckOtherBook, OpeningStuckClick
    }

    internal sealed partial class Typing
    {
        private readonly bool _isScene;
        private int? _gap;
        private bool _isUntold;
        private int _written;

        public Typing(int seed, Scene scene) : this(seed, toGrid: scene is Scene.OtherBook or Scene.OtherBookBusy or Scene.OtherBookStuck or Scene.OpeningStuckOtherBook)
        {
            _isScene = true;
            _script.Clear();
            _letter = 0;
            var fast = scene == Scene.StraightOnFast;
            void K(ushort vk)
            {
                _gap = fast ? _random.Next(12) : _random.Next(40, 80);
                Press(vk);
                _gap = fast ? _random.Next(12) : _random.Next(20, 40);
                Let(vk);
            }

            void Busy(bool overlay = false) => _script.Enqueue((0, () => _ = overlay ? _overlayBusyUntil = Now + _random.Next(300, 500) : _busyUntil = Now + _random.Next(300, 500)));
            void C()
            {
                _gap = _random.Next(60, 120);
                ClickSheet();
            }

            void Formula(int letters, int busyAt = -1, bool overlay = false, bool stuck = false)
            {
                K(Equal);
                if (stuck)
                    _script.Enqueue((0, () => _overlayBusyUntil = Now + 2500));
                for (var n = letters; n > 0; n--)
                {
                    if (n == busyAt)
                        Busy(overlay);
                    K(Letter());
                }
            }

            switch (scene)
            {
                case Scene.StraightOn or Scene.StraightOnFast or Scene.StraightOnBusy:
                    for (var f = 0; f < 3; f++)
                    {
                        Formula(4, scene == Scene.StraightOnBusy ? _random.Next(1, 5) : -1, _random.Next(2) == 0);
                        K(Enter);
                    }

                    break;
                case Scene.OtherBook or Scene.OtherBookBusy or Scene.OtherBookStuck:
                    Formula(4, scene == Scene.OtherBookBusy ? _random.Next(1, 4) : -1, _random.Next(2) == 0, stuck: scene == Scene.OtherBookStuck);
                    K(Enter);
                    _gap = _random.Next(100, 200);
                    _script.Enqueue((_gap.Value, OtherBook));
                    _script.Enqueue((_random.Next(150, 400), () => { }));
                    Formula(3);
                    K(Enter);
                    break;
                case Scene.ClickAfterEnter or Scene.ClickAfterEnterBusyBefore or Scene.ClickAfterEnterBusyAfter:
                    Formula(4, scene == Scene.ClickAfterEnterBusyBefore ? _random.Next(1, 4) : -1);
                    K(Enter);
                    if (scene == Scene.ClickAfterEnterBusyAfter)
                        _script.Enqueue((_random.Next(1, 60), () => _busyUntil = Now + _random.Next(300, 500)));
                    C();
                    Formula(3);
                    K(Enter);
                    break;
                case Scene.OpeningStuck or Scene.OpeningStuckOtherBook or Scene.OpeningStuckClick:
                    _overlayBusyUntil = Now + 300 + _random.Next(700, 2500);
                    Formula(3);
                    if (scene == Scene.OpeningStuckOtherBook)
                    {
                        _gap = _random.Next(100, 400);
                        _script.Enqueue((_gap.Value, OtherBook));
                        _gap = _random.Next(150, 400);
                        _script.Enqueue((_gap.Value, () => { }));
                        K(Letter());
                    }

                    if (scene == Scene.OpeningStuckClick)
                    {
                        C();
                        K(Letter());
                    }

                    K(Enter);
                    break;
                default:
                    Formula(3, scene != Scene.ClickInFormula ? _random.Next(1, 3) : -1);
                    C();
                    K(Enter);
                    if (scene is Scene.EnterAgain or Scene.EnterAgainTooSoon)
                    {
                        _script.Enqueue((scene == Scene.EnterAgain ? _random.Next(1200, 1800) : _random.Next(150, 300), () => { }));
                        K(Enter);
                    }

                    break;
            }

            _gap = null;
        }

        /// <summary>right; lost, with the message; or wrong: and how.</summary>
        public string Play(Scene scene)
        {
            if (Run() is { } fault)
                return "wrong: " + fault;
            if (_dropped.Count == 0)
                return "right";
            if (_isUntold)
                return "wrong: lost without a word";
            return scene == Scene.EnterAgain && _written != 1 ? $"wrong: after the message and a pause, Enter wrote it {_written} times" : "lost";
        }
    }
}
