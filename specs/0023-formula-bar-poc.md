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

**Facts found on the way:** folds pass cell *references* (MAP/REDUCE/SCAN/BYROW: `ISREF` TRUE), so stepping binds elements with `INDEX` on the argument, never TOCOL; `LET(a,,…)` accepts an omitted value; MAP over arrays of different shapes broadcasts with #N/A; Excel refuses periods in LET names; Formula2 sometimes auto-closes brackets and sometimes refuses (`=SEQUENCE(3` was refused), so the editor closes them itself.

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

Status: **built** = merged and seen working in real Excel (VM); **built, unproven** = merged and
unit-tested, not yet driven in Excel; **partial** = a narrower version. Minutes are guesses per
engine-heavy round, from Tim's recorded runs (Debug 1.5–9.5 min a level in R4 v3; entry stalls
~92 s over 8 recordings; R1 L13 renaming ~4 min; LET-name typos ~50 s over 8 recordings).

| # | Feature | Status | PR | Why / notes | Minutes saved (guess) |
|---|---|---|---|---|---|
| 1 | Editor surface over the bar | built | #547 | AvalonEdit window on `EXCEL<`; F2 / `=` / click edit with Excel in Ready mode; Enter commits via Formula2; pointing by click and drag (mouse hook) | enabler |
| 2 | Auto-format / indent | built | #549, #554 | Ctrl+Shift+F / M; optional format-on-edit | 0.5–1 (reading long LETs) |
| 3 | Ghost arguments at any depth | built | #553 | zero-length elements, natives + workbook/library/LET LAMBDAs | ~0.3 |
| 4 | Result when a call closes | built | #551 | auto on `)` after 300 ms, also on unfinished formulas | with #5 |
| 5 | Evaluate selection / function name | built | #545, #551 | F9, Ctrl+Click; hidden sheet at the source address; 2–15 ms | 2–5 (replaces F9-and-undo, typed debug cells) |
| 6 | Pin results | built | #551 | pinned `SUM(x)` re-evaluated 45 → 136 after editing `SEQUENCE(3,3)` → `(4,4)` | with #5 |
| 7 | REDUCE stepper | built | #552, #555 | `‹ k / n ›`; step card shows the body's value | 2–6 (biggest measured cost: stepping folds) |
| 8 | SCAN stepper | built | #552, #555 | same engine as REDUCE (proven formulas) | with #7 |
| 9 | MAP stepper | built | #552, #555 | MAP/BYROW/BYCOL/MAKEARRAY too; elements keep cell references | with #7 |
| 10 | Nested steppers | built | #552, #555 | BYROW/SCAN: inner 2/2 at outer 1 = 3, outer 2/2 = 10 | with #7 |
| 11 | Bracket matching | built | #547 | pair highlight, unmatched red | small |
| 12 | Missing argument by name | built | #553 | red "Missing num_digits" / "Too many arguments" | ~0.2 |
| 13 | Rename LET name | built | #554 | Ctrl+Shift+R, scope-aware (inner shadowing untouched) | 1–3 when renaming |
| 14 | Multi-cursor | partial | #554 | Ctrl+D linked editing of whole-token occurrences, pointing replaces all; not true multi-caret | small |
| 15 | Debugger: Steps + breakpoint | built | #552, #555 | Steps table one formula; "first step where result>2" jumped to 2/3; First error | with #7 |
| 16 | Watches | built, partly proven | #552, #555 | engine proven (`hp*10` = 40); tab opens, adding a watch not driven | small |
| 17 | Errors tab / error origin | built | #551, #555 | innermost failing parts, taken branch only; inside a LAMBDA → stepper's first error | 1–5 (the "#VALUE! everywhere" case) |
| 18 | Minimap | built, unproven | #554 | text blocks + viewport, from 9 lines | ~0 |
| 19 | Floating / dockable | built | #547 | Ctrl+Shift+D | ~0 |
| 20 | Code folding | built, unproven | #554 | fold margin seen; folding not driven | small |
| 21 | User LAMBDAs | built | #551, #553 | workbook LAMBDAs evaluate; bare name shows "function"; signatures in ghosts/completion | with #5 |
| 22 | Shown outside edit mode | built | #547 | read-only view follows the selection | small |
| 23 | Dot chaining | built | #549, #554 | `A3:A13.FILTER(B3:B13=1).UNIQUE.SORT` → nested on Enter; names snapshot guards dotted names | unknown (new way to type; needs drilling) |
| 24 | Autocomplete with signatures | built | #553 | non-focus list, LET names first, opens after a 250 ms pause; Tab completes | ~0.5 |
| 25 | Value of a chain link | built | #554 | F9 / Ctrl+Click on a link | with #5 |
| 26 | Chain off a LAMBDA parameter + stepper | built, unproven together | #554, #555 | both parts work; not driven together | with #7 |
| 27 | Transpile on Enter | built | #554 | waits ≤300 ms for this edit's names; without them the edit stays open and says so, and a second Enter writes it as typed | with #23 |
| 28 | Chain ⇄ Expand | built | #549, #554 | Ctrl+Shift+Up proven; Down unit-tested | with #23 |
| 29 | Pipe slot per function | built, unproven in UI | #549 | TEXTJOIN slot 3; REDUCE/SCAN/FIND/SEARCH 2 (our guess); ghost drops the piped argument | with #23 |

