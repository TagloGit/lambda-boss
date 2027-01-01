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

    private static readonly uint[] OwnCells = { CfUnicodeText };

    private static readonly uint[] All =
    {
        CfUnicodeText, RegisterClipboardFormat("HTML Format"), RegisterClipboardFormat("Rich Text Format"),
        RegisterClipboardFormat("PNG"), CfDibV5, CfDib, CfHdrop,
        RegisterClipboardFormat("Preferred DropEffect") // files that were cut stay cut
    };

    private static IntPtr _window; // owns the clipboard while our text is on it (Excel's thread)

    private readonly List<(uint Format, byte[] Data)> _kept = new();
    private uint _ours;
    private bool _borrowed;

    /// <summary>
    ///     Puts <paramref name="text" /> on the clipboard, keeping what was there. False, with the
    ///     clipboard as it was, when another program has it open. Excel's thread.
    /// </summary>
    public bool Borrow(string text)
    {
        if (_window == IntPtr.Zero)
            _window = CreateWindowEx(0, "STATIC", "LambdaBossClipboard", 0, 0, 0, 0, 0, new IntPtr(-3) /* message-only */,
                IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (!Open())
            return false;
        try
        {
            Keep();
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
        try
        {
            if (GetClipboardSequenceNumber() != _ours)
            {
                Logger.Info("FormulaBar: the clipboard changed during the commit: left as it is");
                return;
            }

            if (!Open())
            {
                Logger.Info("FormulaBar: the clipboard is busy: what was on it couldn't be put back");
                return;
            }

            try
            {
                EmptyClipboard();
                if (_kept.Count == 0)
                    return;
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
    }

    public static void Shutdown()
    {
        if (_window != IntPtr.Zero)
            DestroyWindow(_window);
        _window = IntPtr.Zero;
    }

    private static bool Open()
    {
        for (var i = 0; i < 8; i++)
        {
            if (OpenClipboard(_window))
                return true;
            Thread.Sleep(5); // another program has it for a moment
        }

        return false;
    }

    private void Keep()
    {
        // Cells copied in this Excel: each format is made only now, which takes long for a big range.
        // An edit in Excel's own bar empties the clipboard then; the text is kept all the same.
        GetWindowThreadProcessId(GetClipboardOwner(), out var owner);
        var ownCells = owner == (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
        foreach (var format in ownCells ? OwnCells : All)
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
    private static extern uint GetClipboardSequenceNumber();

    [DllImport("user32.dll")]
    private static extern IntPtr GetClipboardOwner();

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
