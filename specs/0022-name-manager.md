# 0022: Names under the clock

For Tim's approval (lambda-boss#536). Tim, 14 Dec 2026: "the name manager is a constant pain".
Nothing here is built until this spec is approved. Everything ships behind one Labs switch,
`names`, and is proved in the VM (Beta Channel, build 16.0.20802.20000+).

## Why

In a MEWC case, names are made, re-pointed and renamed all the time: the map is `mp`, a lookup
table is `drivLU`, a flattened column is `Ad`, a step is a named LAMBDA. Excel gives three ways
in, and each is slow or unsafe under the clock:

- **The Name Box** is fast (select, click, type, Enter) and how top players and Tim make nearly
  every name: seen in about 46 video logs (`mp`, `yd`, `ydMult`, `sq`, `rtm`, Tim's `mpScent`,
  `fareIds`). It always writes a **fixed** range. Selecting a spill and naming it gives
  `=$A$1:$A$250`, not `=$A$1#`, so the name goes stale the moment the spill grows.
- **Name Manager (Ctrl+F3)** is a modal dialog with a one-line Refers To box. Players open it to
  find a name, to extend a range (24 Hours of Le MEWC 14:03 and 18:02, `drivLU`) or to fix one
  (Tim, Airplane Battleship 04:57 and 05:56, scrolling for the map's name). It doesn't open on a
  protected sheet (DESIGN-NOTES, 5 Nov).
- **Rename** exists only inside Name Manager's Edit dialog. LET names can't be renamed at all
  outside lambda-boss's own dialogs.

**The one timed loss is a short fixed name** (seen): Monday Morning Quarterback L6, 3.95 of 8.1
minutes. `downs`, a Table column named as a fixed range, stopped at E251 instead of covering the
column; Tim fixed it in Name Manager and went back to `j[Down]`. His note: "I should have just
stuck to using normal j[columnname] table references" (`excel-esports/analysis/tim-slips.md`).
R1 L13's ~4-minute fix included one LET rename (`calc2` → `mask`) among other edits
(`tim-slips.md`), so it doesn't price rename on its own. Beyond that, the evidence on how much
Name Manager costs is thin: it shows up as 5–10 s visits in the logs. Tim's own report is the main
source, and the frequency (every case, many names) is what makes it worth building.

## Survey: what exists

| Tool | Worth copying | Missing for us |
|---|---|---|
| **Native Name Manager** | Rename updates formulas and other names (names are stored by index in parsed formulas) | Modal; one-line Refers To; nothing spill-aware; no rename outside Edit; hidden and VBA names not shown; won't open on a protected sheet |
| **JKP Name Manager** (jkp-ads.com, v4.5) | Where-used; filters (unused, errors, hidden, LAMBDA, text); batch edit applied in one pass; rename that also follows VBA and Power Query; no 240-character Refers To limit; GoTo | Still a modal form, opened by Ctrl+Shift+N; no keyboard-first create; nothing for spills |
| **Excel Labs AFE** | Names as code: a real multi-line editor with formatting for LAMBDAs, modules | A web task pane, slow to open and blocked by some tenants; no rename or refactor found; low activity, possibly retired (one unconfirmed source) |
| **Kutools, FXL Manager Pro** | A persistent side panel to filter and jump (Kutools); rename names and tables (FXL) | Commercial; nothing spill-aware |
| **Excel Beta / 2024–26 builds** | Tables can be named as they're created (Oct 2026) | No new Name Manager, names pane or spill-aware Define Name found |
| **Competitor formula-bar add-in** (`excel-esports/analysis/formula-bar-addin.md`) | Ctrl+Shift+R renames a LET variable everywhere, inline box (seen, V1 1:14) | No defined-name features at all |

**The gap nobody fills:** keyboard-first, spill-aware creation and a rename that works from where
you are. Where-used, filters and a proper editor are well-trodden and come second.

## The jobs, ranked by time saved under the clock

Cost scale (as in the formula-bar analysis): S ≈ a day, M ≈ 2–4 days, L ≈ 1–2 weeks of agent build
to a reviewed Labs release.

| # | Job | Evidence | Worth | Cost |
|---|---|---|---|---|
| 1 | **Name the selection the right way**: a spill as `=$A$1#`, a whole Table column as `=j[Down]`, else the fixed range with a warning when it stops short | Every case, many names; the 3.95-min `downs` loss (the Table rule and the stops-short warning) | High | S |
| 2 | **Fix names the Name Box made**: a fixed range that is exactly a spill or Table column becomes dynamic | Same frequency; keeps the Name Box habit. Would have caught `downs` only if it was the whole column when named | High | S |
| 3 | **Rename a name, every reference following**: defined names workbook-wide, LET names in the formula | Tim's ask; frequency. No timed loss isolates it | High | M (a scope-aware LET renamer is new work) |
| 4 | **Find a name and edit what it refers to**, fast, with a real editor for LAMBDAs | Le MEWC, Airplane Battleship, Tim's `moveRobot` re-definition | Medium-high | M |
| 5 | **Re-point a name to the selection** (extend `drivLU` by a column) | Le MEWC 14:03, 18:02 | Medium | S (in 4) |
| 6 | **Go to a name** | Airplane Battleship | Low-medium (the Name Box drop-down does it) | S (in 4) |
| 7 | Where used; unused and error filters; delete | JKP's core; not seen under the clock | Low under the clock, useful in practice | S (in 4) |
| 8 | Change scope (workbook ↔ sheet) | Not seen | Low | S, phase 3 |

Not jobs: paste a name (F3; AutoComplete does it), create from labels (Ctrl+Shift+F3; seen once,
on the ribbon), naming conventions.

## Shortcut-first or a new window

**Recommendation: shortcuts first, one window second.** Jobs 1–3 are one key and a name: a window
would add steps, not remove them. Jobs 4–7 are a list problem, and a list wants a window. The
window reuses the popup's patterns (a WPF window on the add-in's STA thread, `WindowPositioner`,
`FuzzyMatcher`, `DebouncedAction`, keys for everything), not native Name Manager's layout.

