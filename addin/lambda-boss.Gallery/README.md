# Gallery

Opens every Lambda Boss window with made-up data (short, long and overflowing), with no Excel, and
photographs each one. Use it when you change a window: run it on `develop` and on your branch and
compare the pictures.

```bash
dotnet build addin/lambda-boss.Gallery -c Release -p:RunExcelDnaBuild=false   # builds on the Mac too
lambda-boss.Gallery.exe <out-dir> [name-filter] [look ...]                     # runs on Windows
```

It writes one PNG per window and `report.txt`: each window's size and opening time, and its faults.

- `CUT`: text that stops before its end, with no ellipsis. `trim`: text with an ellipsis.
- `CLIP`, `OUT`: text partly or wholly outside its space.
- `FAINT`: contrast with what is behind it is under 4.5.

The windows are the add-in's own classes, so the pictures are real, but Excel isn't there: prove
focus, keys and placement in Excel itself.
