using System.Runtime.InteropServices;
using System.Text;

using LambdaBoss.Common;

namespace LambdaBoss.FormulaBar.Undo;

/// <summary>
///     Borrows the clipboard for one paste and gives back what was on it: text, HTML, RTF, pictures
///     and files. Ours never reaches clipboard history or the cloud clipboard, and what goes back
///     isn't recorded a second time. Win32, not WPF's: on Excel's thread, with no OLE in between.
/// </summary>
internal sealed class ClipboardKeeper
{
    private const uint CfDib = 8;
    private const uint CfUnicodeText = 13;
    private const uint CfHdrop = 15;
    private const uint CfDibV5 = 17;

    /// <summary>One format larger than this isn't kept: copying it would hold Enter up.</summary>
    private const long MaxBytes = 128L * 1024 * 1024;

    // The formats clipboard history and managers look for before keeping something.
    private static readonly uint Exclude = RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
    private static readonly uint History = RegisterClipboardFormat("CanIncludeInClipboardHistory");
    private static readonly uint Cloud = RegisterClipboardFormat("CanUploadToCloudClipboard");

    // Not memory: bitmaps, metafiles, palettes, owner-drawn. And OLE's own, which point at a live object.
    private static readonly uint[] Handles = { 2, 3, 9, 14, 0x80, 0x82, 0x83, 0x8E };
    private static readonly uint OleObject = RegisterClipboardFormat("DataObject");
    private static readonly uint OlePrivate = RegisterClipboardFormat("Ole Private Data");

    private static readonly uint[] OwnCells = { CfUnicodeText };

    private static readonly uint[] All =
    {
        CfUnicodeText, RegisterClipboardFormat("HTML Format"), RegisterClipboardFormat("Rich Text Format"),
        RegisterClipboardFormat("PNG"), CfDibV5, CfDib, CfHdrop,
        RegisterClipboardFormat("Preferred DropEffect") // files that were cut stay cut
    };

    /// <summary>Tries to give the clipboard back while another program has it open: every 100 ms.</summary>
    private const int RetryMs = 100;
    private const int MaxRetries = 30;

    /// <summary>What was on the clipboard, still to go back (Excel's thread).</summary>
    private static ClipboardKeeper? _waiting;

    private static UIntPtr _timer;
    private static TimerProc? _timerProc; // kept alive while the timer runs
    private static int _retries;

    private static IntPtr _window; // owns the clipboard while our text is on it (Excel's thread)

    private readonly List<(uint Format, byte[] Data)> _kept = new();
    private uint _ours;
    private bool _borrowed;

    /// <summary>
    ///     Puts <paramref name="text" /> on the clipboard, keeping what was there. False, with the
    ///     clipboard as it was, when another program has it open. Excel's thread.
    /// </summary>
    public bool Borrow(string text) => Borrow(text, 8);

    /// <summary>
    ///     Our text is on the clipboard and nobody has it open: a paste brings it. What another program
    ///     put there since is the user's now: it is kept, and ours goes on again. False: not now.
    /// </summary>
    public bool Ready(string text)
    {
        if (!_borrowed)
            return Borrow(text, 1);
        if (!Open(1))
            return false;
        try
        {
            // By what is on it, not by its number: a program may have been quicker than our reading that,
            // or a clipboard tool has put our own text back. With it open, nobody can get in between.
            if (TextOnIt() == text)
            {
                _ours = GetClipboardSequenceNumber();
                return true;
            }
        }
        finally
        {
            CloseClipboard();
        }

        _kept.Clear();
        _borrowed = false;
        return Borrow(text, 1);
    }

    private static string? TextOnIt()
    {
        var handle = IsClipboardFormatAvailable(CfUnicodeText) ? GetClipboardData(CfUnicodeText) : IntPtr.Zero;
        var from = handle == IntPtr.Zero ? IntPtr.Zero : GlobalLock(handle);
        if (from == IntPtr.Zero)
            return null;
        try
        {
            return Marshal.PtrToStringUni(from);
        }
        finally
        {
            GlobalUnlock(handle);
        }
    }

