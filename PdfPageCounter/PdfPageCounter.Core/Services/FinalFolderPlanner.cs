using System.Security;
using PdfPageCounter.Core.Models;

namespace PdfPageCounter.Core.Services;

/// <summary>
/// Reads the mapping rows, scans source PDFs, checks target-name collisions and
/// produces a preview before any file is copied or moved.
/// </summary>
public sealed class FinalFolderPlanner
{
    private const string FinalFolderName = "FINAL FOLDER";

    public FinalFolderPlan BuildPlan(
        FinalFolderMappingDocument mapping,
        string destinationParent,
        bool copyMode,
        bool copyOneDuplicate,
        bool includeReview,
        bool createAllFolders,
        CancellationToken cancellationToken = default,
        IProgress<FinalFolderProgress>? progress = null)
    {
        if (string.IsNullOrWhiteSpace(destinationParent))
        {
            throw new InvalidOperationException("Choose the folder where FINAL FOLDER should be created.");
        }

        var parent = Path.GetFullPath(destinationParent.Trim());
        if (!Directory.Exists(parent))
        {
            throw new DirectoryNotFoundException($"Destination parent folder not found: {parent}");
        }

        var finalRoot = ResolveFinalRoot(parent);
        var warnings = new List<string>(mapping.Warnings);
        var rowWorks = new List<RowWork>();

        // Refuse to publish inside a source folder (would copy into the input tree).
        foreach (var sourceFolder in mapping.Rows
                     .Select(row => row.SourceFolder)
                     .Where(path => !string.IsNullOrWhiteSpace(path))
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var sourceFull = Path.GetFullPath(sourceFolder).TrimEnd('\\', '/');
            if (IsSameOrSubPath(finalRoot, sourceFull))
            {
                throw new InvalidOperationException(
                    $"FINAL FOLDER cannot be created inside the source tree: {finalRoot}");
            }
        }

        var totalRows = mapping.Rows.Count;
        var processedRows = 0;

        foreach (var row in mapping.Rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            processedRows++;
            if (processedRows == totalRows || processedRows % 25 == 0)
            {
                Report(progress, "Scanning source folders", processedRows, totalRows, row.SourceFolder);
            }

            var target = NormalizeLogicalPath(row.TargetFolder);
            var isReview = IsReview(row.Review);
            var source = row.SourceFolder.Trim();

            if (!IsSafeRelativePath(target, out var targetError))
            {
                warnings.Add($"'{source}': invalid target folder '{row.TargetFolder}' ({targetError}).");
                rowWorks.Add(new RowWork
                {
                    Row = row,
                    Source = source,
                    Target = target,
                    IsReview = isReview,
                    Included = false,
                    Error = $"Invalid target folder: {targetError}",
                });
                continue;
            }

            var work = new RowWork
            {
                Row = row,
                Source = source,
                Target = target,
                IsReview = isReview,
                Included = includeReview || !isReview,
            };

            if (!Directory.Exists(source))
            {
                work.Missing = true;
                warnings.Add($"Source folder not found: {source}");
                rowWorks.Add(work);
                continue;
            }

            List<string> pdfFiles;
            try
            {
                pdfFiles = Directory
                    .EnumerateFiles(source, "*", SearchOption.TopDirectoryOnly)
                    .Where(path => Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch (Exception ex) when (IsFolderError(ex))
            {
                work.Missing = true;
                warnings.Add($"Cannot read source folder '{source}': {ex.Message}");
                rowWorks.Add(work);
                continue;
            }

            if (row.DirectPdfCount.HasValue && row.DirectPdfCount.Value != pdfFiles.Count)
            {
                warnings.Add(
                    $"'{source}': mapping says {row.DirectPdfCount.Value} PDF(s), scan found {pdfFiles.Count}.");
            }

            foreach (var pdf in pdfFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                FileInfo info;
                try
                {
                    info = new FileInfo(pdf);
                    if (!info.Exists)
                    {
                        continue;
                    }
                }
                catch (Exception ex) when (IsFolderError(ex))
                {
                    warnings.Add($"Cannot read PDF '{pdf}': {ex.Message}");
                    continue;
                }

                if (!TryBuildTargetPath(finalRoot, target, info.Name, out var targetPath, out var pathError))
                {
                    warnings.Add($"'{pdf}': invalid target path ({pathError}).");
                    continue;
                }

                var plan = new FinalFolderFilePlan
                {
                    SourcePath = pdf,
                    SourceFolder = source,
                    TargetFolder = target,
                    TargetPath = targetPath,
                    Size = info.Length,
                    Action = work.Included
                        ? FinalFolderFileAction.Transfer
                        : FinalFolderFileAction.ExcludedReview,
                    Reason = work.Included ? string.Empty : "Excluded by Review setting.",
                    IsReviewRow = isReview,
                };

                work.Files.Add(plan);
            }

            rowWorks.Add(work);
        }

        var includedFiles = rowWorks
            .Where(work => work.Included)
            .SelectMany(work => work.Files)
            .ToList();

        // Existing files under FINAL FOLDER matter for reruns.
        var existingTargets = new Dictionary<string, ExistingTarget>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(finalRoot))
        {
            Report(progress, "Scanning existing target folder", 0, 1, finalRoot);
            try
            {
                foreach (var existing in Directory.EnumerateFiles(finalRoot, "*", SearchOption.AllDirectories))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!Path.GetExtension(existing).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var relative = Path.GetRelativePath(finalRoot, existing);
                    var relativeFolder = Path.GetDirectoryName(relative)?.Replace('\\', '/') ?? string.Empty;
                    var key = TargetKey(relativeFolder, Path.GetFileName(existing));
                    if (!existingTargets.ContainsKey(key))
                    {
                        var length = 0L;
                        try { length = new FileInfo(existing).Length; } catch { /* best effort */ }
                        existingTargets[key] = new ExistingTarget(existing, length);
                    }
                }
            }
            catch (Exception ex) when (IsFolderError(ex))
            {
                warnings.Add($"Could not scan existing FINAL FOLDER: {ex.Message}");
            }
        }

        var groups = includedFiles
            .GroupBy(file => TargetKey(file.TargetFolder, Path.GetFileName(file.TargetPath)), StringComparer.OrdinalIgnoreCase)
            .ToList();
        var processedGroups = 0;

        foreach (var group in groups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            processedGroups++;
            if (processedGroups == groups.Count || processedGroups % 250 == 0)
            {
                Report(progress, "Checking duplicate target names", processedGroups, groups.Count, group.Key);
            }

            var files = group
                .OrderBy(file => file.SourcePath, StringComparer.OrdinalIgnoreCase)
                .ToList();
            existingTargets.TryGetValue(group.Key, out var existing);

            if (existing is not null)
            {
                // Never overwrite. A small sampled fingerprint is only used to
                // label the result; the action is safe either way.
                var existingFingerprint = existing.Size > 0
                    ? SafeQuickHash(existing.Path)
                    : string.Empty;

                foreach (var file in files)
                {
                    var identical = false;
                    if (file.Size == existing.Size && existingFingerprint.Length > 0)
                    {
                        file.Hash = SafeQuickHash(file.SourcePath);
                        identical = file.Hash.Length > 0
                            && string.Equals(file.Hash, existingFingerprint, StringComparison.OrdinalIgnoreCase);
                    }

                    file.Action = identical
                        ? FinalFolderFileAction.AlreadyExists
                        : FinalFolderFileAction.NameCollision;
                    file.Reason = identical
                        ? "Target already exists with matching size/content."
                        : "Target already exists; not overwritten.";
                }

                continue;
            }

            if (files.Count == 1)
            {
                files[0].Action = FinalFolderFileAction.Transfer;
                continue;
            }

            if (copyOneDuplicate)
            {
                files[0].Action = FinalFolderFileAction.Transfer;
                files[0].Reason = "First copy selected; other duplicate names will be left in source.";

                foreach (var extra in files.Skip(1))
                {
                    extra.Action = FinalFolderFileAction.SkipDuplicate;
                    extra.Reason = "Duplicate target name; another copy is being transferred.";
                }
            }
            else
            {
                foreach (var file in files)
                {
                    file.Action = FinalFolderFileAction.SkipDuplicate;
                    file.Reason = "Duplicate target name; configured to skip all duplicates.";
                }
            }
        }

        // Build folder-level preview rows.
        var rows = new List<FinalFolderRowPreview>();
        var missingRows = 0;
        foreach (var work in rowWorks.OrderBy(item => item.Source, StringComparer.OrdinalIgnoreCase))
        {
            var files = work.Files;
            var transfer = files.Count(file => file.Action == FinalFolderFileAction.Transfer);
            var skipped = files.Count(file => file.Action is
                FinalFolderFileAction.SkipDuplicate or
                FinalFolderFileAction.AlreadyExists or
                FinalFolderFileAction.NameCollision or
                FinalFolderFileAction.Error);
            var excluded = files.Count(file => file.Action == FinalFolderFileAction.ExcludedReview);

            string status;
            if (work.Missing)
            {
                status = "Missing source";
                missingRows++;
            }
            else if (work.Error is not null)
            {
                status = "Error";
            }
            else if (!work.Included)
            {
                status = "Excluded (Review)";
            }
            else if (files.Count == 0)
            {
                status = "No PDFs";
            }
            else if (transfer > 0 && skipped > 0)
            {
                status = "Partial";
            }
            else if (transfer > 0)
            {
                status = "Ready";
            }
            else
            {
                status = "All skipped";
            }

            var notes = new List<string>();
            if (work.Error is not null) notes.Add(work.Error);
            if (work.Missing && work.Row.DirectPdfCount is > 0)
            {
                notes.Add($"Mapping expected {work.Row.DirectPdfCount.Value} PDF(s).");
            }
            if (work.Included && files.Count > 0)
            {
                notes.Add($"{files.Count:N0} PDF(s): {transfer:N0} to transfer, {skipped:N0} skipped.");
            }
            if (excluded > 0)
            {
                notes.Add($"{excluded:N0} excluded review PDF(s).");
            }
            if (work.IsReview) notes.Add("Review row included.");

            rows.Add(new FinalFolderRowPreview
            {
                SourceFolder = work.Source,
                TargetFolder = work.Target,
                PdfCount = files.Count,
                TransferCount = transfer,
                SkipCount = skipped,
                MissingCount = work.Missing ? Math.Max(0, work.Row.DirectPdfCount ?? 0) : 0,
                Status = status,
                Notes = string.Join(" ", notes),
                IsReviewRow = work.IsReview,
                SampleFiles = files
                    .Select(file => Path.GetFileName(file.SourcePath))
                    .Take(3)
                    .ToList(),
            });
        }

        var allFiles = rowWorks.SelectMany(work => work.Files).ToList();
        var structurePaths = new List<string>();
        var structureSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in mapping.FinalStructurePaths.Concat(rows.Select(row => row.TargetFolder)))
        {
            var normalized = NormalizeLogicalPath(path);
            if (normalized.Length > 0
                && IsSafeRelativePath(normalized, out _)
                && structureSeen.Add(normalized))
            {
                structurePaths.Add(normalized);
            }
        }