### Keys

| Key | Action | Excel's own use | lambda-boss's own use |
|---|---|---|---|
| **Ctrl+Shift+N** | Name the selection (job 1) | None on Windows (checked against Excel's shortcut list; to re-check in the Beta build) | None. JKP Name Manager uses it; Tim doesn't run JKP |
| **Ctrl+Shift+R** | Rename the name at hand (job 3) | None on Windows (Ctrl+R is Fill Right) | None. Matches the competitor's LET rename |
| **Ctrl+F3** | Open the Names window (jobs 4–7) | Native Name Manager | None |
| — | Name Box guard (job 2) | — | No key: a watcher |

Existing lambda-boss keys, from `Settings.cs` and `ShortcutKey`: Ctrl+Shift+J (popup; LAMBDA
skeleton mid-edit) and Ctrl+Shift+C (Check Formula). No clash. All three keys are settings in OnKey
form (`NameSelectionShortcut`, `RenameShortcut`, `NamesWindowShortcut`), parsed by `ShortcutKey`
(which already takes `{F3}`). Taking **Ctrl+F3** replaces native Name Manager while the switch is
on; the window's **Alt+N** opens the native dialog, so nothing is lost. The keys register and
unregister live when the switch or a key setting changes (the `SettingsSaved` pattern Check
Formula uses for its switch), so turning `names` off gives Ctrl+F3 back to Excel at once, with no
restart. The popup gets the three
as commands too (`Name`, `Rename`, `Names`), so they're reachable from Ctrl+Shift+J.

## Each job

### 1. Name the selection (Ctrl+Shift+N)

**What Tim sees.** He selects a range (or just the spill's anchor) and presses Ctrl+Shift+N. A
small box opens at the cell: the name, pre-filled from the label above (or left of) the selection
and already selected, and under it the reference it will get:

```
 ┌ Name ─────────────────────┐
 │ downs                      │
 │ = j[Down]   (Table column) │
 └ Enter: define · Tab: fixed ┘
```

Enter defines it; Esc cancels; **Tab** cycles the reference form (dynamic ↔ fixed) when there's a
choice. The reference rules, first match wins:

| Selection | Reference |
|---|---|
| A spill anchor alone, or exactly a spill's rectangle | `=Sheet!$A$1#` |
| A whole Table column's data body | `=Table[Column]` |
| A whole Table column, header and body | `=Table[[#All],[Column]]` |
| A whole Table's data body | `=Table` |
| Anything else | `=Sheet!$A$1:$B$9`, as the Name Box writes it |

A selection partly inside a spill or Table, or a column that stops short of its data (the `downs`
case: the column below the selection is not empty), gets a one-line warning in the box: "E252:E400
below isn't in the name."

**Edge cases.**
- **Name taken**: the box says so and what it refers to; Enter offers **Replace** (re-points it:
  job 5) rather than failing.
- **Invalid names**: `ExcelNameValidator` (the defined-name validator, not Gather's LET one) live,
  plus `t` and `n`, which Excel takes as `T()` and `N()` when called (lambda-boss#509). The label
  ladder makes LET-style names, which are always valid defined names.
- **Scope**: workbook by default. **Ctrl+Enter** defines it on the active sheet instead.
- **Several areas** (Ctrl-selected): fixed reference only, no dynamic form.
- **Protected sheet**: `Names.Add` works through COM where the dialog won't open (to prove in
  the VM). Protected workbook structure: refused with Excel's message.
- **Undo**: the add-in's writes clear Excel's undo stack (see "Phase 1 probe results"). The
  box's action is one step in the add-in's own name undo (below).

**How it's built.** OnKey command (Ready mode only; a selection is a Ready-mode thing). Reads
`Selection`, `Range.SpillParent` / `SpillingToRange` on the anchor (the probe spec 0010 proved),
`Range.ListObject` and its `ListColumns(i).DataBodyRange` for Tables. A column of several cells
takes its heading, whether selected with it or up to six rows above it past blanks and numbers, and never
the cell to its left. The label comes from
Gather's naming ladder (`GatherNameValidator`, `LetNameSanitizer`). Writes with
`Workbook.Names.Add(Name, RefersTo)` (or `Worksheet.Names.Add` for sheet scope). The box is a
borderless WPF window on the popup's thread, placed by `WindowPositioner` at the cell.

### 2. The Name Box guard (no key)

**What Tim sees.** He names a selected spill in the Name Box the way he always has. On his next
click or keystroke that moves the selection, the name is rewritten to `=$A$1#` and the status bar
says `downs → =Case!$E$2# (was $E$2:$E$251)`. A Table column's whole data body becomes `=j[Down]`
the same way. Anything else is left as it was.

**Undo.** Settled by Tim (decision 2: rewrite silently) and by the probe: on the Beta build a
`Name.RefersTo` write is itself one undo step and keeps Excel's stack, so Ctrl+Z after a rewrite
puts the fixed range back from outside Excel, but from inside the add-in the write clears undo
(see "Phase 1 probe results"). Tim accepted that; `Names: undo` reverses a rewrite.

**Edge cases.**
- **Only the Name Box's signature is acted on**: a *new* name whose RefersTo equals the current
  selection's address. Names made in Name Manager, by VBA or by the library loader don't match it
  and are never touched, so a range typed deliberately stays fixed. A LAMBDA or constant RefersTo
  never matches.
- **Only an exact match** is rewritten: the fixed range must be exactly the spill's rectangle (or
  the Table column's body) at that moment. A name that covers part of a spill, or a column that
  stops short of its data (the `downs` case), gets the status-bar warning only.
- **A deliberate Name Box range** that happens to equal a spill: rare; the rewrite is one step in
  the add-in's name undo, and a setting turns the guard off.

**How it's built.** The Name Box fires no event. A `SheetSelectionChange` handler compares
`Workbook.Names.Count` with the last count for that workbook (one COM read, microseconds
in-process; the baseline is kept per workbook so switching workbooks doesn't look like new names).
When it rises, it diffs a name → RefersTo snapshot to find the new names and applies job 1's rules.
That snapshot is new: Check Formula's (`CheckFormulaCommand.WorkbookNames`) holds names without
RefersTo, refreshes on a 5 s timer and runs only with its own switch on; its count-key trick
(`KeyOf`) can be reused. To prove in the VM: that selection change fires after a Name Box define,
what `RefersTo` the Name Box writes for a spill selection, and whether the define clears undo.

### 3. Rename (Ctrl+Shift+R)

**What Tim sees.** One key, a box seeded with the current name, type the new one, Enter. What it
renames is "the name at hand", first match wins:

1. **Mid-edit, the caret on a name** (a LET name or a defined name in the formula being typed):
   that name. Phase 3.
2. **Ready mode**: a pick list of the active cell's LET names, the defined names its formula
   reads, and the names whose range covers the active cell (so a spill anchor named `mp`, whose
   formula reads other names, still offers `mp`), covering names first. Filtered as he types; one
   candidate skips the list.
3. **Nothing in the active cell or covering it**: a filter list of all names in the same box (a
   small list that ships in phase 1; from phase 2 the Names window takes this over).

The box shows what will change before Enter: "`mp` → `map`: 14 formulas on 3 sheets, 2 names, 1
conditional format".

**A LET name** is renamed in that one formula and written back with `Formula2`. This needs a
**new, scope-aware renamer** over the `FormulaParser` tree. `LetToLambdaBuilder.ApplyRenames` is
not enough: it renames every whole-token match anywhere in the text, so renaming the outer `x` in
`=x+LET(x,1,x)` would also hit a defined name `x` outside the LET, and an inner
`MAP(a, LAMBDA(x, …))` parameter. The new renamer renames the binding and only the uses it
binds: not a shadowing inner LET name or LAMBDA parameter, not a same-spelled defined name outside
its scope. `StateStepParser.InnerNames` is a start; `ApplyRenames`' rules for built-in calls and
`[x]` optional parameters carry over. Mid-edit (phase 3), the new text goes back into the edit
the way Check Formula's fixes do (`FormulaFixer.PasteIntoEdit`: Ctrl+End, Ctrl+Shift+Home, paste,
caret restored), so Tim stays in Edit mode.

**A defined name** is renamed workbook-wide by setting `Name.Name` through COM, which is what
native Name Manager does: Excel rewrites every parsed reference itself.

**Edge cases.**
- **What Excel follows** (to prove in the VM, one probe workbook): cell formulas on every sheet,
  other names' RefersTo (including LAMBDA bodies that call it), conditional formatting, data
  validation, chart series. Expected yes for all, because they hold parsed tokens.
- **What Excel doesn't follow**, and the add-in reports instead of fixing: names inside strings
  (`INDIRECT("mp")`), VBA, Power Query. The box lists the count ("2 INDIRECT strings mention
  `mp`"), found by a text scan.
- **Capture**: renaming `x` to `y` where a formula reads `x` inside `LET(y, …, x+y)` would make
  that `x` read the LET's `y`. Before renaming, the add-in parses every formula that reads the
  name (`FormulaParser`, one `Formula2` array read per sheet's used range) and refuses with the
  cells listed if the new name is a LET name or LAMBDA parameter in scope there. Whether Excel
  itself guards this is a VM question; the check runs either way.
- **Sheet-scoped names**: renaming `Sheet1!mp` renames that one; a workbook `mp` of the same name
  is untouched. The box shows the scope.
- **Collisions, defined name**: an existing name at that scope, a function name (native or a
  loaded library LAMBDA: the hints catalogue), a cell-like name. Refused with the reason.
- **Collisions, LET name**: the new name is already a LET name or LAMBDA parameter in scope; it
  is a defined name the formula reads (the rename would capture it); it is cell-like or a function
  name. Refused with the reason.
- **Library LAMBDAs** (comment stamped `[LambdaBoss]`): renaming breaks the link that library
  refresh uses. The box warns; Enter goes ahead.
- **Undo**: one step in the add-in's name undo (rename back).

**How it's built.** OnKey in Ready mode; mid-edit through a keyboard hook, as Check Formula and the
LAMBDA skeleton do (`xlGetFmlaInfo` gives the text and caret). Mid-edit rename of a *defined*
name has to leave Edit mode to call COM, then put the edit back with the name replaced: phase 3.

### 4–7. The Names window (Ctrl+F3)

**What Tim sees.** A keyboard-first list, opened beside the active cell:

```
 ┌ Names ─────────────────────────────── mp│ ─┐
 │ mp       =Case!$B$3#           20×20  wb  │
 │ mpTop    =Case!$B$2:$U$2        1×20  wb  │
 │ mpScent  =LAMBDA(c, …)          λ     wb  │
 │ map_old  =#REF!                 err   wb  │
 └ Enter edit · F2 rename · Ctrl+G go · Del ┘
```

- **Typing filters** (fuzzy, `FuzzyMatcher`). **Tab** cycles a kind filter: all, LAMBDAs, spills,
  errors, unused. Columns: name, RefersTo, size or kind, scope. Hidden names shown dimmed; system
  names (`_xlnm.*`, `_FilterDatabase`, `_xlpm.*`) left out.
- **Enter**: edit the RefersTo in a multi-line box. A LAMBDA or LET is laid out by
  `FormulaFormatter` for reading and written back on one line. No 240-character dialog limit: COM
  takes long RefersTo values (`LambdaLoader` writes long LAMBDAs today), up to Excel's
  8,192-character formula cap. **Ctrl+Enter** applies.
- **Ctrl+R**: re-point the name to the current Excel selection (job 5), spill- and Table-aware as in
  job 1.
- **F2**: rename (job 3). **Ctrl+G**: go to it and close. **Del**: delete, showing where it's used
  first. **Ctrl+U**: where used (cells, names, CF, DV), each entry a go-to.
- **Alt+N**: native Name Manager.
- **Esc** closes. Non-modal like the popup: Tim can click into the sheet and the window stays until
  Esc or Ctrl+F3 again.

**Edge cases.** Sizes come from `Name.RefersToRange` for range names (a spill's `#` included),
read against the name's own scope. Formula names (`=FILTER(…)`, constants) and LAMBDAs are shown
unevaluated: `Application.Evaluate` can be slow or volatile and resolves sheet-scoped and relative
names against the active sheet. External links shown, not evaluated. A workbook with
thousands of names (not a case workbook) is listed lazily. Every write is one step in the name
undo. A name whose RefersTo is edited to something Excel rejects keeps its old value and shows
Excel's message.

**How it's built.** A new `NamesWindow` (WPF) on the popup's STA thread; reads `Workbook.Names`
once on open (like Refactor's snapshot) and after each write. Where-used: one `Formula2` array read
per sheet's used range, tokenised by `FormulaParser`, plus `FormatConditions` and `Validation` on
the cells that have them (`SpecialCells(xlCellTypeAllFormatConditions /
xlCellTypeAllValidation)`). All COM on Excel's thread through `ExcelAsyncUtil.QueueAsMacro`.

### 8. Scope (phase 3)

Excel has no "change scope": the add-in would add the name at the new scope and delete the old,
and formulas on other sheets that read a now sheet-scoped name break. The window would show those
cells and refuse unless there are none. Low value; last.

### The add-in's name undo

The add-in's writes clear Excel's undo stack (see "Phase 1 probe results"), so Ctrl+Z after any
of the above undoes nothing of Excel's.
The add-in keeps its own list of name operations this session (define, re-point, rename, delete,
guard rewrite) with the before state. **Ctrl+Z inside the box or window**, and a `Names: undo`
popup command, reverses the last one. In phase 1 the naming box closes on Enter and the guard has
no window, so the popup command (Ctrl+Shift+J, `undo`, Enter) is the way back until phase 2's
window. Excel's undo of cell edits is unchanged except as the guard section says.

## The plan

All behind the Labs switch `names` ("Names: Ctrl+Shift+N, Ctrl+Shift+R, Ctrl+F3"). Each phase is
proved in the VM (Beta Channel) on a probe workbook before it merges, and measured on a recorded
rep: names made per case and seconds per name, against the Name Box.

1. **Phase 1 — make names right (S+S+M, about 1–1.5 weeks).** Ctrl+Shift+N, the Name Box guard,
   Ctrl+Shift+R in Ready mode (LET names in the active cell with the new scope-aware renamer;
   defined names, workbook-wide, with the capture check and the where-it-follows report), the
   small all-names filter list in the rename box, the name undo. First PR is the VM probe: what
   the Name Box writes for a spill, selection change after a Name Box define, whether a Name Box
   define clears Excel's undo, what `Name.Name` follows (CF, DV, charts, names, LAMBDA bodies, LET
   capture), COM names on a protected sheet, and that Ctrl+Shift+N and Ctrl+Shift+R are free in
   the Beta build.
2. **Phase 2 — the Names window (M).** Ctrl+F3, filter, edit with the formatter, re-point, go to,
   delete, where used.
3. **Phase 3 — the rest (S each).** Rename mid-edit (LET names first, then defined names), scope
   change, batch edit in the window.

Phase 1 is the bet: if Tim's names are right first time and renames are one key, the window
matters less. Ship it, use it for a week of reps, then decide on phase 2.

## Tests

Pure parts in `lambda-boss.Tests`, no Excel: the reference rules (spill, Table column, Table,
fixed, partial-coverage warnings) against a stub selection; the label-to-name ladder; the
scope-aware LET renamer (a shadowing inner LET, an inner LAMBDA parameter, a same-spelled defined
name outside the LET, optional `[x]` parameters, built-in calls); the capture
check over parsed formulas; the collision rules; the undo list. In the AddinTests harness and the
VM: each COM behaviour in the phase 1 probe, kept as a regression guard as spec 0010's spill probe
was; then each key end to end on a case workbook.

## Defaults Tim can reverse

- **Ctrl+Shift+N, Ctrl+Shift+R, Ctrl+F3.** All three are settings.
- **Ctrl+F3 opens the add-in's window**, not native Name Manager, while the switch is on.
- **The guard rewrites silently** (status-bar note) rather than asking, if the probe shows a Name
  Box define already clears undo; otherwise it nudges and Ctrl+Shift+N applies.
- **Dynamic reference first** in the naming box; Tab for fixed.
- **Workbook scope** by default; Ctrl+Enter for the sheet.
- **A Table column is named by structured reference** (`=j[Down]`), not its range.

## Phase 1 probe results (14 Dec 2026)

Excel Beta Channel, build 16.0.20808.20006, in the VM, no add-in loaded. Scripts and how to
run them: `scripts/vm-probes/0022-names/`.

Every result below drives Excel from outside, by COM from PowerShell, except the last two rows,
which come from PR A's build (lambda-boss#548) running inside Excel. **The undo results differ:
a `RefersTo` write made from inside the add-in (a queued macro) clears Excel's undo stack**,
though the same write from outside is an undo step.

| Question | Result |
|---|---|
| What the Name Box writes for a selected spill | `=Case!$A$1:$A$10`, fixed (seen). The anchor alone: `=Case!$A$1` |
| …for a Table column's data body | **`=j[Down]`** already (seen); with the header, `=j[[#All],[Down]]`. The Name Box is Table-aware, so the guard needs no Table rule |
| Is a Name Box define on Excel's undo stack | **Yes**: Ctrl+Z removes the name (seen in three runs). Whether the edits before it stay undoable is not settled (one run says yes, one is unclear) |
| Does a COM `Names.Add` clear Excel's undo | **Yes**: nothing before it can be undone |
| Does a COM `Name.RefersTo` write clear it | **No**: it is itself one undo step (Ctrl+Z puts the old RefersTo back), and the edits before it stay undoable |
| Does a COM `Name.Name` rename clear it | **No**: also one undo step, the stack kept |
| What `Name.Name` follows | Cell formulas on every sheet, a name's LAMBDA body (`fmp`; a plain formula name was not tested), conditional formatting, data validation (all seen). A chart series keeps its values (10 points after the rename, `probe3.ps1`) but its `Formula` reads empty through COM, so whether it shows the new name is unproven. `INDIRECT("mp")` is not followed (`#REF!`) |
| Scope-aware | Yes: a LET name or LAMBDA parameter spelled like the name is left alone (`LET(mp,5,mp+1)`, `LAMBDA(mp,mp*2)`) |
| Does Excel guard capture | **No**: renaming `map` to `y` turned `=LET(y,1,map+y)` into `=LET(y,1,y+y)`: the formula silently stops reading the name. The add-in's capture check is needed |
| Rename to a taken name or a cell-like name | **Silently ignored**: no error, the name unchanged. The add-in must check first and confirm after |
| Rename to a function name | **Allowed** (`XLOOKUP`, `SUM`). The add-in refuses it |
| Sheet-scoped rename | `Name.Name = "place"` on `Other!loc` gives `Other!place`, formulas follow. A workbook name of the same spelling alongside was not tested with a valid name |
| Protected sheet | `Names.Add` and rename both work |
| Protected workbook structure | `Names.Add` works; rename fails with an error |
| Defining over a taken name with `Names.Add` | Re-points it (but clears undo, so Replace sets `RefersTo` instead) |
| Ctrl+Shift+N, Ctrl+Shift+R | Free: nothing happens in native Excel. Ctrl+F3 opens Name Manager |
| Selection change after a Name Box define | **Fires** on the next move (seen with PR A's guard: the rewrite happened on the first Down arrow) |
| A `RefersTo` write from inside the add-in | **Clears Excel's undo**: after the guard's rewrite, three Ctrl+Z changed nothing, not even the two typed cells before it. A control without the rewrite undid normally |

**What changes for the build.**
- **Assume every write the add-in makes clears Excel's undo**: seen for the guard's `RefersTo`
  rewrite; `Names.Add` and cell writes clear it from outside too. Tim
  accepted that for the guard (decision 2: rewrite silently). Writing from outside Excel keeps
  undo, but an add-in can't do that cheaply.
- **The add-in's name undo** is the way back for all of them: the `Names: undo` popup command
  reverses the last define, re-point, guard rewrite or rename.

## Decisions (Tim, 14 Dec 2026)

1. **Ctrl+F3 is taken over** while the Labs switch is on; Alt+N opens the native dialog.
2. **The Name Box guard rewrites silently.** Wiping undo is acceptable if that is the cost.
3. **A Table column is named by its structured reference** (`j[Down]`).
4. **Renaming a library LAMBDA warns, then goes ahead.**
5. **Phase 2 (the window) starts after a week of reps on phase 1**, unless Tim asks sooner.

## Not in scope

- Paste name (F3) and create-from-labels (Ctrl+Shift+F3): Excel's own are fine.
- Names as code (modules, gist import): Excel Labs' territory; lambda-boss loads libraries already.
- Following renames into VBA or Power Query (JKP does): reported, not rewritten.
- Rewriting `INDIRECT` strings: reported, not rewritten.
- Mac Excel.
