using System.Diagnostics;
using System.Runtime.InteropServices;

using ExcelDna.Integration;

using LambdaBoss.Common;

namespace LambdaBoss.Commands;

/// <summary>
///     The LAMBDA skeleton (spec 0021). While a formula is being edited and the caret sits on an
///     argument of a library LAMBDA whose header describes it as <c>LAMBDA(p1, p2, …)</c>, the
///     popup's key (Ctrl+Shift+J by default) types <c>LAMBDA(p1, p2, …, )</c> there and leaves the
///     caret where the body goes. Anywhere else the key does what it did before: the popup outside
///     edit mode, nothing in it. On by default; <see cref="Settings.LambdaSkeleton" /> turns it off,
///     read at each press.
///     <para>
///         Excel runs no macros or COM while a cell is being edited, so this is a keyboard hook on
///         Excel's main thread (like Check Formula's) that reads the edit with <c>xlGetFmlaInfo</c>,
///         and the text goes in as keystrokes: F2 into Edit mode (so the arrow key moves the caret
///         rather than pointing or entering), Backspace over a partly typed <c>LAM</c>, Ctrl+V of
///         the skeleton (typing it lost characters to Formula AutoComplete in the VM, #426), Left.
///         The clipboard's text is put back afterwards.
///     </para>
/// </summary>
internal static class LambdaSkeletonCommand
{
    private const int WhKeyboard = 2;
    private const int VkShift = 0x10;
    private const int VkControl = 0x11;
    private const int VkMenu = 0x12;

    private const short ModeEdit = 2; // xlModeEdit: the arrow keys move the caret

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    private static HookProc? _proc; // kept alive while the hook is installed
    private static IntPtr _hook;
    private static ShortcutKey? _key;
    private static int _busy; // one insert at a time

    /// <summary>Installs the hook. Main thread (AutoOpen).</summary>
    internal static void Start()
    {
        if (_hook != IntPtr.Zero)
            return;

        try
        {
            _key = ShortcutKey.ParseOr(Settings.Current.KeyboardShortcut, Settings.DefaultPopupShortcut);
            _proc = Proc;
            _hook = SetWindowsHookEx(WhKeyboard, _proc, IntPtr.Zero, GetCurrentThreadId());
            if (_hook == IntPtr.Zero)
            {
                Logger.Info($"LambdaSkeleton: keyboard hook not installed (error {Marshal.GetLastWin32Error()})");
                return;
            }

            Logger.Info($"LambdaSkeleton: started on {_key.Label}");

            // The catalogue is filled by the hints at startup; with the hints off, fill it here.
            if (!Settings.Current.ArgumentHints)
                Task.Run(async () =>
                {
                    try
                    {
                        await ShowLambdaPopupCommand.CreateProvider().GetAllLambdasAsync();
                    }
                    catch (Exception ex)
                    {
                        Logger.Error("LambdaSkeleton: library load", ex);
                    }
                });
        }
        catch (Exception ex)
        {
            Logger.Error("LambdaSkeleton.Start", ex);
        }
    }

    internal static void Stop()
    {
        if (_hook != IntPtr.Zero)
            UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
        _proc = null;
        _key = null;
    }

