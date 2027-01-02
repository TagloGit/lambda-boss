using System.Runtime.InteropServices;
using ExcelDna.Integration;
using LambdaBoss.Common;
using LambdaBoss.FormulaBar;
using LambdaBoss.FormulaBar.Editor;
using LambdaBoss.FormulaBar.Evaluation;
using LambdaBoss.FormulaBar.Undo;
using Excel = Microsoft.Office.Interop.Excel;

namespace LambdaBoss.Commands;

/// <summary>Saving and Ctrl+W while a formula is open in the bar.</summary>
internal static partial class FormulaBarCommand
{
    private static readonly SaveHold SaveHold = new();

    /// <summary>The workbook we are saving ourselves, while we do. Excel's thread.</summary>
    private static string? _ownSave;

    /// <summary>In BeforeSave: true calls the save off until the formula is in. See <see cref="SaveHold" />.</summary>
    private static bool HoldsSave(Excel.Workbook wb)
    {
        try
        {
            var goingIn = FormulaBarOverlay.GoingInAnyThread;
            var isOpen = goingIn || (!FormulaBarOverlay.CommittingAnyThread && FormulaBarOverlay.EditingAnyThread
                                                                           && (FormulaBarOverlay.HasTypedAnyThread || KeyGate.IsOverlayAtKey));
            if (!isOpen || FormulaBarOverlay.EditSourceAnyThread?.Workbook is not { } book || book != wb.Name || book == _ownSave)
                return false;
            if (AutoSaves(wb))
                return false; // it saves again once the formula is in
            var byMacro = MacroCaller.CanBeCalling();
            if (!SaveHold.Holds(!byMacro && !FormulaBarNative.IsSessionEnding, goingIn, KeyGate.ExcelActedAt, FormulaBarOverlay.TypedAtAnyThread,
                    KeyGate.IsKeyRepeating, Environment.TickCount))
            {
                Logger.Info($"FormulaBar: saved without the formula in the bar{(byMacro ? ", by a macro" : "")}");
                Post(o => o.TellSavedWithout());
                return false;
            }

            Logger.Info("FormulaBar: a save is called off: the formula goes in first");
            var began = FormulaBarOverlay.BeganAtAnyThread;
            Post(o =>
            {
                if (!o.CommitForSave(began))
                    ExcelAsyncUtil.QueueAsMacro(() => TellNotSaved(book));
            });
            return true;
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/hold a save", ex);
            return false;
        }
    }

    /// <summary>The edit a save was called off for ended without its formula (Esc). Its commit would have said so itself.</summary>
    private static void TellNotSaved(string workbook)
    {
        if (SaveHold.End(isIn: false).WasHeld)
            TellToSave("The workbook isn't saved.", workbook);
    }

    /// <summary>"Save again", with the workbook's name when the user has gone to another one. Excel's thread.</summary>
    private static void TellToSave(string why, string workbook)
    {
        object? active = null;
        var isInFront = false;
        try
        {
            active = (object?)((dynamic)_app!).ActiveWorkbook;
            isInFront = active is not null && (string)((dynamic)active).Name == workbook;
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/workbook in front", ex); // then it is named
        }
        finally
        {
            HiddenSheetEvaluator.Release(active);
        }

        Post(o => o.Tell(isInFront ? $"{why} Save again." : $"{why} Save {workbook} again."));
    }

    private static bool AutoSaves(Excel.Workbook wb)
    {
        try
        {
            return (bool)((dynamic)wb).AutoSaveOn;
        }
        catch (Exception ex) when (ex is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            return false; // an Excel without AutoSave
        }
    }