    /// <summary>Nothing else has been copied since.</summary>
    public bool IsOurs => _borrowed && GetClipboardSequenceNumber() == _ours;

    private bool Borrow(string text, int tries)
    {
        if (_window == IntPtr.Zero)
            _window = CreateWindowEx(0, "STATIC", "LambdaBossClipboard", 0, 0, 0, 0, 0, new IntPtr(-3) /* message-only */,
                IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (!Open(tries))
            return false;
        try
        {
            if (_waiting is { } waiting && GetClipboardSequenceNumber() == waiting._ours)
                _kept.AddRange(waiting._kept); // our own last formula is still on it: the user's comes with us
            else
                Keep();
            StopWaiting();
            EmptyClipboard();
            _borrowed = true;
            MarkPrivate();
            if (Put(CfUnicodeText, Encoding.Unicode.GetBytes(text + "\0")))
                return true;
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/clipboard", ex);
        }
        finally
        {
            CloseClipboard();
            _ours = GetClipboardSequenceNumber();
        }

        Restore();
        return false;
    }

    /// <summary>Puts back what was there, unless something else has been copied since.</summary>
    public void Restore()
    {
        if (!_borrowed)
            return;
        _borrowed = false;
        if (TryRestore(8))
            return;
        Logger.Info("FormulaBar: the clipboard is busy: what was on it goes back in a moment");
        StopWaiting();
        _waiting = this;
        _retries = 0;
        _timerProc ??= OnTimer;
        _timer = SetTimer(IntPtr.Zero, UIntPtr.Zero, RetryMs, _timerProc);
    }

    private static void OnTimer(IntPtr hwnd, uint msg, UIntPtr id, uint time)
    {
        if (_waiting is null || _waiting.TryRestore(1))
        {
            StopWaiting();
        }
        else if (++_retries >= MaxRetries)
        {
            Logger.Info("FormulaBar: the clipboard stayed busy: what was on it couldn't be put back");
            StopWaiting();
        }
    }

    private static void StopWaiting()
    {
        if (_timer != UIntPtr.Zero)
            KillTimer(IntPtr.Zero, _timer);
        _timer = UIntPtr.Zero;
        _waiting = null;
    }

    /// <summary>False only when another program has the clipboard open.</summary>
    private bool TryRestore(int tries)
    {
        try
        {
            if (GetClipboardSequenceNumber() != _ours)
            {
                Logger.Info("FormulaBar: the clipboard changed during the commit: left as it is");
                return true;
            }

            if (!Open(tries))
                return false;

            try
            {
                EmptyClipboard();
                if (_kept.Count == 0)
                    return true;
                MarkPrivate();
                foreach (var (format, data) in _kept)
                    Put(format, data);
            }
            finally
            {
                CloseClipboard();
            }
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/clipboard restore", ex);
        }

        return true;
    }

    public static void Shutdown()
    {
        _waiting?.TryRestore(8);
        StopWaiting();
        if (_window != IntPtr.Zero)
            DestroyWindow(_window);
        _window = IntPtr.Zero;
    }

    /// <summary>The program that has the clipboard open now, for the log.</summary>
    public static string OpenedBy()
    {
        try
        {
            var window = GetOpenClipboardWindow();
            if (window == IntPtr.Zero)
                return "a program it doesn't name"; // opened without a window, or closed again
            GetWindowThreadProcessId(window, out var process);
            using var program = System.Diagnostics.Process.GetProcessById((int)process);
            return program.ProcessName;
        }
        catch (Exception) // only for the log: never in the way of the commit
        {
            return "a program that can't be looked up";
        }
    }

    private static bool Open(int tries = 8)
    {
        for (var i = 0; i < tries; i++)
        {
            if (i > 0)
                Thread.Sleep(5); // another program has it for a moment
            if (OpenClipboard(_window))
                return true;
        }

        return false;
    }

    private void Keep()
    {
        // Cells copied in this Excel: each format is made only now, which takes long for a big range.
        // An edit in Excel's own bar empties the clipboard then; the text is kept all the same.
        GetWindowThreadProcessId(GetClipboardOwner(), out var owner);
        var own = owner == (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
        // A chart or shape copied here has no text. Excel's own edit leaves it, still pasted as a chart.
        foreach (var format in !own ? All : IsClipboardFormatAvailable(CfUnicodeText) ? OwnCells : OwnObject())
        {
            if (!IsClipboardFormatAvailable(format))
                continue;
            // Windows makes one picture format from the other: one is enough.
            if (format == CfDib && _kept.Any(k => k.Format == CfDibV5))
                continue;
            var handle = GetClipboardData(format);
            var size = handle == IntPtr.Zero ? 0 : (long)GlobalSize(handle).ToUInt64();
            if (size <= 0)
                continue;
            if (size > MaxBytes)
            {
                Logger.Info($"FormulaBar: clipboard format {format} is {size / 1024 / 1024} MB: not kept");
                continue;
            }

            var from = GlobalLock(handle);
            if (from == IntPtr.Zero)
                continue;
            try
            {
                var data = new byte[size];
                Marshal.Copy(from, data, 0, data.Length);
                _kept.Add((format, data));
            }
            finally
            {
                GlobalUnlock(handle);
            }
        }
    }

    /// <summary>Every format that is plain memory, in its order: Excel takes the first it likes.</summary>
    private static uint[] OwnObject()
    {
        var formats = new List<uint>();
        for (var f = EnumClipboardFormats(0); f != 0; f = EnumClipboardFormats(f))
            if (Array.IndexOf(Handles, f) < 0 && f != OleObject && f != OlePrivate)
                formats.Add(f);
        return formats.ToArray();
    }

    private static void MarkPrivate()
    {
        var no = new byte[4];
        Put(Exclude, no);
        Put(History, no);
        Put(Cloud, no);
    }

    private static bool Put(uint format, byte[] data)
    {
        var handle = GlobalAlloc(0x0002 /* movable */, new UIntPtr((uint)data.Length));
        if (handle == IntPtr.Zero)
            return false;
        var to = GlobalLock(handle);
        if (to != IntPtr.Zero)
        {
            Marshal.Copy(data, 0, to, data.Length);
            GlobalUnlock(handle);
            if (SetClipboardData(format, handle) != IntPtr.Zero)
                return true; // the clipboard owns it now
        }

        GlobalFree(handle);
        return false;
    }

    private delegate void TimerProc(IntPtr hwnd, uint msg, UIntPtr id, uint time);

    [DllImport("user32.dll")]
    private static extern UIntPtr SetTimer(IntPtr hWnd, UIntPtr id, uint elapse, TimerProc proc);

    [DllImport("user32.dll")]
    private static extern bool KillTimer(IntPtr hWnd, UIntPtr id);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(IntPtr owner);

    [DllImport("user32.dll")]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll")]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll")]
    private static extern IntPtr GetClipboardData(uint format);

    [DllImport("user32.dll")]
    private static extern IntPtr SetClipboardData(uint format, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool IsClipboardFormatAvailable(uint format);

    [DllImport("user32.dll")]
    private static extern uint EnumClipboardFormats(uint format);

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    [DllImport("user32.dll")]
    private static extern IntPtr GetClipboardOwner();

    [DllImport("user32.dll")]
    private static extern IntPtr GetOpenClipboardWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterClipboardFormat(string name);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(uint exStyle, string className, string name, uint style, int x, int y,
        int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr window);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalFree(IntPtr handle);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalLock(IntPtr handle);

    [DllImport("kernel32.dll")]
    private static extern bool GlobalUnlock(IntPtr handle);

    [DllImport("kernel32.dll")]
    private static extern UIntPtr GlobalSize(IntPtr handle);
}