        return new FinalFolderPlan
        {
            MappingPath = mapping.MappingPath,
            DestinationParent = parent,
            FinalRoot = finalRoot,
            CopyMode = copyMode,
            CopyOneDuplicate = copyOneDuplicate,
            IncludeReview = includeReview,
            CreateAllFolders = createAllFolders,
            Rows = rows,
            Files = allFiles,
            FinalStructurePaths = structurePaths,
            Warnings = warnings,
            MissingRowCount = missingRows,
        };
    }

    private static string ResolveFinalRoot(string parent)
    {
        var trimmed = parent.TrimEnd('\\', '/');
        var leaf = Path.GetFileName(trimmed);
        return string.Equals(leaf, FinalFolderName, StringComparison.OrdinalIgnoreCase)
            ? trimmed
            : Path.Combine(trimmed, FinalFolderName);
    }

    private static bool IsReview(string value) =>
        value.Trim().Equals("Yes", StringComparison.OrdinalIgnoreCase)
        || value.Trim().Equals("Y", StringComparison.OrdinalIgnoreCase)
        || value.Trim().Equals("TRUE", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeLogicalPath(string path) =>
        path.Replace('\\', '/').Trim().Trim('/');

    private static bool IsSafeRelativePath(string path, out string error)
    {
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(path))
        {
            error = "empty path";
            return false;
        }

        if (Path.IsPathRooted(path)
            || path.StartsWith("\\", StringComparison.Ordinal)
            || path.Contains(':'))
        {
            error = "absolute path";
            return false;
        }

        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            error = "empty path";
            return false;
        }

        foreach (var part in parts)
        {
            if (part is "." or "..")
            {
                error = "relative traversal is not allowed";
                return false;
            }
            if (part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                error = $"invalid character in '{part}'";
                return false;
            }
        }

        return true;
    }

    private static bool TryBuildTargetPath(
        string finalRoot,
        string targetFolder,
        string fileName,
        out string targetPath,
        out string error)
    {
        targetPath = string.Empty;
        error = string.Empty;
        var relative = targetFolder.Replace('/', '\\');
        var combined = Path.Combine(finalRoot, relative, fileName);
        try
        {
            targetPath = Path.GetFullPath(combined);
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }

        var prefix = finalRoot.TrimEnd('\\') + "\\";
        if (!targetPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            error = "target escapes FINAL FOLDER";
            return false;
        }

        return true;
    }

    private static string TargetKey(string targetFolder, string fileName) =>
        NormalizeLogicalPath(targetFolder).ToUpperInvariant() + "|" + fileName.ToUpperInvariant();

    private static string SafeQuickHash(string path)
    {
        try
        {
            return ContentHasher.QuickFingerprint(path, sampleBytes: 8 * 1024);
        }
        catch
        {
            return string.Empty;
        }
    }

    private static bool IsSameOrSubPath(string child, string parent)
    {
        var childNorm = child.TrimEnd('\\', '/');
        var parentNorm = parent.TrimEnd('\\', '/');
        if (string.Equals(childNorm, parentNorm, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return childNorm.StartsWith(parentNorm + "\\", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsFolderError(Exception ex) =>
        ex is UnauthorizedAccessException
            or IOException
            or SecurityException
            or PathTooLongException;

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
            // Progress must never fail a plan.
        }
    }

    private sealed class RowWork
    {
        public FinalFolderMappingRow Row { get; init; } = new();

        public string Source { get; init; } = string.Empty;

        public string Target { get; init; } = string.Empty;

        public bool IsReview { get; init; }

        public bool Included { get; init; }

        public bool Missing { get; set; }

        public string? Error { get; init; }

        public List<FinalFolderFilePlan> Files { get; } = new();
    }

    private sealed record ExistingTarget(string Path, long Size);
}
