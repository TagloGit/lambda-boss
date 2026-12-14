# 0023 — Formula bar POC (epic #543)

The lead's record for `epic/formula-bar-poc`. A proof of concept: replicate as many of the 29
features in excel-esports `analysis/formula-bar-addin.md` as we can, behind the Labs switch
`formulabar`, so Tim can keep or prune them. Speed under the clock is the measure; polish is not.
The epic does not merge to develop until Tim picks what stays.

A successor lead resumes from this file, the issue (#543) and the epic's PRs.

## Architecture findings (VM probes, 14 Dec 2026, Excel 16.0.20808.20006 Beta, ARM64)

**P1 — the formula bar window.** The bar's text area is a direct child of `XLMAIN` with class
`EXCEL<` (at 1602 px wide: `(220,179)-(1602,220)`). The Name Box and ✗ ✓ fx sit in the sibling
`EXCEL;` (`(0,179)-(220,220)`), the sheet in `XLDESK` > `EXCEL7`. So an overlay sized to the
`EXCEL<` rect covers the text area and leaves the Name Box and ✗ ✓ fx native, as the competitor's
does. Its rect is polled (the bar grows with Ctrl+Shift+U and moves with the ribbon).

**P2 — hidden-sheet evaluation.** A very hidden sheet (`xlSheetVeryHidden`) added to the user's
workbook, one cell written with `Formula2` and read back (`HasSpill` → `SpillingToRange.Value2`):
- first write 90 ms (sheet add 170 ms, once); after that **0–16 ms** per expression, from COM
  out of process, so in-process is faster still;
- `=LET(x,SEQUENCE(3,3),y,x*2,y)` → 3×3; `=LET(x,SEQUENCE(3,3),SUM(x))*2` → 90; a qualified
  reference `Sheet1!$A$1*10` → 50; errors come back as Int32 codes (`#DIV/0!` = -2146826281,
  `#CALC!` = -2146826238); `Range.Text` gives the display text;
- a bare `LAMBDA(x,x+1)` → `#CALC!`, as Excel shows it: the evaluator must say "a function" for
  LAMBDA-valued sub-expressions rather than show `#CALC!`;
- **`Formula2` auto-corrects:** `=TEXT("a","b"` (unbalanced) was accepted and fixed. The
  evaluator must check balance itself and refuse, or it will evaluate something the user didn't
  write;
- this probe workbook was under calculation version 2 (MAP returning an array → `#CALC!`). A
  hidden sheet in the same workbook shares its calc version, so v2/v3 need nothing special.

**P3 — edit mode.** Excel refuses COM and XLL calls in its own edit mode. The POC's answer is to
**never be in Excel's edit mode while editing in the overlay**: the overlay is our own WPF editor
that holds the text; Excel stays in Ready mode, so evaluation through `QueueAsMacro` + the hidden
sheet works at any time. Enter writes the cell with `Formula2`; Esc discards. The costs:
- Excel's own range colouring and point-to-select don't run. Pointing is emulated: while the
  overlay is editing, a click on a cell (SheetSelectionChange) inserts its reference at the
  caret, as a reference would be typed;
- the competitor mirrors text into Excel's edit line instead (inferred from the range colours in
  his video). We may try that later; it doesn't change the evaluator.
- every COM write clears Excel's undo stack: an evaluation does too (doubt, below).

**Editor component: AvalonEdit** (ICSharpCode.AvalonEdit, MIT, targets net462+), not Monaco in
WebView2. Reasons: pure managed, packs into the XLL like the other references, no browser runtime
or JS bundle in Excel's process, and the whole codebase is WPF. It gives syntax colouring, line
numbers, current-line highlight, folding, a completion window and inline UI elements (for result
grids and steppers). It lacks multi-cursor and a minimap: multi-cursor (#14) is built as
"select every occurrence and type over them" with Ctrl+D; the minimap as a scaled visual of the
text.

## Build loop

- The Mac compiles (`dotnet build addin/lambda-boss.Tests/lambda-boss.Tests.csproj -m:2
  -p:RunExcelDnaBuild=false -p:RunExcelDnaPack=false`), but has no runtime for net48 tests or the
  pack. CI builds, tests and packs every PR into `epic/**` (~2–6 min) and keeps the XLL two days
  (`lambda-boss-xll` artifact).
- VM proof under VM-LOCK, released between runs (another lead shares the VM).
- Builds for Tim: `~/Repositories/wt/lb-543-out/` (xll + how-to); the director copies them on.

## Plan (order that unlocks most)

1. Evaluator core: sub-expression → LET-scoped, sheet-qualified formula → hidden sheet → grid.
2. Editor surface over the bar (#1, #11, #19, #22): shows the active cell's formula, edits it,
   Enter commits.
3. Results in the editor (#4, #5, #6, #21, #25): select or click a call → value grid; pin.
4. Format, folding, rename, Ctrl+D (#2, #20, #13, #14), minimap (#18).
5. Ghost arguments, missing argument by name, autocomplete (#3, #12, #24).
6. Fold steppers and the debugger panel (#7–#10, #15–#17, #26).
7. Dot chaining (#23, #27–#29).

## Feature table

| # | Feature | Status | PR | Why / notes | Minutes saved (guess) |
|---|---|---|---|---|---|
| — | (filled in as PRs merge) | | | | |

## Doubts

- Undo: every evaluation is a COM write and clears Excel's undo stack.
- Volatile functions recalculate on each evaluation; a protected workbook can't take the sheet.
- The hidden sheet travels with a saved workbook unless removed before save; every evaluation
  marks the workbook changed, and on AutoSave/shared files `__lbeval` syncs too.
- The evaluation runs at the source cell's address on `__lbeval`, so ROW()/COLUMN()/`@` match the
  source cell, but `INDIRECT`/`OFFSET` with text addresses resolve on the hidden sheet.
- A LAMBDA reached through an alias, IF or a defined name shows `#CALC!`, not "function".
- Mid-edit, Ctrl shortcuts (Ctrl+V/X/Z) still reach Excel if the grid gets focus; the ribbon
  stays live and acts on the selected cell.
