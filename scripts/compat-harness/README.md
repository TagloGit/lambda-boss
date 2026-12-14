# Calculation compatibility harness (v2 vs v3)

Runs every `lambdas/**/*.tests.yaml` case in real Excel twice, once in a workbook at
calculation compatibility version 2 and once at version 3, then lists every case whose
result differs (values, errors, spill shape, nested cells) and every case that misses its
yaml expectation. Built for #537; Excel's nested arrays need version 3.

It needs no build: the add-in isn't loaded, the lambdas are injected as workbook names.

## Route to the compatibility version

`Workbook.CompatibilityVersion` (int, read/write) through COM. A new workbook starts at 2.
Version 3 needs a build with nested arrays (Beta Channel, Dec 2026). `Workbook.AccuracyVersion`
also exists (0 on the builds tried).

## Run

```bash
# Mac (or anywhere with Python 3 + PyYAML): write names.jsonl and cases.jsonl
python3 scripts/compat-harness/gen.py . <dir>
```

```powershell
# Windows with Excel; <dir> holds the two files and run.ps1
& <dir>\run.ps1 -Version 2      # writes results-v2.jsonl
& <dir>\run.ps1 -Version 3      # writes results-v3.jsonl
# -Filter CELLDIST limits to lambda paths containing the text; -Cases/-Tag run another case file
```

```bash
python3 scripts/compat-harness/compare.py <dir>
```

In the taglo-win VM, `<dir>` is the Parallels shared folder (`\\Mac\serve\...`), run through
taglo-pm `scripts/windows-vm/vmps.py --user`. Each run takes about a minute.

## Reading results

Cells are tagged `n:` number, `s:` text, `b:` boolean, `e:<code>` error (2007 #DIV/0!,
2015 #VALUE!, 2036 #NUM!, 2042 #N/A, 2050 #CALC!), `z:` empty, and `nest:<text>` for a cell
holding a nested array (COM reads its `Value2` as empty; `.Text` shows the items).

## What v3 changed (#537)

- `INDEX(column, k)` with no column returns row k, a 1x1 array. Version 2 flattens it wherever
  it lands; version 3 keeps it as a nested array when it's lifted over an array of k, or
  returned from a MAP/SCAN/BYROW lambda. Write `INDEX(column, k, 1)`.
- `INDEX(range, rows, cols)` with array indices gives an array of references; through `IF`
  or `IFS` version 3 gives `#VALUE!` or nested cells. Index a value copy: `INDEX(VSTACK(range), …)`.
- A MAP/BYROW/SCAN lambda that returns a 1x1 array leaves a nested cell under version 3.
  Return a scalar (`INDEX(x, 1, 1)`).
