using System.Text;
using System.Text.Json;
using PdfPageCounter.Core.Models;

namespace PdfPageCounter.Core.Services;

/// <summary>
/// Applies a <see cref="RenamePlan"/> in place, writes an undo manifest and a
/// CSV report outside the scanned folder, and can restore the latest run.
/// </summary>
public sealed class PdfRenameService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly string _dataRoot;

    public PdfRenameService(string? dataRoot = null)
    {
        _dataRoot = dataRoot ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LumeedPcount",
            "clean-names");
    }

    /// <summary>Applies every actionable item in the plan.</summary>
    public RenameApplyResult Apply(
        RenamePlan plan,
        IProgress<RenameApplyProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var runDirectory = CreateRunDirectory();
        var manifestPath = Path.Combine(runDirectory, "manifest.json");
        var reportPath = Path.Combine(runDirectory, "report.csv");

        var manifest = new RenameManifest
        {
            RootPath = plan.RootPath,
            CreatedAtUtc = DateTime.UtcNow,
        };

        // Write the complete undo intent once, before touching any file. This
        // replaces a per-file manifest rewrite (quadratic on large batches) and
        // still lets Undo skip entries whose move never happened.
        foreach (var candidate in plan.Candidates.Where(item => item.CanRename))
        {
            manifest.Entries.Add(new RenameManifestEntry
            {
                OriginalPath = candidate.SourcePath,
                RenamedPath = Path.Combine(candidate.DirectoryPath, candidate.FinalName),
                OriginalName = candidate.CurrentName,
                NewName = candidate.FinalName,
                Size = candidate.Size,
                RenamedAtUtc = DateTime.UtcNow,
            });
        }

        if (manifest.Entries.Count > 0)
        {
            SaveManifest(manifestPath, manifest);
        }

        var results = new List<RenameApplyItem>();
        var errors = new List<string>();
        var resultBySource = new Dictionary<string, RenameApplyItem>(StringComparer.OrdinalIgnoreCase);
        var cancelled = false;
        var renamed = 0;
        var failed = 0;

        for (var index = 0; index < plan.Candidates.Count; index++)
        {
            var candidate = plan.Candidates[index];

            if (cancelled || cancellationToken.IsCancellationRequested)
            {
                cancelled = true;
                var cancelledItem = new RenameApplyItem
                {
                    SourcePath = candidate.SourcePath,
                    FinalName = candidate.CurrentName,
                    Status = RenameApplyStatus.Cancelled,
                    Note = "Cancelled before this file was processed.",
                };
                results.Add(cancelledItem);
                resultBySource[candidate.SourcePath] = cancelledItem;
                continue;
            }

            if (!candidate.CanRename)
            {
                var skippedItem = new RenameApplyItem
                {
                    SourcePath = candidate.SourcePath,
                    FinalName = candidate.CurrentName,
                    Status = RenameApplyStatus.Skipped,
                    Note = candidate.Note,
                };
                results.Add(skippedItem);
                resultBySource[candidate.SourcePath] = skippedItem;
                continue;
            }

            var targetPath = Path.Combine(candidate.DirectoryPath, candidate.FinalName);
            var caseOnly = !string.Equals(
                                candidate.FinalName, candidate.CurrentName, StringComparison.Ordinal)
                            && string.Equals(
                                candidate.FinalName, candidate.CurrentName, StringComparison.OrdinalIgnoreCase);

            try
            {
                if (!File.Exists(candidate.SourcePath))
                {
                    throw new FileNotFoundException("Source file no longer exists.", candidate.SourcePath);
                }

                if (!caseOnly
                    && (File.Exists(targetPath) || Directory.Exists(targetPath)))
                {
                    throw new IOException($"Destination already exists: {candidate.FinalName}");
                }

                MoveFile(candidate.SourcePath, targetPath, caseOnly);

                var doneItem = new RenameApplyItem
                {
                    SourcePath = candidate.SourcePath,
                    FinalName = candidate.FinalName,
                    Status = RenameApplyStatus.Renamed,
                };
                results.Add(doneItem);
                resultBySource[candidate.SourcePath] = doneItem;
                renamed++;
            }
            catch (Exception ex)
            {
                // The manifest already contains this intent. Undo checks whether
                // the target actually exists, so a failed move is harmless.
                var failedItem = new RenameApplyItem
                {
                    SourcePath = candidate.SourcePath,
                    FinalName = candidate.CurrentName,
                    Status = RenameApplyStatus.Failed,
                    Note = ex.Message,
                };
                results.Add(failedItem);
                resultBySource[candidate.SourcePath] = failedItem;
                failed++;
                errors.Add($"{candidate.CurrentName}: {ex.Message}");
            }

            ReportProgress(progress, new RenameApplyProgress
            {
                Processed = results.Count,
                Total = plan.Candidates.Count,
                Renamed = renamed,
                Failed = failed,
                CurrentName = candidate.CurrentName,
            });
        }

        // Keep only moves that actually succeeded. Entries for skipped or failed
        // items are removed so Undo never reports them as restore failures.
        var successfulSources = new HashSet<string>(
            results
                .Where(item => item.Status == RenameApplyStatus.Renamed)
                .Select(item => item.SourcePath),
            StringComparer.OrdinalIgnoreCase);
        manifest.Entries.RemoveAll(entry => !successfulSources.Contains(entry.OriginalPath));

        try
        {
            if (manifest.Entries.Count == 0)
            {
                TryDelete(manifestPath);
            }
            else
            {
                SaveManifest(manifestPath, manifest);
            }
        }
        catch (Exception ex)
        {
            errors.Add($"Could not save the undo manifest: {ex.Message}");
        }

        string? writtenReport = null;
        try
        {
            WriteReport(reportPath, plan, resultBySource);
            writtenReport = reportPath;
        }
        catch (Exception ex)
        {
            errors.Add($"Could not write the report: {ex.Message}");
        }

        var manifestWritten = manifest.Entries.Count > 0 && File.Exists(manifestPath);

        return new RenameApplyResult
        {
            RenamedCount = renamed,
            SkippedCount = results.Count(item => item.Status == RenameApplyStatus.Skipped),
            FailedCount = failed,
            IsCancelled = cancelled,
            ManifestPath = manifestWritten ? manifestPath : null,
            ReportPath = writtenReport,
            Items = results,
            Errors = errors,
        };
    }

    /// <summary>Returns true when a previous run for this root can still be undone.</summary>
    public bool HasUndo(string rootPath) => FindLatestManifest(rootPath) is not null;

    /// <summary>Returns the latest manifest path for diagnostics/tests.</summary>
    public string? GetLatestManifestPath(string rootPath) =>
        FindLatestManifest(rootPath)?.ManifestPath;

    /// <summary>Restores the most recent run for this root, newest entries first.</summary>
    public RenameUndoResult UndoLast(
        string rootPath,
        CancellationToken cancellationToken = default)
    {
        var latest = FindLatestManifest(rootPath);
        if (latest is null)
        {
            return new RenameUndoResult();
        }

        var manifest = latest.Manifest;
        var errors = new List<string>();
        var restored = 0;
        var skipped = 0;
        var failed = 0;
        var cancelled = false;

        for (var index = manifest.Entries.Count - 1; index >= 0; index--)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                cancelled = true;
                break;
            }

            var entry = manifest.Entries[index];
            var caseOnly = !string.Equals(
                                entry.OriginalPath, entry.RenamedPath, StringComparison.Ordinal)
                            && string.Equals(
                                entry.OriginalPath, entry.RenamedPath, StringComparison.OrdinalIgnoreCase);

            try
            {
                if (!File.Exists(entry.RenamedPath))
                {
                    manifest.Entries.RemoveAt(index);
                    skipped++;
                    continue;
                }

                if (!caseOnly && File.Exists(entry.OriginalPath))
                {
                    failed++;
                    errors.Add($"{entry.OriginalName}: original path is already occupied.");
                    continue;
                }

                MoveFile(entry.RenamedPath, entry.OriginalPath, caseOnly);
                manifest.Entries.RemoveAt(index);
                restored++;
            }
            catch (Exception ex)
            {
                failed++;
                errors.Add($"{entry.OriginalName}: {ex.Message}");
            }
        }

        if (manifest.Entries.Count == 0)
        {
            TryDelete(latest.ManifestPath);
        }
        else
        {
            try
            {
                SaveManifest(latest.ManifestPath, manifest);
            }
            catch (Exception ex)
            {
                errors.Add($"Could not update the undo manifest: {ex.Message}");
            }
        }

        return new RenameUndoResult
        {
            RestoredCount = restored,
            SkippedCount = skipped,
            FailedCount = failed,
            IsCancelled = cancelled,
            Errors = errors,
        };
    }

    private string CreateRunDirectory()
    {
        Directory.CreateDirectory(_dataRoot);
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
        var directory = Path.Combine(_dataRoot, stamp);
        var suffix = 1;
        while (Directory.Exists(directory))
        {
            directory = Path.Combine(_dataRoot, $"{stamp}-{suffix++}");
        }

        Directory.CreateDirectory(directory);
        return directory;
    }

    private static void MoveFile(string source, string destination, bool caseOnly)
    {
        if (!caseOnly)
        {
            File.Move(source, destination);
            return;
        }

        var directory = Path.GetDirectoryName(source)
            ?? throw new IOException("Source file has no directory.");
        var temporary = Path.Combine(directory, $".pcount-rename-{Guid.NewGuid():N}.tmp");

        File.Move(source, temporary);
        try
        {
            File.Move(temporary, destination);
        }
        catch
        {
            try
            {
                File.Move(temporary, source);
            }
            catch
            {
                // The caller reports the original failure; a stuck temp file
                // is safer than losing the PDF.
            }

            throw;
        }
    }

    private static void SaveManifest(string manifestPath, RenameManifest manifest)
    {
        var directory = Path.GetDirectoryName(manifestPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(
            manifestPath,
            JsonSerializer.Serialize(manifest, JsonOptions),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private LatestManifest? FindLatestManifest(string rootPath)
    {
        if (!Directory.Exists(_dataRoot))
        {
            return null;
        }

        var normalizedRoot = NormalizeRoot(rootPath);

        try
        {
            foreach (var directory in Directory
                         .EnumerateDirectories(_dataRoot)
                         .OrderByDescending(Directory.GetLastWriteTimeUtc))
            {
                var manifestPath = Path.Combine(directory, "manifest.json");
                if (!File.Exists(manifestPath))
                {
                    continue;
                }

                try
                {
                    var manifest = JsonSerializer.Deserialize<RenameManifest>(
                        File.ReadAllText(manifestPath),
                        JsonOptions);
                    if (manifest is null || manifest.Entries.Count == 0)
                    {
                        continue;
                    }

                    if (normalizedRoot.Length > 0
                        && !string.Equals(
                            NormalizeRoot(manifest.RootPath),
                            normalizedRoot,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    return new LatestManifest(manifestPath, manifest);
                }
                catch
                {
                    // Corrupt/incomplete manifest: try the next run.
                }
            }
        }
        catch
        {
            // Unreadable app-data folder: no undo is available.
        }

        return null;
    }

    private static string NormalizeRoot(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        try
        {
            var full = Path.GetFullPath(path);
            return full.Length > 3 ? full.TrimEnd('\\', '/') : full;
        }
        catch
        {
            return path.Trim();
        }
    }

    private static void WriteReport(
        string reportPath,
        RenamePlan plan,
        IReadOnlyDictionary<string, RenameApplyItem> resultBySource)
    {
        var directory = Path.GetDirectoryName(reportPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var lines = new List<string>
        {
            "Current Name,New Name,Folder,Size,Status,Note",
        };

        foreach (var candidate in plan.Candidates)
        {
            resultBySource.TryGetValue(candidate.SourcePath, out var result);

            var status = result?.Status switch
            {
                RenameApplyStatus.Renamed => "Renamed",
                RenameApplyStatus.Failed => "Failed",
                RenameApplyStatus.Cancelled => "Cancelled",
                RenameApplyStatus.Skipped => PlanStatusText(candidate.Status),
                _ => PlanStatusText(candidate.Status),
            };

            var note = !string.IsNullOrWhiteSpace(result?.Note)
                ? result!.Note
                : candidate.Note;

            lines.Add(string.Join(",",
                Csv(candidate.CurrentName),
                Csv(candidate.FinalName),
                Csv(candidate.DirectoryPath),
                candidate.Size.ToString("N0"),
                Csv(status),
                Csv(note)));
        }

        foreach (var skipped in plan.SkippedItems)
        {
            var info = new FileInfo(skipped.Path);
            lines.Add(string.Join(",",
                Csv(info.Name),
                Csv(string.Empty),
                Csv(info.DirectoryName ?? string.Empty),
                info.Exists ? info.Length.ToString("N0") : "0",
                Csv(skipped.Reason),
                Csv(string.Empty)));
        }

        File.WriteAllLines(reportPath, lines, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    private static string PlanStatusText(RenameItemStatus status) => status switch
    {
        RenameItemStatus.Ready => "Ready",
        RenameItemStatus.NoChange => "No change",
        RenameItemStatus.Duplicate => "Duplicate",
        RenameItemStatus.ConflictResolved => "Conflict resolved",
        RenameItemStatus.Error => "Error",
        _ => status.ToString(),
    };

    private static string Csv(string value) =>
        $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";

    private static void ReportProgress(IProgress<RenameApplyProgress>? progress, RenameApplyProgress value)
    {
        try
        {
            progress?.Report(value);
        }
        catch
        {
            // A progress sink must never fail the rename run.
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best effort.
        }
    }

    private sealed class LatestManifest
    {
        public LatestManifest(string manifestPath, RenameManifest manifest)
        {
            ManifestPath = manifestPath;
            Manifest = manifest;
        }

        public string ManifestPath { get; }

        public RenameManifest Manifest { get; }
    }

    internal sealed class RenameManifest
    {
        public int Version { get; set; } = 1;

        public string RootPath { get; set; } = string.Empty;

        public DateTime CreatedAtUtc { get; set; }

        public List<RenameManifestEntry> Entries { get; set; } = new();
    }

    internal sealed class RenameManifestEntry
    {
        public string OriginalPath { get; set; } = string.Empty;

        public string RenamedPath { get; set; } = string.Empty;

        public string OriginalName { get; set; } = string.Empty;

        public string NewName { get; set; } = string.Empty;

        public long Size { get; set; }

        public DateTime RenamedAtUtc { get; set; }
    }
}
