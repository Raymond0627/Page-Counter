# Page-Counter
Built to Count PDF pages on complex storage

## Scan tab — Monthly Scan Summary

The **Scan** tab groups every PDF in the scanned folder by the original file's
**Windows Date modified**:

- Documents are counted as the scan runs; page totals fill in as each PDF is read.
- The card shows **Documents**, **Pages**, and **Months**, with a month-by-month
  table and a volume bar.
- The summary covers the whole scan, even when a subfolder is selected in the tree.
- **Export CSV** saves Month, Documents, Pages, and the total.
- Zipped PDFs use the zip entry timestamp; if unavailable, the archive's Date modified is used.
- Scan behavior, cancellation, duplicate detection, and page counting are unchanged.

## Clean Names

The **Clean Names** tab scans a folder tree, previews PDF filename changes, and
renames files in place:

- `&` → `and`
- `ñ` → `n`
- `Ñ` → `N`
- With **Leave one .pdf extension** enabled (default), `report.pdf.pdf`,
  `report.docx.pdf` and similar exported names become `report.pdf`.
- With **Remove special characters** enabled (default), apostrophes are removed
  and other punctuation such as `-`, `,`, `(`, `)` and `#` becomes a space.
  Letters, numbers, spaces, underscores and periods are kept.

Folder names are not changed. Non-PDF files are skipped and listed in the
report. Same-folder collisions get a `_1`, `_2`, ... suffix; identical content is
flagged as a duplicate instead of overwritten. The latest run can be undone from
the tab.

## Flatten

The **Flatten** tab creates a new copy of a folder next to the source and
flattens PDFs for ECMS:

- Unchecked **Flatten every PDF**: only PDFs with forms, signatures, object
  streams or xref streams are flattened.
- Checked: every PDF in the folder tree is flattened.
- **Copy non-PDF files** keeps the rest of the folder complete.
- The visible page, annotations and signature stamp are rendered at 300 DPI.
- The new PDF has no AcroForm, signature fields, object streams or xref
  streams, so ECMS no longer rejects it structurally.
- The source folder is never modified.
- The original digital signature is no longer cryptographically valid after
  flattening, even though the visible signature remains.
- The run can be cancelled; failed PDFs are kept as original copies and listed.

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

## No-PDF Folders

The **No-PDF Folders** tab finds leftover folders that contain no PDFs:

- A folder is listed only when its whole subtree — every subfolder and every
  `.zip` archive — contains no PDF.
- Nested no-PDF folders collapse into the highest parent, so each branch is
  listed once.
- The preview shows how many subfolders, non-PDF files and bytes would be
  removed.
- Deleting is permanent and the PDF check runs again immediately before each
  folder is removed; a folder that gained a PDF is left in place.
- Unreadable folders, unreadable archives and reparse points are protected and
  never suggested for deletion.

## ECMS Drive

The **ECMS Drive** tab uploads PDFs and whole folders to the ECMS DMS and keeps
a durable record of what succeeded, failed or was skipped.

- Drag PDFs or a whole folder onto the right-hand drop area. The dropped folder
  name and its subfolder structure are recreated under the selected ECMS folder.
- The remote cabinet tree is loaded from the cabinets configured in
  **Settings → ECMS connection settings**.
- Folders are created automatically, and `Folder already exists` is treated as
  success.
- Each upload is verified by listing the ECMS folder afterwards. The row shows
  **Verified** only when the file is actually visible in ECMS.
- The local ledger is stored at
  `%LOCALAPPDATA%\LumeedPcount\ecms-uploads\uploads.db`. Re-dropping the same
  folder skips files that were already verified, retries failed/interrupted
  files, and flags files that changed since they were uploaded.
- A file that already exists in ECMS but is missing from the ledger is reported
  as **Already in ECMS** rather than uploaded twice.
- Every run writes a CSV report under
  `%LOCALAPPDATA%\LumeedPcount\ecms-uploads\runs\<timestamp>\report.csv`.
- The tab can import ECMS exception/remarks reports from Downloads (or a
  configured folder). New reports are picked up automatically after a run and
  can also be checked manually. Rows are matched by ECMS folder + filename and
  conflicts between a verified upload and the ECMS report are flagged.

