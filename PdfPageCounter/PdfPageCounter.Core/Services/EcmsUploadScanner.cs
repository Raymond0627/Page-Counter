using PdfPageCounter.Core.Models;

namespace PdfPageCounter.Core.Services;

/// <summary>
/// Turns dropped files/folders into a flat list of PDF upload candidates,
/// recreating the dropped folder structure in ECMS. Only PDFs are considered;
/// non-PDFs, empty folders and reparse points are skipped.
/// </summary>
public sealed class EcmsUploadScanner
{
    private static readonly EnumerationOptions EnumerationOptions = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = false,
        ReturnSpecialDirectories = false,
        AttributesToSkip = 0,
    };

    public EcmsScanResult Scan(
        IReadOnlyList<string> droppedPaths,
        string destinationPath,
        bool preserveRootFolderName,
        CancellationToken cancellationToken = default,
        Action<EcmsUploadProgress>? progress = null)
    {
        var destination = EcmsPath.Normalize(destinationPath);
        var candidates = new List<EcmsUploadCandidate>();
        var warnings = new List<string>();
        var roots = new List<string>();
        var seenSources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var skippedNonPdf = 0;
        var skippedFolders = 0;
        var cancelled = false;
        var processed = 0;

        foreach (var rawPath in droppedPaths)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                continue;
            }

            if (cancellationToken.IsCancellationRequested)
            {
                cancelled = true;
                break;
            }

            var path = NetworkPathValidator.Normalize(rawPath);
            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            try
            {
                if (File.Exists(path))
                {
                    roots.Add(path);
                    if (!IsPdf(path))
                    {
                        skippedNonPdf++;
                        warnings.Add($"Skipped non-PDF file: {path}");
                        continue;
                    }

                    if (TryCreateCandidate(
                            path,
                            Path.GetDirectoryName(path) ?? path,
                            string.Empty,
                            destination,
                            null,
                            string.Empty,
                            warnings,
                            out var fileCandidate))
                    {
                        AddCandidate(fileCandidate!, candidates, seenSources);
                        processed++;
                        Report(progress, processed, candidates.Count, path);
                    }
                    else
                    {
                        skippedNonPdf++;
                    }

                    continue;
                }

                if (!Directory.Exists(path))
                {
                    warnings.Add($"Dropped path does not exist or is not reachable: {path}");
                    continue;
                }

                roots.Add(path);
                var rootInfo = new DirectoryInfo(path);
                var rootName = rootInfo.Name;
                var rootPrefixRaw = preserveRootFolderName ? rootName : string.Empty;
                var rootPrefixSanitized = preserveRootFolderName
                    ? EcmsPath.SanitizeSegment(rootName)
                    : string.Empty;
                var rootNote = preserveRootFolderName &&
                               !string.Equals(rootPrefixSanitized, rootName, StringComparison.Ordinal)
                    ? $"{rootName} -> {rootPrefixSanitized}"
                    : string.Empty;

                var stack = new Stack<FolderWork>();
                stack.Push(new FolderWork(
                    path,
                    rootPrefixRaw,
                    rootPrefixSanitized,
                    rootNote));

                while (stack.Count > 0)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        cancelled = true;
                        break;
                    }

                    var folder = stack.Pop();
                    IEnumerable<string> files;
                    IEnumerable<string> directories;

                    try
                    {
                        files = Directory.EnumerateFiles(folder.FullPath, "*", EnumerationOptions);
                        directories = Directory.EnumerateDirectories(folder.FullPath, "*", EnumerationOptions);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        skippedFolders++;
                        warnings.Add($"Skipped unreadable folder: {folder.FullPath} ({ex.Message})");
                        continue;
                    }

                    try
                    {
                        foreach (var file in files)
                        {
                            if (cancellationToken.IsCancellationRequested)
                            {
                                cancelled = true;
                                break;
                            }

                            FileAttributes attributes;
                            try
                            {
                                attributes = File.GetAttributes(file);
                            }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                            {
                                warnings.Add($"Skipped unreadable file: {file} ({ex.Message})");
                                continue;
                            }

                            if (attributes.HasFlag(FileAttributes.ReparsePoint))
                            {
                                skippedNonPdf++;
                                continue;
                            }

                            if (!IsPdf(file))
                            {
                                skippedNonPdf++;
                                continue;
                            }

                            if (TryCreateCandidate(
                                    file,
                                    path,
                                    folder.RelativeRaw,
                                    destination,
                                    folder.SanitizedRelative,
                                    folder.SanitiseNote,
                                    warnings,
                                    out var candidate))
                            {
                                AddCandidate(candidate!, candidates, seenSources);
                                processed++;
                                if (processed % 25 == 0 || processed == 1)
                                {
                                    Report(progress, processed, candidates.Count, file);
                                }
                            }
                            else
                            {
                                skippedNonPdf++;
                            }
                        }

                        if (cancelled)
                        {
                            break;
                        }

                        foreach (var directory in directories)
                        {
                            if (cancellationToken.IsCancellationRequested)
                            {
                                cancelled = true;
                                break;
                            }

                            FileAttributes attributes;
                            try
                            {
                                attributes = File.GetAttributes(directory);
                            }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                            {
                                skippedFolders++;
                                warnings.Add($"Skipped unreadable folder: {directory} ({ex.Message})");
                                continue;
                            }

                            if (attributes.HasFlag(FileAttributes.ReparsePoint))
                            {
                                skippedFolders++;
                                warnings.Add($"Skipped reparse-point folder: {directory}");
                                continue;
                            }

                            var name = Path.GetFileName(directory);
                            var rawRelative = CombineRelative(folder.RelativeRaw, name);
                            var sanitizedName = EcmsPath.SanitizeSegment(name);
                            var sanitizedRelative = CombineRelative(folder.SanitizedRelative, sanitizedName);
                            var note = folder.SanitiseNote;
                            if (!string.Equals(sanitizedName, name, StringComparison.Ordinal))
                            {
                                note = string.IsNullOrEmpty(note)
                                    ? $"{name} -> {sanitizedName}"
                                    : note + "; " + $"{name} -> {sanitizedName}";
                            }

                            stack.Push(new FolderWork(
                                directory,
                                rawRelative,
                                sanitizedRelative,
                                note));
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        skippedFolders++;
                        warnings.Add($"Skipped unreadable folder: {folder.FullPath} ({ex.Message})");
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                warnings.Add($"Could not read dropped path: {path} ({ex.Message})");
            }

            if (cancelled)
            {
                break;
            }
        }

        if (candidates.Count == 0 && !cancelled)
        {
            warnings.Add("No PDF files were found in the dropped item(s).");
        }

        var adjustedFolders = candidates
            .Where(candidate => candidate.FolderNameWasSanitised)
            .Select(candidate => candidate.SanitiseNote)
            .Where(note => !string.IsNullOrWhiteSpace(note))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (adjustedFolders.Count > 0)
        {
            warnings.Add("ECMS folder names were adjusted: " + string.Join("; ", adjustedFolders.Take(10)) +
                         (adjustedFolders.Count > 10 ? "…" : string.Empty));
        }

        candidates.Sort((left, right) =>
        {
            var folder = string.Compare(left.EcmsFolder, right.EcmsFolder, StringComparison.OrdinalIgnoreCase);
            return folder != 0
                ? folder
                : string.Compare(left.FileName, right.FileName, StringComparison.OrdinalIgnoreCase);
        });

        return new EcmsScanResult
        {
            Candidates = candidates,
            Warnings = warnings,
            DroppedRoots = roots,
            SkippedNonPdfCount = skippedNonPdf,
            SkippedFolderCount = skippedFolders,
            IsCancelled = cancelled,
        };
    }

    private static bool TryCreateCandidate(
        string filePath,
        string localRoot,
        string relativeRawFolder,
        string destination,
        string? sanitizedRelativeFolder,
        string sanitiseNote,
        List<string> warnings,
        out EcmsUploadCandidate? candidate)
    {
        candidate = null;

        try
        {
            var info = new FileInfo(filePath);
            var relativeFolder = sanitizedRelativeFolder ?? string.Empty;
            var ecmsFolder = relativeFolder.Length == 0
                ? destination
                : EcmsPath.Combine(destination, relativeFolder.Split('/'));

            var rawName = Path.GetFileName(filePath);
            candidate = new EcmsUploadCandidate
            {
                SourcePath = filePath,
                SourceRoot = localRoot,
                RelativePath = string.IsNullOrEmpty(relativeRawFolder)
                    ? rawName
                    : relativeRawFolder.Replace('\\', '/') + "/" + rawName,
                EcmsFolder = ecmsFolder,
                FileName = rawName,
                Size = info.Length,
                LastWriteUtc = info.LastWriteTimeUtc,
                FolderNameWasSanitised = !string.IsNullOrEmpty(sanitiseNote),
                SanitiseNote = sanitiseNote,
            };
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warnings.Add($"Skipped unreadable file: {filePath} ({ex.Message})");
            return false;
        }
    }

    private static void AddCandidate(
        EcmsUploadCandidate candidate,
        List<EcmsUploadCandidate> candidates,
        HashSet<string> seenSources)
    {
        if (seenSources.Add(candidate.SourcePath))
        {
            candidates.Add(candidate);
        }
    }

    private static string CombineRelative(string parent, string name) =>
        string.IsNullOrEmpty(parent) ? name : parent + "/" + name;

    private static bool IsPdf(string path) =>
        string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase);

    private static void Report(
        Action<EcmsUploadProgress>? progress,
        int processed,
        int found,
        string currentFile)
    {
        progress?.Invoke(new EcmsUploadProgress
        {
            Phase = "Scanning",
            Processed = processed,
            Total = found,
            CurrentFile = currentFile,
            Message = $"{found:N0} PDF(s) found",
        });
    }

    private sealed record FolderWork(
        string FullPath,
        string RelativeRaw,
        string SanitizedRelative,
        string SanitiseNote);
}
