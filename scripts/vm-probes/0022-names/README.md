# Spec 0022 phase 1 probe: names in real Excel

Run in the VM `taglo-win` (Excel Beta Channel, build **16.0.20808.20006**), 14 Dec 2026, by
lead-lb536b for lambda-boss#536. Excel is started by COM automation, so no add-in is loaded:
every key meets native Excel. Each script runs in the logged-in session
(`vmps.py --user <script>`, taglo-pm `scripts/windows-vm/`) and expects `lib.ps1` at
`\\Mac\serve\lb536b\`.

- `probe.ps1`: Name Box writes, COM writes and undo (first pass), what a rename follows,
  capture, protection, free keys.
- `probe2.ps1`: the spill anchor alone, rename to cell-like / function / taken names, a
  rename into a LET's name as a call.
- `probe3.ps1`: a chart series after a rename (point count). Its undo section lost keyboard
  focus (the first typed cell never landed) and its sheet rename used `loc2`: ignore both.
- `probe4.ps1`: undo, step by step, with an edit under and over each name write; a
  sheet-scoped rename.

**Mind the cell-like names.** `sp1`, `mp2`, `cm2` and `loc2` are cell addresses (columns SP,
MP, CM, LOC exist): the first pass used them by mistake, and its output does not mark them.
Every result in the spec comes from a run with valid names.

The results are recorded in [spec 0022, "Phase 1 probe results"](../../../specs/0022-name-manager.md#phase-1-probe-results-14-dec-2026).