    /// <summary>Ctrl+S in the bar: the formula is in, now a plain save of its workbook. Macro context.</summary>
    private static void Save(string workbook)
    {
        object? books = null;
        object? book = null;
        object? active = null;
        object? bars = null;
        try
        {
            if (!ExcelGate.Allows("a save"))
                return;
            dynamic app = _app!;
            books = (object)app.Workbooks;
            book = (object)((dynamic)books)[workbook];
            _ownSave = workbook;
            if (((string)((dynamic)book).Path).Length > 0 && !(bool)((dynamic)book).ReadOnly)
            {
                ((dynamic)book).Save();
                if (!(bool)((dynamic)book).Saved && !AutoSaves((Excel.Workbook)book))
                    Post(o => o.Tell("The formula is in, but the workbook isn't saved. Save it again."));
                return;
            }

            // Excel asks for a name: its own command, which takes the workbook in front.
            active = (object?)app.ActiveWorkbook;
            if (active is null || (string)((dynamic)active).Name != workbook)
            {
                Post(o => o.Tell($"The formula is in, but {workbook} isn't saved: save it from its own window."));
                return;
            }

            bars = (object)app.CommandBars;
            ((dynamic)bars).ExecuteMso("FileSave");
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/save", ex);
            Post(o => o.Tell("The formula is in, but the workbook couldn't be saved. Save it again."));
        }
        finally
        {
            _ownSave = null;
            HiddenSheetEvaluator.Release(bars);
            HiddenSheetEvaluator.Release(active);
            HiddenSheetEvaluator.Release(book);
            HiddenSheetEvaluator.Release(books);
        }
    }

    /// <summary>
    ///     Enter moved on from the cell; a save stays on it. Activated, not selected: several selected cells stay selected.
    /// </summary>
    private static void BackToWrittenCell(SourceCell source)
    {
        object? cell = null;
        try
        {
            cell = (object?)Resolve(source);
            if (cell is null)
                return;
            var window = OwnWindow(cell, out bool isActive);
            if (isActive && window == _editWindow && OtherWorkbookInFront(cell) is null)
                ((dynamic)cell).Activate();
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/back to the cell", ex);
        }
        finally
        {
            HiddenSheetEvaluator.Release(cell);
        }
    }

    /// <summary>Ctrl+W in the bar: closes the edit's window, unless the formula holds it, as it does the X.</summary>
    private static void OnCloseRequested()
    {
        var pressedAt = Environment.TickCount;
        ExcelAsyncUtil.QueueAsMacro(() =>
        {
            object? window = null;
            object? book = null;
            try
            {
                if (!ExcelGate.Allows("closing a window") || CloseHold.IsTooSoon(pressedAt))
                    return;
                window = WindowOf(_editWindow);
                if (window is null || new IntPtr((int)((dynamic)window).Hwnd) != FormulaBarNative.TopLevelOf(_editWindow))
                {
                    Logger.Info("FormulaBar: Ctrl+W: the edit's window isn't found");
                    return;
                }

                // Asked here as well: Excel has no event for one of several windows.
                book = (object?)((dynamic)window).Parent;
                if (book is not Excel.Workbook wb || !HoldsClose(wb))
                    ((dynamic)window).Close();
            }
            catch (COMException ex)
            {
                Logger.Info($"FormulaBar: the window stays open ({ex.Message})"); // the user said Cancel
            }
            catch (Exception ex)
            {
                Logger.Error("FormulaBar/close", ex);
            }
            finally
            {
                HiddenSheetEvaluator.Release(book);
                HiddenSheetEvaluator.Release(window);
            }
        });
    }

    /// <summary>Whether VBA is what called Excel, so that its event comes from a macro. Excel doesn't say.</summary>
    private static class MacroCaller
    {
        /// <summary>In 32-bit Excel the stack can't be read for sure: there it always can be.</summary>
        public static bool CanBeCalling()
        {
            if (IntPtr.Size == 4)
                return true;
            var vba = GetModuleHandle("VBE7.DLL");
            if (vba == IntPtr.Zero)
                return false; // no macro has run yet
            var frames = new IntPtr[1000];
            var count = RtlCaptureStackBackTrace(0, (uint)frames.Length, frames, IntPtr.Zero);
            for (var i = 0; i < count; i++)
                if (RtlPcToFileHeader(frames[i], out var module) != IntPtr.Zero && module == vba)
                    return true;
            return false;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string name);

        [DllImport("kernel32.dll")]
        private static extern ushort RtlCaptureStackBackTrace(uint skip, uint count, [Out] IntPtr[] frames, IntPtr hash);

        [DllImport("kernel32.dll")]
        private static extern IntPtr RtlPcToFileHeader(IntPtr address, out IntPtr module);
    }
}
