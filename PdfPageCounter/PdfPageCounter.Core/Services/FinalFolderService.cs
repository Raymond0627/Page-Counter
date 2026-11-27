using System.Text;
using System.Text.Json;
using PdfPageCounter.Core.Models;

namespace PdfPageCounter.Core.Services;

/// <summary>
/// Creates the FINAL FOLDER tree, copies or moves PDFs, writes a CSV report and
/// keeps an undo manifest for move runs.
/// </summary>
public sealed class FinalFolderService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly string _dataRoot;

    public FinalFolderService(string? dataRoot = null)
    {
        _dataRoot = dataRoot ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LumeedPcount",
            "final-folder");
    }

    public FinalFolderApplyResult Apply(
        FinalFolderPlan plan,
        IProgress<FinalFolderProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var runDirectory = CreateRunDirectory();
        var reportPath = Path.Combine(runDirectory, "report.csv");
        var manifestPath = Path.Combine(runDirectory, "manifest.json");
        var errors = new List<string>();
        var items = new List<FinalFolderApplyItem>();
        var itemBySource = new Dictionary<string, FinalFolderApplyItem>(StringComparer.OrdinalIgnoreCase);

        try
        {
            Report(progress, "Creating folders", 0, 1, plan.FinalRoot);
            CreateFinalStructure(plan, errors);
        }
        catch (Exception ex)
        {
            errors.Add($"Could not create FINAL FOLDER: {ex.Message}");
        }

        FinalFolderManifest? manifest = null;
        if (!plan.CopyMode)
        {
            manifest = new FinalFolderManifest
            {
                FinalRoot = plan.FinalRoot,
                CreatedAtUtc = DateTime.UtcNow,
            };

            foreach (var file in plan.Files.Where(file => file.Action == FinalFolderFileAction.Transfer))
            {
                manifest.Entries.Add(new FinalFolderManifestEntry
                {
                    SourcePath = file.SourcePath,
                    TargetPath = file.TargetPath,
                    Size = file.Size,
                });
            }

            if (manifest.Entries.Count > 0)
            {
                SaveManifest(manifestPath, manifest);
            }
        }

        var transferFiles = plan.Files
            .Where(file => file.Action == FinalFolderFileAction.Transfer)
            .ToList();
        var copied = 0;
        var moved = 0;
        var skipped = 0;
        var failed = 0;
        var cancelled = false;
        var processed = 0;

        foreach (var file in transferFiles)
        {
            if (cancelled || cancellationToken.IsCancellationRequested)
            {
                cancelled = true;
                var cancelledItem = new FinalFolderApplyItem
                {
                    SourcePath = file.SourcePath,
                    SourceFolder = file.SourceFolder,
                    TargetPath = file.TargetPath,
                    Status = FinalFolderApplyStatus.Cancelled,
                    Note = "Cancelled before this file was processed.",
                };
                items.Add(cancelledItem);
                itemBySource[file.SourcePath] = cancelledItem;
                continue;
            }

            processed++;
            if (processed == transferFiles.Count || processed % 25 == 0)
            {
                Report(progress, plan.CopyMode ? "Copying" : "Moving", processed, transferFiles.Count, file.SourcePath);
            }

            try
            {
                if (!File.Exists(file.SourcePath))
                {
                    throw new FileNotFoundException("Source file no longer exists.", file.SourcePath);
                }

                var targetDirectory = Path.GetDirectoryName(file.TargetPath);
                if (!string.IsNullOrEmpty(targetDirectory))
                {
                    Directory.CreateDirectory(targetDirectory);
                }

                if (File.Exists(file.TargetPath))
                {
                    var skippedItem = new FinalFolderApplyItem
                    {
                        SourcePath = file.SourcePath,
                        SourceFolder = file.SourceFolder,
                        TargetPath = file.TargetPath,
                        Status = FinalFolderApplyStatus.Skipped,
                        Note = "Target already exists; not overwritten.",
                    };
                    items.Add(skippedItem);
                    itemBySource[file.SourcePath] = skippedItem;
                    skipped++;
                    continue;
                }

                if (plan.CopyMode)
                {
                    CopyVerified(file.SourcePath, file.TargetPath);
                    copied++;
                    var item = new FinalFolderApplyItem
                    {
                        SourcePath = file.SourcePath,
                        SourceFolder = file.SourceFolder,
                        TargetPath = file.TargetPath,
                        Status = FinalFolderApplyStatus.Copied,
                    };
                    items.Add(item);
                    itemBySource[file.SourcePath] = item;
                }
                else
                {
                    MoveVerified(file.SourcePath, file.TargetPath);
                    moved++;
                    var item = new FinalFolderApplyItem
                    {
                        SourcePath = file.SourcePath,
                        SourceFolder = file.SourceFolder,
                        TargetPath = file.TargetPath,
                        Status = FinalFolderApplyStatus.Moved,
                    };
                    items.Add(item);
                    itemBySource[file.SourcePath] = item;
                }
            }
            catch (Exception ex)
            {
                failed++;
                errors.Add($"{file.SourcePath}: {ex.Message}");
                var item = new FinalFolderApplyItem
                {
                    SourcePath = file.SourcePath,
                    SourceFolder = file.SourceFolder,
                    TargetPath = file.TargetPath,
                    Status = FinalFolderApplyStatus.Failed,
                    Note = ex.Message,
                };
                items.Add(item);
                itemBySource[file.SourcePath] = item;
            }
        }

        if (manifest is not null)
        {
            var movedSources = new HashSet<string>(
                items
                    .Where(item => item.Status == FinalFolderApplyStatus.Moved)
                    .Select(item => item.SourcePath),
                StringComparer.OrdinalIgnoreCase);
            manifest.Entries.RemoveAll(entry => !movedSources.Contains(entry.SourcePath));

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
                errors.Add($"Could not save move manifest: {ex.Message}");
            }
        }

        string? writtenReport = null;
        try
        {
            Report(progress, "Writing report", processed, transferFiles.Count, reportPath);
            WriteReport(reportPath, plan, itemBySource);
            writtenReport = reportPath;
        }
        catch (Exception ex)
        {
            errors.Add($"Could not write report: {ex.Message}");
        }

        var skippedPlanCount = plan.Files.Count(file => file.Action is
            FinalFolderFileAction.SkipDuplicate or
            FinalFolderFileAction.AlreadyExists or
            FinalFolderFileAction.NameCollision or
            FinalFolderFileAction.ExcludedReview);

        return new FinalFolderApplyResult
        {
            CopiedCount = copied,
            MovedCount = moved,
            SkippedCount = skippedPlanCount + skipped,
            FailedCount = failed,
            IsCancelled = cancelled,
            ReportPath = writtenReport,
            ManifestPath = manifest is not null
                && manifest.Entries.Count > 0
                && File.Exists(manifestPath)
                ? manifestPath
                : null,
            Items = items,
            Errors = errors,
        };
    }

    public bool HasUndo(string finalRoot) => FindLatestManifest(finalRoot) is not null;

    public FinalFolderUndoResult UndoLast(
        string finalRoot,
        CancellationToken cancellationToken = default)
    {
        var latest = FindLatestManifest(finalRoot);
        if (latest is null)
        {
            return new FinalFolderUndoResult();
        }

        var manifest = latest.Manifest;
        var errors = new List<string>();
        var restored = 0;
        var skipped = 0;
        var failed = 0;

        for (var index = manifest.Entries.Count - 1; index >= 0; index--)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = manifest.Entries[index];
            try
            {
                if (!File.Exists(entry.TargetPath))
                {
                    manifest.Entries.RemoveAt(index);
                    skipped++;
                    continue;
                }

                if (File.Exists(entry.SourcePath))
                {
                    failed++;
                    errors.Add($"{entry.SourcePath}: original path is already occupied.");
                    continue;
                }

                var directory = Path.GetDirectoryName(entry.SourcePath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                File.Move(entry.TargetPath, entry.SourcePath);
                manifest.Entries.RemoveAt(index);
                restored++;
            }
            catch (Exception ex)
            {
                failed++;
                errors.Add($"{entry.SourcePath}: {ex.Message}");
            }
        }

        try
        {
            if (manifest.Entries.Count == 0)
            {
                TryDelete(latest.ManifestPath);
            }
            else
            {
                SaveManifest(latest.ManifestPath, manifest);
            }
        }
        catch (Exception ex)
        {
            errors.Add($"Could not update undo manifest: {ex.Message}");
        }

        return new FinalFolderUndoResult
        {
            RestoredCount = restored,
            SkippedCount = skipped,
            FailedCount = failed,
            Errors = errors,
        };
    }

    private void CreateFinalStructure(FinalFolderPlan plan, List<string> errors)
    {
        Directory.CreateDirectory(plan.FinalRoot);

        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (plan.CreateAllFolders)
        {
            foreach (var path in plan.FinalStructurePaths)
            {
                folders.Add(path);
            }
        }

        foreach (var row in plan.Rows)
        {
            if (!string.IsNullOrWhiteSpace(row.TargetFolder))
            {
                folders.Add(row.TargetFolder);
            }
        }

        foreach (var file in plan.Files)
        {
            if (!string.IsNullOrWhiteSpace(file.TargetFolder))
            {
                folders.Add(file.TargetFolder);
            }
        }

        foreach (var logical in folders)
        {
            if (!TryResolveFolder(plan.FinalRoot, logical, out var fullPath, out var error))
            {
                errors.Add($"Skipped folder '{logical}': {error}");
                continue;
            }

            try
            {
                Directory.CreateDirectory(fullPath);
            }
            catch (Exception ex)
            {
                errors.Add($"Could not create '{fullPath}': {ex.Message}");
            }
        }
    }

    private static bool TryResolveFolder(
        string finalRoot,
        string logical,
        out string fullPath,
        out string error)
    {
        fullPath = string.Empty;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(logical)
            || Path.IsPathRooted(logical)
            || logical.Contains(':'))
        {
            error = "invalid relative path";
            return false;
        }

        var relative = logical.Replace('/', '\\');
        try
        {
            fullPath = Path.GetFullPath(Path.Combine(finalRoot, relative));
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }

        var prefix = finalRoot.TrimEnd('\\') + "\\";
        if (!fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(fullPath, finalRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
        {
            error = "path escapes FINAL FOLDER";
            return false;
        }

        return true;
    }

    private static void CopyVerified(string source, string target)
    {
        File.Copy(source, target, overwrite: false);
        var sourceLength = new FileInfo(source).Length;
        var targetLength = new FileInfo(target).Length;
        if (sourceLength != targetLength)
        {
            TryDelete(target);
            throw new IOException("Copied file size does not match the source.");
        }
    }

    private static void MoveVerified(string source, string target)
    {
        try
        {
            File.Move(source, target);
        }
        catch (IOException)
        {
            // Cross-volume move fallback: copy, verify content, then delete source.
            CopyVerified(source, target);
            var sourceHash = ContentHasher.Sha256File(source);
            var targetHash = ContentHasher.Sha256File(target);
            if (!string.Equals(sourceHash, targetHash, StringComparison.OrdinalIgnoreCase))
            {
                TryDelete(target);
                throw new IOException("Copied file verification failed; source was kept.");
            }

            File.Delete(source);
        }
    }

    private static void WriteReport(
        string reportPath,
        FinalFolderPlan plan,
        IReadOnlyDictionary<string, FinalFolderApplyItem> itemBySource)
    {
        var directory = Path.GetDirectoryName(reportPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using var writer = new StreamWriter(
            reportPath,
            append: false,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        writer.WriteLine("Source File,Source Folder,Target Folder,Target File,Action,Status,Reason,Size,SHA256,Review");

        foreach (var file in plan.Files)
        {
            itemBySource.TryGetValue(file.SourcePath, out var item);

            var status = item?.Status switch
            {
                FinalFolderApplyStatus.Copied => "Copied",
                FinalFolderApplyStatus.Moved => "Moved",
                FinalFolderApplyStatus.Skipped => "Skipped",
                FinalFolderApplyStatus.Failed => "Failed",
                FinalFolderApplyStatus.Cancelled => "Cancelled",
                _ => PlanStatus(file.Action),
            };

            var reason = !string.IsNullOrWhiteSpace(item?.Note) ? item!.Note : file.Reason;
            writer.WriteLine(string.Join(",",
                Csv(file.SourcePath),
                Csv(file.SourceFolder),
                Csv(file.TargetFolder),
                Csv(Path.GetFileName(file.TargetPath)),
                Csv(plan.CopyMode ? "Copy" : "Move"),
                Csv(status),
                Csv(reason),
                file.Size.ToString(),
                Csv(file.Hash),
                Csv(file.IsReviewRow ? "Yes" : "No")));
        }
    }

    private static string PlanStatus(FinalFolderFileAction action) => action switch
    {
        FinalFolderFileAction.Transfer => "Not processed",
        FinalFolderFileAction.SkipDuplicate => "Skipped duplicate",
        FinalFolderFileAction.AlreadyExists => "Already exists",
        FinalFolderFileAction.NameCollision => "Name collision",
        FinalFolderFileAction.Missing => "Missing",
        FinalFolderFileAction.Error => "Error",
        FinalFolderFileAction.ExcludedReview => "Excluded (Review)",
        _ => action.ToString(),
    };

    private LatestManifest? FindLatestManifest(string finalRoot)
    {
        if (!Directory.Exists(_dataRoot))
        {
            return null;
        }

        var normalized = finalRoot.TrimEnd('\\', '/');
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
                    var manifest = JsonSerializer.Deserialize<FinalFolderManifest>(
                        File.ReadAllText(manifestPath),
                        JsonOptions);
                    if (manifest is null
                        || manifest.Entries.Count == 0
                        || !string.Equals(
                            manifest.FinalRoot.TrimEnd('\\', '/'),
                            normalized,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    return new LatestManifest(manifestPath, manifest);
                }
                catch
                {
                    // Try the next run.
                }
            }
        }
        catch
        {
            // No undo available.
        }

        return null;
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

    private static void SaveManifest(string manifestPath, FinalFolderManifest manifest)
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

    private static string Csv(string value) =>
        $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";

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

    private static void Report(
        IProgress<FinalFolderProgress>? progress,
        string phase,
        int processed,
        int total,
        string current)
    {
        try
        {
            progress?.Report(new FinalFolderProgress
            {
                Phase = phase,
                Processed = processed,
                Total = total,
                CurrentFile = current,
            });
        }
        catch
        {
            // Progress must never fail a run.
        }
    }

    private sealed class LatestManifest
    {
        public LatestManifest(string path, FinalFolderManifest manifest)
        {
            ManifestPath = path;
            Manifest = manifest;
        }

        public string ManifestPath { get; }

        public FinalFolderManifest Manifest { get; }
    }

    internal sealed class FinalFolderManifest
    {
        public string FinalRoot { get; set; } = string.Empty;

        public DateTime CreatedAtUtc { get; set; }

        public List<FinalFolderManifestEntry> Entries { get; set; } = new();
    }

    internal sealed class FinalFolderManifestEntry
    {
        public string SourcePath { get; set; } = string.Empty;

        public string TargetPath { get; set; } = string.Empty;

        public long Size { get; set; }
    }
}
