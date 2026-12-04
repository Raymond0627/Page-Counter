using System.Security;
using PdfPageCounter.Core.Models;

namespace PdfPageCounter.Core.Services;

/// <summary>
/// Walks a folder tree, applies <see cref="SpecialCharacterCleaner"/> to every
/// loose PDF, and resolves same-folder name collisions without touching disk.
/// The result is a preview that <see cref="PdfRenameService"/> can apply.
/// </summary>
public sealed class PdfRenamePlanner
{
    private const int MaxUniqueAttempts = 10_000;

    public RenamePlan BuildPlan(
        string rootPath,
        CancellationToken cancellationToken = default,
        IProgress<RenameProgress>? progress = null,
        bool removeSpecialCharacters = true,
        bool leaveOnePdfExtension = true)
    {
        var root = Path.GetFullPath(rootPath);
        if (!Directory.Exists(root))
        {
            throw new DirectoryNotFoundException($"Folder does not exist: {root}");
        }

        var candidates = new List<RenameCandidate>();
        var skippedItems = new List<RenameSkippedFile>();
        var skippedFolders = new List<string>();
        var stack = new Stack<string>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var directoriesSeen = 0;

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

                // Never skip the explicitly selected root, even if it is hidden.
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
            var directoryCandidates = new List<RenameCandidate>();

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

                        var proposed = SpecialCharacterCleaner.CleanFileName(
                            file.Name,
                            removeSpecialCharacters,
                            leaveOnePdfExtension);
                        directoryCandidates.Add(new RenameCandidate
                        {
                            SourcePath = file.FullName,
                            DirectoryPath = file.DirectoryName ?? directory,
                            CurrentName = file.Name,
                            ProposedName = proposed,
                            FinalName = file.Name,
                            Size = file.Length,
                            Status = RenameItemStatus.NoChange,
                        });
                    }
                    catch (Exception ex) when (IsFolderError(ex))
                    {
                        // The file disappeared or became unreadable during the
                        // walk; skip it without losing the rest of the folder.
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

            ResolveDirectory(directoryCandidates, directory, cancellationToken);
            candidates.AddRange(directoryCandidates);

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

            ReportProgress(progress, new RenameProgress
            {
                DirectoriesSeen = directoriesSeen,
                PdfsFound = candidates.Count,
                CurrentDirectory = directory,
            });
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
            TotalPdfsSeen = candidates.Count,
            SkippedItems = skippedItems,
            SkippedFolders = skippedFolders,
        };
    }

    /// <summary>
    /// Resolves collisions inside one folder. Collisions are checked against
    /// names already on disk and names reserved earlier in this same run.
    /// </summary>
    private static void ResolveDirectory(
        List<RenameCandidate> items,
        string directory,
        CancellationToken cancellationToken)
    {
        if (items.Count == 0)
        {
            return;
        }

        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var planned = new Dictionary<string, RenameCandidate>(StringComparer.OrdinalIgnoreCase);

        try
        {
            foreach (var path in Directory.EnumerateFiles(directory))
            {
                taken.Add(Path.GetFileName(path));
            }

            foreach (var path in Directory.EnumerateDirectories(directory))
            {
                taken.Add(Path.GetFileName(path));
            }
        }
        catch (Exception ex) when (IsFolderError(ex))
        {
            // If the listing raced with the scan, the per-item File.Exists checks
            // below still prevent overwrites.
        }

        // Already-clean names are reserved first. That way a changing file can
        // never take a name that another file is keeping.
        items.Sort(static (first, second) =>
        {
            var firstNoChange = string.Equals(
                first.ProposedName, first.CurrentName, StringComparison.Ordinal);
            var secondNoChange = string.Equals(
                second.ProposedName, second.CurrentName, StringComparison.Ordinal);

            if (firstNoChange != secondNoChange)
            {
                return firstNoChange ? -1 : 1;
            }

            return StringComparer.OrdinalIgnoreCase.Compare(first.CurrentName, second.CurrentName);
        });

        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();

            item.FinalName = item.CurrentName;
            item.Note = string.Empty;

            if (string.Equals(item.ProposedName, item.CurrentName, StringComparison.Ordinal))
            {
                item.Status = RenameItemStatus.NoChange;
                Reserve(item.CurrentName, item, taken, planned);
                continue;
            }

            // A case-only change (for example SEÑOR -> SENOR) is a real rename,
            // but on Windows it must not be treated as an existing-file clash.
            if (string.Equals(item.ProposedName, item.CurrentName, StringComparison.OrdinalIgnoreCase))
            {
                item.FinalName = item.ProposedName;
                item.Status = RenameItemStatus.Ready;
                item.Note = "Case change";
                Reserve(item.ProposedName, item, taken, planned);
                continue;
            }

            var targetName = item.ProposedName;
            var targetPath = Path.Combine(directory, targetName);
            var collision = taken.Contains(targetName)
                || planned.ContainsKey(targetName)
                || File.Exists(targetPath)
                || Directory.Exists(targetPath);

            if (!collision)
            {
                item.FinalName = targetName;
                item.Status = RenameItemStatus.Ready;
                Reserve(targetName, item, taken, planned);
                continue;
            }

            if (planned.TryGetValue(targetName, out var plannedOwner)
                && ContentHasher.SameContent(item.SourcePath, plannedOwner.SourcePath))
            {
                item.Status = RenameItemStatus.Duplicate;
                item.Note = $"Same content as {plannedOwner.CurrentName}";
                Reserve(item.CurrentName, item, taken, planned);
                continue;
            }

            if (!planned.ContainsKey(targetName)
                && File.Exists(targetPath)
                && ContentHasher.SameContent(item.SourcePath, targetPath))
            {
                item.Status = RenameItemStatus.Duplicate;
                item.Note = $"Same content as existing {targetName}";
                Reserve(item.CurrentName, item, taken, planned);
                continue;
            }

            var unique = MakeUniqueName(directory, targetName, taken, planned);
            if (unique is null)
            {
                item.Status = RenameItemStatus.Error;
                item.Note = "Could not find a free filename after 10,000 attempts.";
                Reserve(item.CurrentName, item, taken, planned);
                continue;
            }

            item.FinalName = unique;
            item.Status = RenameItemStatus.ConflictResolved;
            item.Note = $"Name conflict; using {unique}";
            Reserve(unique, item, taken, planned);
        }
    }

    private static void Reserve(
        string name,
        RenameCandidate item,
        HashSet<string> taken,
        Dictionary<string, RenameCandidate> planned)
    {
        taken.Add(name);
        planned[name] = item;
    }

    private static string? MakeUniqueName(
        string directory,
        string proposedName,
        HashSet<string> taken,
        Dictionary<string, RenameCandidate> planned)
    {
        var stem = Path.GetFileNameWithoutExtension(proposedName);
        var extension = Path.GetExtension(proposedName);

        for (var index = 1; index <= MaxUniqueAttempts; index++)
        {
            var candidate = $"{stem}_{index}{extension}";
            if (taken.Contains(candidate) || planned.ContainsKey(candidate))
            {
                continue;
            }

            if (File.Exists(Path.Combine(directory, candidate))
                || Directory.Exists(Path.Combine(directory, candidate)))
            {
                continue;
            }

            return candidate;
        }

        return null;
    }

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
}
