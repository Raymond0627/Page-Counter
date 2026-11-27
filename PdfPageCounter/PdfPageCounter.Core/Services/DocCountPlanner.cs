using System.Collections.Concurrent;
using System.Security;
using PdfPageCounter.Core.Models;

namespace PdfPageCounter.Core.Services;

/// <summary>
/// Builds a Renumber plan. Filenames have one of two shapes:
///   NNNN_DIV_COMPANY.pdf
///   YYYYMMNNNN_DIV_COMPANY.pdf
///
/// Files are grouped by date prefix + division + company. Existing unique
/// document counts are kept. When a count collides, identical copies are
/// skipped and distinct documents receive the first free count at or above the
/// group's lowest existing count.
/// </summary>
public sealed class DocCountPlanner
{
    private readonly bool _verifyContent;

    /// <param name="verifyContent">
    /// False uses a fast size + modified-time check for backup copies. True
    /// samples and compares file content, which is slower on large trees.
    /// </param>
    public DocCountPlanner(bool verifyContent = true)
    {
        _verifyContent = verifyContent;
    }

    public RenamePlan BuildPlan(
        string rootPath,
        CancellationToken cancellationToken = default,
        IProgress<RenameProgress>? progress = null)
    {
        var root = Path.GetFullPath(rootPath);
        if (!Directory.Exists(root))
        {
            throw new DirectoryNotFoundException($"Folder does not exist: {root}");
        }

        var files = new List<SourceFile>();
        var skippedItems = new List<RenameSkippedFile>();
        var skippedFolders = new List<string>();
        var stack = new Stack<string>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var directoriesSeen = 0;
        var pdfsSeen = 0;

        stack.Push(root);

        while (stack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = stack.Pop();
            if (!visited.Add(directory))
            {
                continue;
            }

            DirectoryInfo info;
            try
            {
                info = new DirectoryInfo(directory);
                if (!info.Exists)
                {
                    continue;
                }

                if (!string.Equals(directory, root, StringComparison.OrdinalIgnoreCase)
                    && IsHiddenOrSystem(info.Attributes))
                {
                    continue;
                }
            }
            catch (Exception ex) when (IsFolderError(ex))
            {
                skippedFolders.Add(directory);
                continue;
            }

            directoriesSeen++;

            try
            {
                foreach (var file in info.EnumerateFiles())
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    try
                    {
                        if (IsHiddenOrSystem(file.Attributes))
                        {
                            continue;
                        }

                        if (!string.Equals(file.Extension, ".pdf", StringComparison.OrdinalIgnoreCase))
                        {
                            skippedItems.Add(new RenameSkippedFile
                            {
                                Path = file.FullName,
                                Reason = "Skipped (not PDF)",
                            });
                            continue;
                        }

                        pdfsSeen++;

                        if (!DocNameParser.TryParse(file.Name, out var parsed, out var parseError)
                            || parsed is null)
                        {
                            skippedItems.Add(new RenameSkippedFile
                            {
                                Path = file.FullName,
                                Reason = "Invalid filename: " + parseError,
                            });
                            continue;
                        }

                        files.Add(new SourceFile
                        {
                            SourcePath = file.FullName,
                            DirectoryPath = file.DirectoryName ?? directory,
                            CurrentName = file.Name,
                            Parsed = parsed,
                            Size = file.Length,
                            LastWriteTimeUtcTicks = file.LastWriteTimeUtc.Ticks,
                        });
                    }
                    catch (Exception ex) when (IsFolderError(ex))
                    {
                        skippedItems.Add(new RenameSkippedFile
                        {
                            Path = file.FullName,
                            Reason = "Skipped (unreadable)",
                        });
                    }
                }
            }
            catch (Exception ex) when (IsFolderError(ex))
            {
                skippedFolders.Add(directory);
            }

            ReportProgress(progress, new RenameProgress
            {
                DirectoriesSeen = directoriesSeen,
                PdfsFound = pdfsSeen,
                CurrentDirectory = directory,
            });

            try
            {
                foreach (var child in info.EnumerateDirectories())
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    if (IsHiddenOrSystem(child.Attributes) || IsReparsePoint(child.Attributes))
                    {
                        continue;
                    }

                    stack.Push(child.FullName);
                }
            }
            catch (Exception ex) when (IsFolderError(ex))
            {
                skippedFolders.Add(directory);
            }
        }

        var candidates = new List<RenameCandidate>();
        var groupList = files
            .GroupBy(file => file.Parsed.GroupKey)
            .OrderBy(group => group.Key.DatePrefix, StringComparer.Ordinal)
            .ThenBy(group => group.Key.DivisionKey, StringComparer.Ordinal)
            .ThenBy(group => group.Key.CompanyKey, StringComparer.Ordinal)
            .Select(group => group.ToList())
            .ToList();

        var analysisTotal = groupList.Count(group =>
            group.GroupBy(file => file.Parsed.Count).Any(countGroup => countGroup.Count() > 1));
        var analysisDone = 0;

        // Compute the sampled fingerprint once per file that shares a size with
        // another file at the same document count. Unique-size files need no
        // disk read at all.
        var fingerprintCandidates = groupList
            .SelectMany(group => group
                .GroupBy(file => file.Parsed.Count)
                .Where(countGroup => countGroup.Count() > 1)
                .SelectMany(countGroup => countGroup
                    .GroupBy(file => file.Size)
                    .Where(sizeGroup => sizeGroup.Count() > 1)
                    .SelectMany(sizeGroup => sizeGroup)))
            .ToList();

        var fingerprints = new ConcurrentDictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

        if (_verifyContent && fingerprintCandidates.Count > 0)
        {
            var fingerprinted = 0;
            ReportProgress(progress, new RenameProgress
            {
                Phase = "Fingerprinting",
                DirectoriesSeen = directoriesSeen,
                PdfsFound = pdfsSeen,
                ProcessedGroups = 0,
                TotalGroups = fingerprintCandidates.Count,
                CurrentDirectory = "Fingerprinting duplicate candidates",
            });

            Parallel.ForEach(
                fingerprintCandidates,
                new ParallelOptions
                {
                    CancellationToken = cancellationToken,
                    MaxDegreeOfParallelism = Math.Max(1, Math.Min(4, Environment.ProcessorCount)),
                },
                file =>
                {
                    string? fingerprint = null;
                    try
                    {
                        fingerprint = ContentHasher.QuickFingerprint(
                            file.SourcePath,
                            sampleBytes: 4 * 1024);
                    }
                    catch
                    {
                        // A file that cannot be sampled becomes its own content group.
                    }

                    fingerprints[file.SourcePath] = fingerprint;
                    var done = Interlocked.Increment(ref fingerprinted);
                    if (done == fingerprintCandidates.Count || done % 500 == 0)
                    {
                        ReportProgress(progress, new RenameProgress
                        {
                            Phase = "Fingerprinting",
                            DirectoriesSeen = directoriesSeen,
                            PdfsFound = pdfsSeen,
                            ProcessedGroups = done,
                            TotalGroups = fingerprintCandidates.Count,
                            CurrentDirectory = "Fingerprinting duplicate candidates",
                        });
                    }
                });
        }

        if (analysisTotal > 0)
        {
            ReportProgress(progress, new RenameProgress
            {
                Phase = "Analyzing",
                DirectoriesSeen = directoriesSeen,
                PdfsFound = pdfsSeen,
                ProcessedGroups = 0,
                TotalGroups = analysisTotal,
                CurrentDirectory = "Analyzing duplicate document counts",
            });
        }

        foreach (var group in groupList)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var hasCollision = group
                .GroupBy(file => file.Parsed.Count)
                .Any(countGroup => countGroup.Count() > 1);

            BuildGroupCandidates(group, candidates, fingerprints, _verifyContent, cancellationToken, progress);

            if (hasCollision)
            {
                analysisDone++;
                if (analysisDone == analysisTotal || analysisDone % 25 == 0)
                {
                    ReportProgress(progress, new RenameProgress
                    {
                        Phase = "Analyzing",
                        DirectoriesSeen = directoriesSeen,
                        PdfsFound = pdfsSeen,
                        ProcessedGroups = analysisDone,
                        TotalGroups = analysisTotal,
                        CurrentDirectory = "Analyzing duplicate document counts",
                    });
                }
            }
        }

        candidates.Sort(static (first, second) =>
        {
            var byDirectory = StringComparer.OrdinalIgnoreCase.Compare(
                first.DirectoryPath, second.DirectoryPath);
            return byDirectory != 0
                ? byDirectory
                : StringComparer.OrdinalIgnoreCase.Compare(first.CurrentName, second.CurrentName);
        });

        return new RenamePlan
        {
            RootPath = root,
            Candidates = candidates,
            TotalPdfsSeen = pdfsSeen,
            SkippedItems = skippedItems,
            SkippedFolders = skippedFolders,
        };
    }

    private void BuildGroupCandidates(
        List<SourceFile> group,
        List<RenameCandidate> output,
        IReadOnlyDictionary<string, string?> fingerprints,
        bool verifyContent,
        CancellationToken cancellationToken,
        IProgress<RenameProgress>? progress)
    {
        var byCount = group
            .GroupBy(file => file.Parsed.Count)
            .ToDictionary(g => g.Key, g => g.OrderBy(f => f.SourcePath, StringComparer.OrdinalIgnoreCase).ToList());

        var usedCounts = new HashSet<int>(byCount.Keys);
        var minCount = usedCounts.Min();

        int NextFreeCount()
        {
            for (var count = minCount; count <= 9999; count++)
            {
                if (usedCounts.Add(count))
                {
                    return count;
                }
            }

            return -1;
        }

        foreach (var count in byCount.Keys.OrderBy(value => value))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var files = byCount[count];

            if (files.Count == 1)
            {
                var file = files[0];
                output.Add(CreateCandidate(file, RenameItemStatus.NoChange, file.CurrentName, string.Empty));
                continue;
            }

            // Different file sizes are already different documents. Same-size
            // files use the sampled fingerprint computed once before this pass.
            var contentGroups = BuildContentGroups(files, fingerprints, verifyContent, cancellationToken);

            var firstContentGroup = contentGroups[0];
            var keeper = firstContentGroup[0];
            output.Add(CreateCandidate(
                keeper.File,
                RenameItemStatus.NoChange,
                keeper.File.CurrentName,
                firstContentGroup.Count > 1
                    ? "Kept this count; identical copies are skipped."
                    : string.Empty,
                keeper.PageCount));

            foreach (var extra in firstContentGroup.Skip(1))
            {
                output.Add(CreateCandidate(
                    extra.File,
                    RenameItemStatus.Duplicate,
                    extra.File.CurrentName,
                    $"Identical duplicate of {keeper.File.CurrentName}.",
                    extra.PageCount));
            }

            foreach (var contentGroup in contentGroups.Skip(1))
            {
                var representative = contentGroup[0];
                var newCount = NextFreeCount();

                if (newCount < 0)
                {
                    output.Add(CreateCandidate(
                        representative.File,
                        RenameItemStatus.Error,
                        representative.File.CurrentName,
                        "No free document count remains in this group.",
                        representative.PageCount));

                    foreach (var extra in contentGroup.Skip(1))
                    {
                        output.Add(CreateCandidate(
                            extra.File,
                            RenameItemStatus.Error,
                            extra.File.CurrentName,
                            "Identical duplicate of a document that could not be renumbered.",
                            extra.PageCount));
                    }

                    continue;
                }

                var newName = representative.File.Parsed.BuildFileName(newCount);
                var note = representative.VerificationFailed
                    ? $"Page count/hash unavailable; treated as a different document and moved to {newCount:D4}."
                    : $"Count {count:D4} was already used; moved to {newCount:D4}.";

                output.Add(CreateCandidate(
                    representative.File,
                    RenameItemStatus.Ready,
                    newName,
                    note,
                    representative.PageCount));

                foreach (var extra in contentGroup.Skip(1))
                {
                    output.Add(CreateCandidate(
                        extra.File,
                        RenameItemStatus.Duplicate,
                        extra.File.CurrentName,
                        $"Identical duplicate of {representative.File.CurrentName}.",
                        extra.PageCount));
                }
            }
        }
    }

    /// <summary>
    /// Splits same-count files into content groups. Different sizes are
    /// different documents immediately. Same-size files use the sampled
    /// fingerprints computed once in the fingerprinting phase.
    /// </summary>
    private List<List<AnalyzedFile>> BuildContentGroups(
        List<SourceFile> files,
        IReadOnlyDictionary<string, string?> fingerprints,
        bool verifyContent,
        CancellationToken cancellationToken)
    {
        var result = new List<List<AnalyzedFile>>();

        foreach (var sizeGroup in files
                     .GroupBy(file => file.Size)
                     .OrderBy(group => group.Min(file => file.SourcePath), StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sizeFiles = sizeGroup
                .OrderBy(file => file.SourcePath, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (sizeFiles.Count == 1)
            {
                result.Add(UniqueContentGroup(sizeFiles[0]));
                continue;
            }

            var quickGroups = new Dictionary<string, List<SourceFile>>(StringComparer.OrdinalIgnoreCase);

            foreach (var file in sizeFiles)
            {
                string key;
                if (verifyContent)
                {
                    if (!fingerprints.TryGetValue(file.SourcePath, out var fingerprint)
                        || string.IsNullOrEmpty(fingerprint))
                    {
                        result.Add(UniqueContentGroup(file));
                        continue;
                    }

                    key = "fp|" + fingerprint;
                }
                else
                {
                    // Fast mode: same size + same modified time is treated as the
                    // same backup copy. No file content is read.
                    key = "meta|" + file.LastWriteTimeUtcTicks;
                }

                if (!quickGroups.TryGetValue(key, out var members))
                {
                    members = new List<SourceFile>();
                    quickGroups[key] = members;
                }

                members.Add(file);
            }

            foreach (var quickGroup in quickGroups.Values
                         .Select(group => group
                             .OrderBy(file => file.SourcePath, StringComparer.OrdinalIgnoreCase)
                             .ToList())
                         .OrderBy(group => group[0].SourcePath, StringComparer.OrdinalIgnoreCase))
            {
                result.Add(quickGroup
                    .Select(file => new AnalyzedFile
                    {
                        File = file,
                        PageCount = -1,
                        ContentKey = $"quick|{file.SourcePath}",
                        VerificationFailed = false,
                    })
                    .ToList());
            }
        }

        return result
            .OrderBy(group => group[0].File.SourcePath, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static List<AnalyzedFile> UniqueContentGroup(SourceFile file) => new()
    {
        new AnalyzedFile
        {
            File = file,
            PageCount = -1,
            ContentKey = $"unique|{file.SourcePath}",
            VerificationFailed = false,
        },
    };

    private static RenameCandidate CreateCandidate(
        SourceFile file,
        RenameItemStatus status,
        string finalName,
        string note,
        int pageCount = -1) => new()
    {
        SourcePath = file.SourcePath,
        DirectoryPath = file.DirectoryPath,
        CurrentName = file.CurrentName,
        ProposedName = finalName,
        FinalName = finalName,
        Size = file.Size,
        PageCount = pageCount,
        Status = status,
        Note = note,
    };

    private static bool IsHiddenOrSystem(FileAttributes attributes) =>
        (attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0;

    private static bool IsReparsePoint(FileAttributes attributes) =>
        (attributes & FileAttributes.ReparsePoint) != 0;

    private static bool IsFolderError(Exception ex) =>
        ex is UnauthorizedAccessException
            or IOException
            or SecurityException
            or PathTooLongException;

    private static void ReportProgress(IProgress<RenameProgress>? progress, RenameProgress value)
    {
        try
        {
            progress?.Report(value);
        }
        catch
        {
            // A progress sink must never fail the scan.
        }
    }

    private sealed class SourceFile
    {
        public string SourcePath { get; init; } = string.Empty;

        public string DirectoryPath { get; init; } = string.Empty;

        public string CurrentName { get; init; } = string.Empty;

        public ParsedDocName Parsed { get; init; } = new();

        public long Size { get; init; }

        public long LastWriteTimeUtcTicks { get; init; }
    }

    private sealed class AnalyzedFile
    {
        public SourceFile File { get; init; } = new();

        public int PageCount { get; init; }

        public string ContentKey { get; init; } = string.Empty;

        public bool VerificationFailed { get; init; }
    }
}
