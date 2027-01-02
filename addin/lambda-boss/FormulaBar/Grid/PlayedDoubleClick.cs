using System.Runtime.InteropServices;

using LambdaBoss.Common;
using LambdaBoss.FormulaBar.Editor;
using LambdaBoss.FormulaBar.Undo;

namespace LambdaBoss.FormulaBar.OnSheet;

/// <summary>
///     A double click on the fill handle that waited behind typed keys, made again for Excel with the real
///     mouse: only so is the fill Excel's own, with its undo. Each of its four messages passes our mouse hook,
///     which lets it through only where the handle was seen. Pure, but for Windows' part below.
/// </summary>
internal sealed class PlayedDoubleClick
{
    public const int WmLButtonDown = 0x0201;
    public const int WmLButtonUp = 0x0202;
    public const int WmLButtonDblClk = 0x0203;

    /// <summary>How far the mouse may have gone between the look at the handle and the press.</summary>
    private const int Reach = 1;

    private static readonly int[] Order = { WmLButtonDown, WmLButtonUp, WmLButtonDblClk, WmLButtonUp };

    private readonly IntPtr _grid;
    private readonly int _x;
    private readonly int _y;
    private readonly SourceCell _cell;
    private int _next;
    private bool _isDownInExcel;
    private volatile bool _hasBegun;
    private volatile bool _isWrong;
    private int _ended;

    /// <param name="cell">The active cell before it: a fill leaves it as it is.</param>
    public PlayedDoubleClick(IntPtr grid, int x, int y, SourceCell cell) => (_grid, _x, _y, _cell) = (grid, x, y, cell);

    /// <summary>Excel has got the first press. Any thread.</summary>
    public bool HasBegun => _hasBegun;

    /// <summary>All four have come by, and <see cref="IsDone" /> says how.</summary>
    public bool IsThrough => _next == Order.Length;

    /// <summary>Excel got the whole double click.</summary>
    public bool IsDone => IsThrough && !_isWrong;

    /// <summary>
    ///     Done, and the keys after it still go where they were meant to. With another cell active now it
    ///     missed the handle (the sheet had scrolled, say) and selected that one.
    /// </summary>
    public bool IsDoneWith(SourceCell? active) => IsDone && active == _cell;

    private const int LostMs = 1000;

    /// <summary>
    ///     Why to wait for its end no longer; null: wait. A long fill has no limit. A dialog has to have the
    ///     keyboard, and what was typed before it came isn't for it, nor for the sheet after it. Any thread.
    /// </summary>
    public string? WhyGiveUp(int ageMs, bool isExcelEditing, bool hasDialog) =>
        hasDialog ? "Excel shows a dialog"
        : ageMs < LostMs ? null
        : !_hasBegun ? "Excel didn't get it"
        : isExcelEditing ? "Excel opened an edit"
        : null;

    /// <summary>Any thread.</summary>
    public bool IsEnded => Volatile.Read(ref _ended) != 0;

    /// <summary>True for the first who asks: to end the turn, or to give it up. Excel gets no press after that. Any thread.</summary>
    public bool End() => Interlocked.Exchange(ref _ended, 1) == 0;

    /// <summary>One of its messages came by. False: keep it from Excel. A press Excel got always gets its release.</summary>
    public bool Passes(int message, IntPtr window, int x, int y)
    {
        var isExpected = !IsThrough && message == Order[_next];
        if (!IsThrough)
            _next++;
        if (message == WmLButtonUp)
        {
            var passes = _isDownInExcel;
            _isDownInExcel = false;
            return passes;
        }

        if (!isExpected || _isWrong || IsEnded || window != _grid || Math.Abs(x - _x) > Reach || Math.Abs(y - _y) > Reach)
        {
            _isWrong = true;
            return false;
        }

        _hasBegun = _isDownInExcel = true;
        return true;
    }

    // ------------------------------------------------------------ Windows

    /// <summary>Marks our own presses for the mouse hook.</summary>
    public static readonly IntPtr Mark = new(0x4C42444B);

    /// <summary>Why it can't be made at this place now; null: it can.</summary>
    public static string? WhyNot(IntPtr grid, int x, int y)
    {
        if (FormulaBarNative.RootOwnerOf(FormulaBarNative.GetForegroundWindow()) != FormulaBarNative.TopLevelOf(grid))
            return "another window is in front";
        if (WindowFromPoint(new Point { X = x, Y = y }) != grid)
            return "something lies over the sheet";
        foreach (ushort key in new[] { 0x01, 0x02, 0x04, 0x10, 0x11, 0x12, 0x5B, 0x5C }) // the mouse's buttons, Shift, Ctrl, Alt, Windows
            if (KeyGate.IsDown(key))
                return "a key or a button is down";
        return null;
    }

    /// <summary>Where the mouse is, in screen pixels.</summary>
    public static (int X, int Y)? Pointer => GetCursorPos(out var at) ? (at.X, at.Y) : null;

    /// <summary>In one go, so that nothing of the user's comes between. False: Windows took none.</summary>
    public static bool Send()
    {
        // These are the buttons as they are on the mouse; Windows swaps them after this.
        var (down, up) = GetSystemMetrics(23) != 0 ? (0x08u, 0x10u) : (0x02u, 0x04u);
        var inputs = new[] { down, up, down, up }.Select(f => new Input { Mi = new MouseInput { Flags = f, ExtraInfo = Mark } }).ToArray();
        var sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(Input)));
        if (sent != inputs.Length)
            Logger.Info($"FormulaBar/mouse: SendInput sent {sent} of {inputs.Length} (error {Marshal.GetLastWin32Error()})");
        return sent > 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    // The mouse's part is the largest, so there's no need for the keyboard's.
    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type; // 0: the mouse
        public MouseInput Mi;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(Point point);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
}
