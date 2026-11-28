# 0021: LAMBDA skeleton for library LAMBDA arguments

Lead record (Tim's request of 28 Nov 2026 on excel-esports#20, for the MEWC rounds on 1–2 Dec). Tim
doesn't review it; the choices he can reverse are listed at the end.

## Why

Some library functions take a LAMBDA with a long signature: MAZE's `Mazelam` is
`LAMBDA(costFrom, costTo, cellFrom, cellTo, distFrom, dirDelta, prevDir)`, WALK's `Walklam` is
`LAMBDA(cell, prevDir, distSoFar, stepNum, dirOK, dirCost, dirs)`. Under the clock they are hard to
get right. Excel's own tip shows the outer function's signature, but it is replaced by LAMBDA's own tip
as soon as he starts typing `LAMBDA(`. Today he copies a stock MAZELAM_* and edits it with Edit
Lambda; for a Walklam there was nothing to start from.

## What Tim sees

While typing a formula, with the cursor on an argument that takes a LAMBDA, he presses
**Ctrl+Shift+J** (the popup's key). Lambda Boss types the LAMBDA's head with the parameter names
from the function's header and leaves the cursor where the body goes:

```
=WALK("C3", costs, mask, , , , |                      press Ctrl+Shift+J
=WALK("C3", costs, mask, , , , LAMBDA(cell, prevDir, distSoFar, stepNum, dirOK, dirCost, dirs, |))
```

- **Any library function whose header describes an argument as `LAMBDA(p1, p2, …)`** gets it: MAZE
  `Mazelam`, WALK `Walklam`, EXPANDFRONTIER `getNext`, CLUSTERAGG `predicate`, `link_fn`,
  `value_fn` and `agg_fn`, LABELCLUSTERS `link_fn`, the loops' `fn`/`stop`/`continue`, and the rest.
  Nothing is listed in code: it is read from the header text the argument hints show. A `...` in
  the header (`LAMBDA(v, ...)`, more arguments allowed) is left out.
- **Mid-formula**: with the caret moved back into an earlier argument (F2, arrows), after line breaks (Alt+Enter, the last line of a LET), inside other calls, after
  arguments holding brackets, strings or arrays. It finds the function and argument the way the
  hints do, with the same parser.
- **A partly typed `L`, `LAM` … `LAMBDA`** in the argument is replaced. If the argument already holds
  something else, or the cursor isn't on a LAMBDA argument, the key does what it did before: nothing
  while editing, the popup in Ready mode.
- **Bare and prefixed names** (`maps.MAZE`), as the hints know them.
- Excel is left in **Edit mode** (status bar "Edit"), so the arrow keys move the cursor in the
  formula rather than pointing at cells. F2 switches back to Enter mode.
- **Undo**: Ctrl+Z undoes the insertion while still editing; Esc abandons the edit as always.
- **On by default.** The settings window's *Hints* section has a checkbox, **LAMBDA skeleton:
  Ctrl+Shift+J on a LAMBDA argument**, read at each press.

## How it's built

- **Trigger.** Excel runs no macros, OnKey commands or COM while a cell is edited, so the key is
  caught by a keyboard hook on Excel's main thread (`LambdaSkeletonCommand`), the way Check
  Formula catches Ctrl+Shift+C mid-edit (spec 0014). The hook reads the edit with
  `xlGetFmlaInfo`: the text up to `ichCaret` and Excel's mode. (ExcelDna.IntelliSense reads
  `max(ichCaret, ichLast)`, but `ichLast` is the last character shown, which would read past a caret
  moved back mid-formula and insert the wrong argument's skeleton.) Outside edit mode, or when there's no skeleton to insert, it passes
  the key on untouched, so the popup's OnKey still fires in Ready mode.
- **Why Ctrl+Shift+J.** It is already "Lambda Boss" in Tim's hands, has no Excel action while editing
  (where it did nothing), and costs one chord from mid-formula. The key follows the popup's
  `KeyboardShortcut` setting.
- **Function and argument.** `LambdaSkeleton.TryBuild` runs the vendored IntelliSense
  `FormulaParser.TryGetFormulaInfo` on the prefix (the hints' own parser, with the line-break patch
  of #503; the vendored assembly now exposes its internals to lambda-boss, VENDORED.md patch 6),
  looks the name up in the hints' catalogue (`LambdaHintCatalog.TryGetDoc`), and reads the first
  `LAMBDA(name, name, …)` in that parameter's header text. Examples with a body
  (`LAMBDA(c, c*2)`) are skipped.
- **Typing it.** On a background STA thread, once Ctrl and Shift are released: F2 if Excel is in
  Enter or Point mode (so Left moves the caret instead of committing or pointing), Backspace over a
  partly typed `LAM`, Ctrl+V of the skeleton, then Left. Pasting, not typing, because typed text
  lost characters to Formula AutoComplete in the VM (#426). The clipboard's text is put back 1.5 s
  later unless something else changed it. Nothing goes through COM, and nothing is committed.
- **Speed.** The hook's work is a dictionary lookup and a regex over the prefix; the insert waits only
  for the modifiers to come up. Measured in the VM: see the PR.

## Tests

`LambdaSkeletonTests`: the signature read from header text (with `...`, examples skipped, none);
the edit for MAZE, WALK, EXPANDFRONTIER, CLUSTERAGG's four and LABELCLUSTERS against the real
headers; after line breaks (LF and CRLF), nested brackets, strings; prefixed and lower-case names;
partly typed `LAM`; and every non-LAMBDA place (other arguments, past the last one, native and
unknown functions, a filled argument). Proved in real Excel in the VM: see the PR.

## Defaults Tim can reverse

- **The key is Ctrl+Shift+J**, the popup's, rather than a key of its own.
- **On by default**, not behind Labs: it only acts where the key did nothing before.
- **The skeleton ends `, )`** with the cursor after the comma's space, ready for the body.
- **Excel is left in Edit mode** after the insert.
- **Library LAMBDAs only.** Native functions (MAP, REDUCE, BYROW…) and user LAMBDAs get nothing.
- **A Walklam gets WALK's move list as a 7th parameter, `dirs`** (Tim's request, 28 Nov), and may
  return any DIRDELTA spelling ("R", "↓", "NE") as well as a delta; junk text or NA() halts. The
  stock WALKLAM_STRAIGHT / TURN / ARROW take `dirs` instead of a hard-coded down, right, left, up
  list, so they work with any Dirs. A 6-parameter Walklam still works: WALK calls it with six arguments when seven fail (PR #529 review: otherwise it halted silently at the start). To reverse: drop
  `moveSet` from WALK's Walklam call, the `[dirs]` parameter, and put the stocks' `dirs` step back.