### ECMS configuration

Open **Settings → ECMS connection settings** or the **Settings** button inside
the ECMS Drive tab. The dialog stores:

- ECMS base URL, API key, service name, password and client ID
- ECMS user name used in the audit trail
- Comma-separated cabinets (ECMS has no cabinet-list API)
- Parallel uploads, file-size limit and request/upload timeouts
- Verification, folder-preservation, auto-start and report-import options
- The folder where ECMS writes exception/remarks CSV files

API key, service password and client ID are encrypted with Windows DPAPI for the
current Windows user. They are never written into the source tree, the ledger or
the CSV report.

### Token presets

The settings dialog has a **Credential preset** selector and an explicit
**Token type** selector:

- **24-hour token** uses `/TokenApi/generateTokenTwentyFourHours` and is
  recommended for folder batches.
- **60-second token** uses `/TokenApi/genrateToken`. It is useful for testing
  only; large batches may refresh the token repeatedly.

Presets are stored locally at
`%LOCALAPPDATA%\LumeedPcount\ecms-presets.json` with DPAPI-protected credentials.
They are not part of the source tree or installer, so they can be removed or
replaced without rebuilding the app.

The app also ships a **non-secret production template** named
`ECMS Production — pcountsystem (24-hour token)`. It pre-fills the production
base URL, service name, client ID, audit user and token type. The API key and
password still have to be entered once on each machine; production secrets are
deliberately not committed to this public repository.

The base URL field accepts either the server root
(`https://ecms.insurance.gov.ph`) or a pasted API endpoint such as
`https://ecms.insurance.gov.ph/TokenApi/generateTokenTwentyFourHours`; the app
normalizes it to the server root automatically.

## Automatic updates

The app checks the latest public GitHub release at startup (toggle in Settings)
and from **Check for updates now**.

- If a newer version exists, it shows the version and release notes.
- **Download & install** downloads the installer, verifies its size and GitHub
  SHA-256 digest when available, then closes the app, runs the installer
  silently with administrator permission and restarts the app.
- **Later** postpones that exact version for 24 hours.
- **Release page** opens the latest release so the installer can be downloaded
  manually.
- Skipping a version does not prevent a later release from being offered; the
  app always asks GitHub for the latest release.
- Windows shows a UAC prompt because the app installs under Program Files.
- Update downloads and the updater log are under
  `%LOCALAPPDATA%\LumeedPcount\updates`.

## Remote access control (kill switch)

Starting with 1.8.1, Pcount verifies its access status with the Lumeed Control
Firebase project (`control-app-a4535`) at launch and then at the check interval
configured in the admin page (10 seconds to 5 minutes; default **15 seconds**).

- **Internet is required at launch.** If the status cannot be verified, the app
  shows an “Unable to verify access” screen with **Check again** and does not
  allow any work.
- If an administrator locks the app, the next check shows a full-screen lock,
  cancels a running scan or ECMS upload, and disables every tab. With the
  default interval this happens within about 15 seconds; **10 seconds** is the
  fastest setting.
- Unlocking clears the lock automatically; no reinstall is needed.
- If the app is already running and the network drops, up to five minutes of
  continuous failed checks are tolerated so a brief Wi-Fi blip does not stop a
  working session. After that the app blocks until access can be verified.
- The check log is written to `%LOCALAPPDATA%\LumeedPcount\access.log`.
- The admin page for the switch lives at `admin.html` on the Lumeed Central
  Portal and uses Firebase email/password sign-in.

### ECMS ledger states

| State | Meaning |
|---|---|
| Queued / Uploading / Verifying | In progress |
| Uploaded | ECMS accepted the upload; verification has not run yet |
| Verified | Present in the ECMS folder listing |
| Skipped | Already verified in a previous run |
| Already in ECMS | A file with that name already exists in the destination folder |
| Modified | The local PDF changed after it was uploaded; the ECMS copy is left alone |
| Failed | ECMS rejected the upload or the network failed; Retry failed re-queues it |
| Interrupted | The app closed while the file was in flight; re-drop or History → Retry |
