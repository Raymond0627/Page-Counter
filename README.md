# Page-Counter
Built to Count PDF pages on complex storage

## Clean Names

The **Clean Names** tab scans a folder tree, previews PDF filename changes, and
renames files in place:

- `&` → `and`
- `ñ` → `n`
- `Ñ` → `N`

Folder names are not changed. Non-PDF files are skipped and listed in the
report. Same-folder collisions get a `_1`, `_2`, ... suffix; identical content is
flagged as a duplicate instead of overwritten. The latest run can be undone from
the tab.

## Final Folder

The **Final Folder** tab reads `IC_MANILA_Folder_Mapping.xlsx` and publishes
PDFs into a new `FINAL FOLDER` tree:

- Uses the `Folder_Map` and `Final_Structure` sheets.
- Creates all final folders and subfolders under the selected destination parent.
- Copies by default; move mode writes an undo manifest.
- Duplicate target names are skipped by default, or one copy can be transferred
  while the rest stay in source.
- Existing target files are never overwritten.
- PDFs only; non-PDF files remain in source.
- Review/fallback mapping rows are included by default.

A CSV report is written outside `FINAL FOLDER`, and the preview shows the
actual source folder path for every mapping row.

## Renumber

The **Renumber** tab scans a folder tree and makes document counts unique:

- `0001_017_COMPANY.pdf` — four digits are the document count.
- `2019020028_003_COMPANY.pdf` — first six digits are `YYYYMM`, last four are
  the document count.
- Files are grouped by date prefix + division + company.
- Existing unique counts are kept.
- Only colliding counts are renumbered, filling the first free count at or above
  the group’s lowest existing count.
- Fast mode (default) treats same-size files with the same modified time as
  backup copies and skips the extra copies.
- Enable **Verify content (slow)** to compare sampled file content instead.
- Renames happen in place, with preview, CSV report, and undo.