## Keys

The overlay's keys after the polish round (#543). The same list is `FormulaBarKeys.All`
(`FormulaBar/Editor/KeySheet.cs`), shown by F1 or Ctrl+Shift+/ in the overlay; change both together.

| Where | Keys | What |
|---|---|---|
| Sheet (Ready, grid focused) | F2 | edit the active cell in the overlay, caret at the end |
| Sheet | `=` | start a new formula in the overlay (`FormulaBarEqualsStartsEdit`) |
| Editing | Enter, Shift+Enter | close open brackets, then Excel's own Enter: it writes, moves and wraps as set in Excel |
| Editing | Tab, Shift+Tab | Excel's: write and move right or left (option `tab`: two spaces); in a list, or inside a LET straight after a name, complete it |
| Editing | Ctrl+Enter, Ctrl+Shift+Enter | Excel's: fill the selection, or an array formula (option `ctrl-enter`: new line) |
| Editing | Alt+Enter | new line, always |
| Editing | Ctrl+Left/Right (+Shift; in Edit mode), Ctrl+Backspace/Delete | by formula token: a name or reference, a number, an operator, a bracket |
| Editing | double-click | select the whole reference or name (`A1:B5`, `Sales[Amount]`) |
| Editing | Ctrl+Shift+A | after a function's name or bracket, write its argument names |
| Editing | Ctrl+S | write, stay on the cell, then save; refused: nothing is saved |
| Editing | Ctrl+W | close the window; an unfinished formula holds it open once, as with the X |
| Editing | Esc | close the result that was asked for, if one is open; else discard the edit |
| Editing | click / drag on cells | pointing: type the reference (see "Pointing" below) |
| Editing | F2, F4 | Enter or Edit mode; cycle the $ signs |
| Sheet, editing | Ctrl+, | options (Ctrl+Shift+O is Excel's: it selects the cells with notes) |
| Editing | Ctrl+Shift+D | float or dock (any time the overlay has focus) |
| Overlay | F1, Ctrl+Shift+/ | key sheet (Esc closes it) |
| List open | Ctrl+Space | open the list (also with it closed) |
| List open | Up, Down, PgUp, PgDn | move |
| List open | Tab | insert the selected item |
| List open | Enter | close the list and commit what's typed; with `accept` on `tab-pick` (Standard) or `tab-enter`, insert an item picked with the arrows; on `tab-enter` also finish a half-typed word |
| List open | click | insert the item |
| List open | Esc | close the list only |
| Results | F9 | show a value: the chain link at the caret, else the selection, else the innermost call, else the whole formula (read-only too). Again: the call around it |
| Results | Ctrl+Z straight after F9 | only close the result: nothing in the text changes. After typing or moving, and the second time, undo as usual |
| Results | Shift+F9 | back to the narrower part |
| Results | Alt+F9 | the other of show and replace (option `f9`). Replace: the selection, or the whole formula, becomes its value |
| Results | Ctrl+Click | the call or name clicked (read-only stays read-only) |
| Results | typing `)` | evaluate the call it closes after 300 ms (only with `auto-results` = `paren`); never by clearing the undo list: then nothing shows, and F9 asks |
| Results | Ctrl+Shift+E | error origin |
| Text | Ctrl+Shift+F, Ctrl+Shift+M | format, minify |
| Text | Ctrl+Shift+R | rename box (its Enter applies, Esc cancels; it has the keyboard, the text keys are off) |
| Text | Ctrl+D | next occurrence (Esc ends; Backspace/Delete act on all) |
| Text | Ctrl+Shift+[, Ctrl+Shift+] | fold, unfold at the caret (read-only too) |
| Text | Ctrl+Shift+Up, Ctrl+Shift+Down | chain, expand (in Edit mode: else they point) |
| Steppers | Alt+Left/Right, Alt+Home/End | step the fold at the caret (previous, next, first, last), also with `steppers` off |
| Debugger | Ctrl+Shift+G | panel; docked, it closes when the edit ends and reopens on the next edit |
| Read-only floating, focused | Enter, F2 / Esc | edit / keyboard back to Excel |

**Order, where keys meet.** Window first (Ctrl+Shift+D, F1, Ctrl+Shift+/, Esc while the key sheet
is open, Ctrl+Shift+G), then the editor (the completion list, then the text commands: F9 on a chain
link, Ctrl+D, Esc ending Ctrl+D), then the text area (the overlay's Enter/Esc/Tab, the results' F9 and
Ctrl+Shift+E, the steppers' Alt+arrows). So Esc closes the key sheet, then the list, then Ctrl+D, then
the result asked for, and only then discards the edit; Enter inserts from the list only as above, and with a dot chain waiting
on the workbook's names (≤300 ms) it commits once they arrive, with the move the Enter asked for.
**Not bound:** Ctrl+Shift+U stays Excel's (grow the bar) when the grid has focus and does nothing in
the overlay; F1 on the grid stays Excel's help. AvalonEdit's own Ctrl+D (delete line) is never
reached while editing (the text commands take Ctrl+D first) and is inert read-only. Mid-edit keys
that reach the grid all go to the overlay, shortcuts too; only Alt (the ribbon's keys) stays Excel's.

## Doubts

- EXCEL.EXE sometimes stayed alive after a scripted Quit. With the polish round's shutdown releases, 3/3 Quit cycles after an evaluation exited when the test script also released its own Range/Pane RCWs; runs where the script held them lingered. Most likely the harness, not the add-in, but not proven on a real PC.

- Undo: an evaluation that needs the hidden sheet clears Excel's undo stack (second pass: most no longer need it).
- Volatile functions recalculate on each evaluation; a protected workbook can't take the sheet.
- The hidden sheet travels with a saved workbook unless removed before save; every evaluation
  marks the workbook changed, and on AutoSave/shared files `__lbeval` syncs too.
- The evaluation runs at the source cell's address on `__lbeval`, so ROW()/COLUMN()/`@` match the
  source cell, but `INDIRECT`/`OFFSET` with text addresses resolve on the hidden sheet.
- A LAMBDA reached through an alias, IF or a defined name shows `#CALC!`, not "function".
- Mid-edit, the ribbon stays live and acts on the selected cell.

## Second pass: good enough to leave on (from 1 Jan 2027)

The bet: make the basics so good that Tim leaves the bar on all day. **It must never be worse than
Excel's own bar.** Order: undo, the basics, results on demand, then steppers and debugger. Where
taste decides, both ways exist behind an option.

### Measured in the VM (1 Jan, Excel 16.0.20827.20000 Beta, ARM64)

| What | Excel's undo list | Marks the workbook changed |
|---|---|---|
| `Range.Formula2 =` anywhere, also a hidden sheet or a hidden add-in workbook | cleared | yes (the evaluator puts `Saved` back) |
| `Worksheet.Evaluate` | kept | sometimes: put `Saved` back |
| `Names.Add` | cleared | yes |
| `Application.OnUndo` after a write | one entry of ours | – |
| F2, paste, Enter with real keys (Excel's own edit) | kept, plus "Typing … in H1" | as any edit |

- **`Worksheet.Evaluate` takes at most 255 characters** (`#VALUE!` above it), returns a Range for a
  reference and arrays for spills, runs fold LAMBDAs, and gives `ROW()` the sheet's active cell. It
  gives `#REF!` for `INDIRECT`, and `#VALUE!` for a bare LAMBDA, a nested array and a syntax error
  (a cell gives `#CALC!` for the first two). `xlfEvaluate` has the same limit and reads `F1` as `#REF!`.
- **Through Excel's edit, paste, don't type.** F2 + Ctrl+V + Enter wrote 293 characters in 71 ms and
  1,093 in 95 ms. The same keys typed one by one took 1.3 s and 10.7 s. An unbalanced formula opens
  Excel's correction dialog, so brackets are closed first. No UI Automation value pattern on the bar.
- The evaluator test add-in can be built without CI: `ExcelDna64.xll` with a `.dna` of C# source.

### Pointing (`FormulaBar/Grid/`, measured in Excel with real keys and clicks, 1 Jan)

Excel stays in Ready mode, so its Enter, Edit and Point modes are rebuilt. What Excel does, and so
what the editor does:

- **Where a reference can go:** after an operator, a comma, `(`, `;`, `{`, `:`, `@` or a space. After
  anything finished (`=A1`, `=SUM(B2:B5`, `=1`) an arrow or a click on the sheet **enters the formula**
  and moves on. F2 twice, Backspace or Delete fix the pointed reference, so the next arrow enters it too.
- Typing `=` starts in Enter mode; F2 or a click in the text goes to Edit. Pointing with the mouse
  from Edit mode leaves it in Enter mode.
- Plain arrows move from the anchor, Shift moves the other corner. `=B11:` then an arrow makes a range.
- On another sheet the arrows start from the first cell in view. After any change of sheet Excel names the
  sheet for the rest of the edit, also the formula's own (`=Sheet1!C3`). A tab click writes `Sheet2!`
  at once; Ctrl+PgDn doesn't.
- **Tables** (Excel's `GenerateTableRefs` option): `Tbl[Qty]`, `Tbl[@Qty]`, and `[@Qty]` or `[Qty]` from
  a cell in the table or just right of it. Two areas with Ctrl are always plain addresses. A block that is
  exactly one spill is `K2#`.
- **F4** changes the cell at the caret (one end of a range), or all in the selection to the state after the
  first one's. Excel then selects it, except at the end of the text.
- Another workbook is absolute: `[Book3]Sheet1!$D$4`. The first click on a window that
  isn't active only brings it to the front, and the edit goes on; the next one points. After a finished
  formula that one enters it, and Excel goes back to the formula's own workbook.
- **Sheet tabs** answer Active Accessibility as page tabs (role 37) under "Sheet Tabs", inside `EXCEL7`.
  The hook asks for the name, swallows the click and shows the sheet through COM.

The editor asks Excel's thread for each pointing key and doesn't wait, unless another key is typed before
the answer: then up to 250 ms. After that typing goes on and the reference is put in its place when it
comes. Enter waits for it, and after 5 s says why nothing was written. An arrow or any other key that acts on
the text (F4, Backspace, Ctrl+Z) waits too, with every key and click after it.

An arrow or a click that enters the formula goes through Excel's own edit like Enter (`FinishKey.Pointed`).
The move is made once the formula is in, then the cell it leads to is read, then the keys typed meanwhile are
played back.

**Clicks keep their place among the keys.** Every press on the sheet during an edit goes behind the keys typed
before it: the editor may have taken a comma and not have put it in yet, and the click would enter the formula
without it. So the gate closes at the click (`GateKeeper.KeepClick`), the editor finishes what it has, and what
is typed from then on waits for the click. The same while keys are kept already (the editor is opening, the
formula is being written, a key waits for Excel). Where the button went is kept too. In its turn a press
points, or, once the edit has ended, selects what Excel's own click or drag would have. One that can't be
done then (a right or double click, Ctrl, a group button, Excel in an edit of its own) is dropped together with
the keys after it: they were meant for where it led. It counts as a missing key: see "No formula with a hole in
it" below. That also stops the arrow or click that would enter the formula. Not stopped: a click in an edit of
Excel's own.

Ctrl+End stops before a hidden last row or column; Ctrl+Shift+End takes it in, so a total counts it.

### Results on demand

- A value shows only when asked for, and goes by itself: in `near` at the next key, in `card` and
  `line` at the next edit; `side` keeps the last 8 and greys the ones from before the last edit. All
  but pins go when the edit ends. `line` has no pins.
- **Excel's habit.** There F9 replaces the text and Ctrl+Z or Esc brings it back. Here F9 changes nothing,
  so the first Ctrl+Z or Esc after it only closes the result (`ResultClosing`), also one still on its
  way ("Working out the value…" after 300 ms); held down, it does no more. A value that came by itself never takes the Esc. Where F9 replaces,
  Ctrl+Z brings the formula back.
- **Undo.** Each evaluation says who wants it (`EvalGate`): the value at the caret is worked out only
  if that is free, whatever the options say; what follows by itself (pins, steps, `)`) never counts as
  the yes to "this would clear Excel's undo list"; only F9 does, pressed while that
  question shows, in every `f9` setting. Alt+Right then waits: it is tapped faster than one reads.
  Outside an edit F9 stays Excel's, and the question is a link to click. A step
  always shows something: its value or that question. A fold's table is nearly always over
  255 characters, so opening the debugger asks once.
- **A value belongs to the text it was asked for.** One still on its way when the text changes is dropped.
- The automatic ones run one at a time and the newest wins. After one over 300 ms, or none within
  10 s, they pause, and say so, until a quick one asked for. A slow pin is never read again by itself.
- Numbers show as Excel's General. A date shows as one only if it must come from cells
  formatted as dates: a reference, or a function that returns part of one range. `IF`, `IFERROR`,
  `VSTACK`, `MAX`, and `XLOOKUP` or `FILTER` with a fallback show the number.
- Replace refuses a part of a formula that doesn't read as a whole, and anything in the body of a
  LAMBDA that runs per step (it has a value for each). It also refuses what can't be typed back: over 8,192 characters, a text over 255, or an error other
  than the seven old ones (Excel refuses `=#CALC!` and `=#SPILL!`, also inside an array).
- A `SCAN` that carries an array makes Excel show its "Nested Arrays" warning bar over the sheet, also
  from the hidden sheet: the Steps table checks with a `REDUCE` first.
- The editor never takes the keyboard from another window of the add-in (the popup, Gather, or the small one
  that catches what is typed until they are up). After that it comes back once the cells have it.
- Outside an edit, a click on the overlay gives the keyboard back to the sheet as the button comes
  up. Only a click in one of the debugger's boxes keeps it, until Enter or Esc.
- WPF refuses a window `Owner` that was never shown: the results' window gets its owner at first show.

### Committing (option `commit`)

- **`excel` (default).** The overlay hands the text to Excel's own edit: clipboard, focus to the
  grid, F2, and once Excel is seen to be editing select all and Ctrl+V. The user's finishing key only
  goes once the text is seen in Excel's edit. Undo, redo, moving and filling are Excel's. The user's clipboard is put back.
- **A commit counts as done only when the cell shows it** (`CommitCheck`). A paste brings nothing while
  another program has the clipboard, and could bring that program's text. So it waits for the clipboard,
  up to 2 s, and pastes again until the text is in the edit; nothing else is ever entered. If the cell
  still doesn't have it after Enter (a macro emptied it, say), or the 2 s are over, the overlay stays
  open with the text and says so, and the keys typed since are dropped.
- **Keys typed meanwhile** are held by a keyboard hook on both threads (`KeyGate`) and played back in
  order. Nothing is sent unless this Excel is in front, or while Alt or Win is down (the user may be
  switching programs). Our own keys carry scan codes no keyboard sends, so the other hooks can tell them apart.
  They are played back only once the window giving the keyboard away has taken every key still waiting
  for it, a key it takes late goes before the others', and they bring their own Shift and Ctrl. If Alt
  or Win seems down for 10 s, its release was lost: what was kept is dropped, the commit ends as
  refused and the keyboard is the user's again.
  What to keep and what to play back is decided in `GateKeeper`, which makes no Windows calls:
  `KeyGateRandomTests` runs it through 6,000 random typings on a model of Windows, and checks that
  every key arrives once, in order and in the right window, and that no modifier stays down. A new rule
  goes in there first. The one exception: keys still on their way when another program comes in front may
  lose their Shift or Ctrl, and until Excel has refused that commit, come after keys typed on coming back.
  Known limit: Ctrl pressed within milliseconds of an AltGr letter can be lost.
  A key kept from Excel isn't swallowed but emptied (`KeyGate.Swallow`): swallowed, Excel's call goes on
  through all waiting presses, past the releases between them, and letters get a Shift that was let go.
  Caps Lock, Num Lock and Scroll Lock are put back to what they were for the first kept key.
  Between our last look at the keyboard and our keys reaching the queue, the user can press Alt, Shift or
  Ctrl: F2 then is Save As (seen after Alt+Tab 20 ms after Enter). So each key of a commit is checked as
  Excel takes it; with a modifier it wasn't meant to have, it and those after it are emptied and only those
  are sent again, for about a second of Excel being ready. Then the commit is refused, with the text kept.
  Keys played back are checked the same way. What can't be closed: another program coming in front in that
  same moment gets keys that were being played back; the log says how many.
  **No formula with a hole in it.** If any typed key was lost, or Excel refused the formula, everything more of
  that burst is dropped as it comes, its Enter too, until the user has paused for half a second. The overlay
  stays open and says how many are gone. The pause counts from the last key or click, and only once Excel's
  thread and the overlay's have both had nothing waiting: a busy Excel can have older keys to come. All ways
  to lose keys go through `GateKeeper.Lose`.
  The open entry stays marked after the pause, until it ends: its first Enter (or Tab, or in Excel's own edit an
  arrow) is kept with a message, and the next one is meant. A second Esc within a burst always gets through.
  With another program in front, kept keys wait, however long, for the cell they were typed for. They are
  given up if the user comes back by clicking or to another workbook window. What is typed in the other
  program is never kept.
  A commit cut short only by another program is finished by writing the cell directly, mostly while the user
  is still away, without moving the selection if it is elsewhere by then. If Excel answered with a dialog, the
  overlay stays open. The click that brings the user back never points.
  The same goes for another workbook of this Excel. Each of a commit's keys is kept from Excel unless the
  formula's own window is in front and has the keyboard as Excel takes it: a paste and Enter would else go
  into the other workbook. Ctrl+Enter fills the cells noted as the commit began, never what is selected by then.
  A commit's F2 is also kept from Excel unless the formula's own cell is active, asked as Excel takes the F2
  (a macro or a click on a tab can have moved it). Never ask for the active cell during an edit: Excel hung.
- **When the overlay doesn't open** for an `=` or F2 it took (not begun within 1 s, not ready
  for the keyboard within 5 s, or unable to get it), the grid gets the keyboard, that key and then the
  rest, and Excel's own edit takes over. Time in which Excel was busy doesn't count. An overlay that
  comes later takes nothing (`Opening`).
- **After a refused formula** the keys typed since Enter are given up only once both threads have
  taken theirs, so that a late one can't end in the formula that is still open.
- **When Excel objects**, its dialog is read and closed, its edit left, and the overlay comes back
  with the text and Excel's reason. Keys typed after that Enter are dropped. A circular reference is
  a warning, not a refusal: its dialog stays for the user. Excel's offer to correct a typo is shown
  as a reason, not applied. Known limit: a validation warning that offers Yes or No is answered No.
- **A message to act on** ("Save again", "close it again"; `Notice`) stays until the next key or click in
  Excel, 10 s at most, counted while Excel is in front; what comes in its first second doesn't count. On a cell where the bar is hidden it shows
  in a strip under Excel's own bar (`NoticeStrip`), which takes no clicks and no keys.
- **A save in Excel with a formula open** (`SaveHold`, in `BeforeSave`): a commit can't finish inside the
  event, so the save is called off once, the formula entered, and the user asked to save again. We don't repeat
  it: Excel doesn't tell its kind, name or format. Only for Ctrl+S in the bar do we save ourselves. A save is
  called off only within a second of a click or key in Excel, never with AutoSave on, with VBA on the
  call stack, or in 32-bit Excel, where the stack can't be read for sure. Another add-in's save right
  after a click looks like the user's.
- **Written directly instead** (`CommitRoute`, logged): option `direct`, separators other than `,`
  and `.`, R1C1, a number in a percent cell, F2 not opening an edit twice (a macro has the key), or no keyboard to be had; for these two the strip says that
  Excel's earlier undo steps are gone. `DirectUndo`
  then offers Ctrl+Z and Ctrl+Y over the bar's own edits, 100 deep. Any other edit ends that list,
  as Excel clears it. An array formula written this way can't be undone.

### Evaluating without touching undo

`SheetEvaluator` uses `Worksheet.Evaluate` when the shortened formula is at most 255 characters and
nothing in it, or in the names it reads, is known to differ: `INDIRECT`, `CELL`, `@`, `[@…]`,
another workbook, an add-in's function; nor does the result hold `#REF!`, `#NAME?`, or a `#VALUE!`
that a cell might show as `#CALC!`. The rest go to the hidden sheet,
under the option `eval-undo`. With `ask` the result is `NeedsConfirm`, and F9 (or
a click, outside an edit) goes ahead; with nothing to undo it doesn't ask.

### Cells it covers (option `show-for`)

With `formulas`, the overlay is there for formula cells and on `=`. A number, text or empty cell
shows Excel's own bar, and F2 is Excel's. A cell filled by a spill shows its anchor's formula in grey
and can't be edited; a legacy array formula is Excel's. The active cell is read by a timer message,
which Windows delivers last, so a held arrow key doesn't wait for it. Known limit: arrow
keys sent with no gap at all (a macro keyboard) can lose some while the overlay is there.

### Typing

- **Typing always wins.** A key changes the text and nothing else. The list, the tip and the markers
  are worked out in one pass after the key is drawn, and no typed character accepts anything: `(`
  used to insert the selected function, which turned `=SUM(` typed fast into whatever was selected.
- **The list opens** on the first letter (`autocomplete` = `instant`), not over a finished cell
  reference, in a string, or on a new LET name. Where a LET's next argument may be a new name or the
  result, it waits for three letters, unless one of the formula's own names fits.
- **Order:** starts with what's typed, then a later word does, then contains it. Within each: the
  formula's own names, then what the formula and the workbook use, then everyday functions.
- **Tables:** inside `[ ]` the columns, `@`, `#Headers` and so on. Arguments with fixed values
  (match_mode, GROUPBY's function) list them with their meanings (`Assist/ArgumentValues.cs`).
- **Long lines wrap** (`wrap`, on in every preset); Up, Down, Home and End go by rows, and the docked
  bar grows with them. A line over 400 characters is drawn by `Editor/LongLineText.cs`, one run per
  colour: the editor's own way took over 100 ms a key at 5,000 characters.
- **The names are read after typing starts:** 60 ms after the editor has the keyboard
  (`EditSettled`), in slices of 8 ms (`Assist/WorkbookNames.cs`), at once if Enter waits for them.
  Sheets and tables come with them; formulas follow, a block of rows at a time, for 40 ms in all.
  While Excel's thread is busy it can't pass on keys it still holds. This makes a changed key order
  rarer; `KeyGate` is what has to rule it out.
- **Before the first edit** the window types once into itself (`WarmUp`), the names are read once, and
  the bar's own code is compiled on a background thread (`Precompile.cs`). Then the first commit's reads
  from Excel are done once ahead (`FormulaBarCommand.WarmUp.cs`), one small step per turn, only while
  Excel is in front with no edit, no dialog, and no key or mouse for 300 ms. Each step makes one or
  two new calls, then come the commit's own methods. They only read properties, from a plain timer and not
  a macro, so the copy border, the clipboard, the undo list and the "changed" mark stay as they are.
  Not warmed, since it would touch something: the clipboard, Excel's own edit, and our undo's offer.
- **Where the time goes:** one log line per commit from the finishing key on, step by step (`StepTimes.cs`).
  The same from F2 or `=` until the editor is open, or the first key kept meanwhile is drawn, but only if that
  took over 500 ms. It counts from when the key was pressed: a busy Excel takes it late.
  "Excel says changed" is the value going in.
- **Two screens:** the list and the tip wait out of sight beside the overlay's own screen, so they have
  its scaling before they're shown (`OverlayGeometry.Waiting`), and open wholly on it (`Inside`). Not tried on two real screens.
- **Protected View:** the bar stays away, and an edit under way waits for its own window.
- **Key trace:** `LAMBDABOSS_KEYTRACE=1`, or `"key-trace": "on"` under `FormulaBar.Changed` in
  settings.json, logs the time from key to drawn text for each edit.

### Options

`FormulaBar/Options/FormulaBarOptions.cs` declares every option once, with its value in the three
presets: **Minimal** (Excel's own bar, with colours), **Standard** and **Everything**. The options
window (Ctrl+, the gear, or right-click) is built from that list. `settings.json` keeps the preset and
only what differs from it. A change applies at once, in an open edit too, except the few the window
marks as counting from the next edit. An option marked `NotYet` is declared but nothing reads it: the
window shows it greyed.

### Look

With the look-and-feel switch on, the bar takes Lambda Boss's look (option `look`; `excel` keeps the
white). `Editor/BarLook.cs` turns the theme's values into the bar's, once per look: an immutable set of
frozen brushes, fonts and sizes. Any text that isn't 4.5 to 1 against everything that can lie behind it is
moved towards white or black until it is. With the switch off, or in the classic look, the set is
`BarLook.Excel`, the values from before. A change reaches the overlay's thread by `BeginInvoke`:
controls follow by resource reference (`FormulaBarTheme.Paint` and `Attach`), and the editor is painted
again in place, so the text, the caret and the undo steps aren't touched. The editor's window never gets
the theme's control templates: a new template there would take the keyboard from an open edit.
