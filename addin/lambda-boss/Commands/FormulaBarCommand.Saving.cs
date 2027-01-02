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

    /// <summary>In BeforeSave: true calls the save off, and it is made once the formula is in. See <see cref="SaveHold" />.</summary>
    private static bool HoldsSave(Excel.Workbook wb, bool asUi)
    {
        try
        {
            var now = Environment.TickCount;
            if (SaveHold.TakeOwnSave(now))
                return false;
            var isOpen = FormulaBarOverlay.GoingInAnyThread
                         || (!FormulaBarOverlay.CommittingAnyThread && FormulaBarOverlay.EditingAnyThread && (FormulaBarOverlay.HasTypedAnyThread || KeyGate.IsOverlayAtKey));
            if (!isOpen || FormulaBarOverlay.EditSourceAnyThread?.Workbook is not { } book || book != wb.Name)
                return false;
            var (autoSaves, byMacro) = (AutoSaves(wb), MacroCaller.IsOnStack());
            if (!SaveHold.Holds(isOpen, autoSaves, byMacro, FormulaBarNative.IsSessionEnding, KeyGate.ExcelActedAt, FormulaBarOverlay.TypedAtAnyThread, now))
            {
                Logger.Info($"FormulaBar: {(autoSaves ? "AutoSave is on" : byMacro ? "a macro saves" : "saved")}: without the formula in the bar");
                if (!autoSaves && !byMacro)
                    Post(o => o.Tell("The workbook was saved without this formula: it isn't in its cell yet."));
                return false;
            }

            Logger.Info("FormulaBar: the workbook is saved during an edit: once the formula is in");
            SaveHold.Ask(book, asUi, now);
            var began = FormulaBarOverlay.BeganAtAnyThread;
            Post(o =>
            {
                // Another edit by now: that one isn't finished.
                if (FormulaBarOverlay.BeganAtAnyThread != began || !o.CommitThenSave())
                    ExcelAsyncUtil.QueueAsMacro(SaveWithoutCommit);
            });
            return true;
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/hold a save", ex);
            return false;
        }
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

    /// <summary>No commit came of it. The edit ended meanwhile: save now. Else it stays open and says why, and the save is off.</summary>
    private static void SaveWithoutCommit()
    {
        if (SaveHold.End() is { } save && !FormulaBarOverlay.EditingAnyThread)
            Save(save);
    }

    /// <summary>The save asked for, now that the formula is in: Excel's own command, with its questions. Macro context.</summary>
    private static void Save(SaveHold.Pending save)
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
            book = (object)((dynamic)books)[save.Workbook];
            active = (object?)app.ActiveWorkbook;
            var hasFile = ((string)((dynamic)book).Path).Length > 0;
            SaveHold.NoteOwnSave(Environment.TickCount);
            if (active is not null && (string)((dynamic)active).Name == save.Workbook)
            {
                bars = (object)app.CommandBars;
                ((dynamic)bars).ExecuteMso(save.AsUi && hasFile ? "FileSaveAs" : "FileSave");
            }
            else if (hasFile && !save.AsUi)
            {
                ((dynamic)book).Save();
            }
            else
            {
                SaveHold.TakeOwnSave(Environment.TickCount);
                Post(o => o.Tell($"The formula is in, but {save.Workbook} isn't saved: save it from its own window."));
            }
        }
        catch (Exception ex)
        {
            SaveHold.TakeOwnSave(Environment.TickCount);
            Logger.Error("FormulaBar/save", ex);
            Post(o => o.Tell("The formula is in, but the workbook couldn't be saved. Save it again."));
        }
        finally
        {
            HiddenSheetEvaluator.Release(bars);
            HiddenSheetEvaluator.Release(active);
            HiddenSheetEvaluator.Release(book);
            HiddenSheetEvaluator.Release(books);
        }
    }

    /// <summary>
    ///     Enter moved on from the cell; Ctrl+S stays on it. Activated, not selected: several selected cells stay selected.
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

    /// <summary>Ctrl+W in the bar. The workbook's BeforeClose holds it for the formula, as it does the X.</summary>
    private static void OnCloseRequested() => ExcelAsyncUtil.QueueAsMacro(() =>
    {
        object? window = null;
        try
        {
            if (!ExcelGate.Allows("closing a window"))
                return;
            window = WindowOf(_editWindow);
            ((dynamic?)window)?.Close();
        }
        catch (COMException ex)
        {
            Logger.Info($"FormulaBar: the window stays open ({ex.Message})"); // held, or the user said Cancel
        }
        catch (Exception ex)
        {
            Logger.Error("FormulaBar/close", ex);
        }
        finally
        {
            HiddenSheetEvaluator.Release(window);
        }
    });

    /// <summary>Whether VBA is what called Excel, so that its event comes from a macro. Excel doesn't say.</summary>
    private static class MacroCaller
    {
        public static bool IsOnStack()
        {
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