    private static IntPtr Proc(int code, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            // Key down (bit 31 clear), not an auto-repeat (bit 30 clear).
            if (code == 0 && _key is { } key && wParam.ToInt64() == key.VirtualKey && (lParam.ToInt64() & 0xC0000000L) == 0
                && IsDown(VkControl) == key.Ctrl && IsDown(VkShift) == key.Shift && IsDown(VkMenu) == key.Alt
                && Settings.Current.LambdaSkeleton
                && TryReadEdit(out var prefix, out var mode))
            {
                var watch = Stopwatch.StartNew();
                var edit = LambdaSkeleton.TryBuild(prefix, LambdaHints.Catalog.TryGetDoc);
                if (edit is not null)
                {
                    if (Interlocked.Exchange(ref _busy, 1) != 0)
                        Logger.Info("LambdaSkeleton: an insert is still being typed; this press is ignored");
                    else
                    {
                        FormulaFixer.RunSta(() =>
                        {
                            try
                            {
                                Type(edit, mode, watch);
                            }
                            finally
                            {
                                Interlocked.Exchange(ref _busy, 0); // usually already clear once the keys are sent
                            }
                        });
                    }

                    return new IntPtr(1); // swallow: the key isn't typed into the formula
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Error("LambdaSkeleton/hook", ex);
        }

        return CallNextHookEx(_hook, code, wParam, lParam);
    }

    /// <summary>The formula being edited up to the caret, and Excel's mode; false when not editing a formula.</summary>
    private static bool TryReadEdit(out string prefix, out short mode)
    {
        prefix = "";
        mode = 0;
        var info = new XlCall.FmlaInfo();
        var rc = XlCall.PenHelper(XlCall.xlGetFmlaInfo, ref info);
        if (rc != 0 || info.wPointMode == 0 || info.lpch == IntPtr.Zero || info.cch <= 0)
            return false;

        // The text before the caret. ExcelDna.IntelliSense reads max(ichCaret, ichLast), but ichLast is
        // the last character shown, so with the caret moved back mid-formula that would read past it
        // and insert the wrong argument's skeleton (PR #522 review). A caret Excel doesn't report does nothing.
        if (info.ichCaret <= 0 || info.ichCaret > info.cch)
            return false;
        var length = info.ichCaret;
        prefix = Marshal.PtrToStringUni(info.lpch, length) ?? "";
        mode = (short)info.wPointMode;
        return prefix.Length > 0 && prefix[0] is '=' or '+' or '-';
    }

    private const ushort VkBack = 0x08;
    private const ushort VkLeft = 0x25;
    private const ushort VkV = 0x56;
    private const ushort VkF2 = 0x71;

    /// <summary>On an STA thread: waits for Ctrl and Shift to come up, then types the edit.</summary>
    private static void Type(LambdaSkeletonEdit edit, short mode, Stopwatch watch)
    {
        // Ctrl+Shift are still held from the key: Ctrl+V with Shift down is another command.
        for (var i = 0; i < 150 && FormulaFixer.AnyModifierDown(); i++)
            Thread.Sleep(20);
        if (FormulaFixer.AnyModifierDown())
        {
            Logger.Info("LambdaSkeleton: a modifier key is still down; nothing inserted");
            Interlocked.Exchange(ref _busy, 0);
            return;
        }

        // Excel in front: any of its windows. Each workbook has its own top-level window, so the
        // handle Excel gave at load matched only that session's first book (v0.2.6 card run).
        GetWindowThreadProcessId(FormulaFixer.GetForegroundWindow(), out var foregroundPid);
        if (foregroundPid != (uint)Process.GetCurrentProcess().Id)
        {
            Logger.Info("LambdaSkeleton: Excel isn't in front; nothing inserted");
            Interlocked.Exchange(ref _busy, 0);
            return;
        }

        string? saved = null;
        try
        {
            if (System.Windows.Clipboard.ContainsText())
                saved = System.Windows.Clipboard.GetText();
        }
        catch (Exception ex)
        {
            Logger.Error("LambdaSkeleton: read clipboard", ex);
        }

        if (!FormulaFixer.SetClipboard(edit.Text))
        {
            Interlocked.Exchange(ref _busy, 0);
            return;
        }

        var inputs = new List<FormulaFixer.Input>();
        if (mode != ModeEdit)
            FormulaFixer.Key(inputs, VkF2); // Enter or Point mode to Edit mode: Left then moves the caret
        for (var i = 0; i < edit.Backspaces; i++)
            FormulaFixer.Key(inputs, VkBack);
        FormulaFixer.Chord(inputs, VkV, VkControl);
        for (var i = 0; i < edit.CaretFromEnd; i++)
            FormulaFixer.Key(inputs, VkLeft);
        FormulaFixer.Send(inputs);
        Interlocked.Exchange(ref _busy, 0); // the next press may come while the clipboard waits
        Logger.Info($"LambdaSkeleton: {edit.FunctionName} {edit.ParameterName} -> {edit.Text} "
                    + $"(mode {mode}, {edit.Backspaces} removed, {watch.ElapsedMilliseconds} ms)");

        // Put the clipboard's text back once Excel has pasted (unless something else changed it).
        Thread.Sleep(1500);
        try
        {
            if (saved is not null && System.Windows.Clipboard.GetText() == edit.Text)
                FormulaFixer.SetClipboard(saved);
        }
        catch (Exception ex)
        {
            Logger.Error("LambdaSkeleton: restore clipboard", ex);
        }
    }

    private static bool IsDown(int vk) => (GetKeyState(vk) & 0x8000) != 0;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int nVirtKey);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
}
