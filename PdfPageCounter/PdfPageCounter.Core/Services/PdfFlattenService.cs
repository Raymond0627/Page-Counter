using System.Text;
using PDFtoImage;
using PdfSharpCore.Drawing;
using PdfSharpCore.Pdf;
using SkiaSharp;

namespace PdfPageCounter.Core.Services;

/// <summary>Progress for a folder flatten/copy run.</summary>
public sealed record PdfFlattenProgress(
    long Processed,
    long Total,
    string CurrentFile,
    long Flattened,
    long Copied,
    long Skipped,
    long Failed,
    string Phase);

/// <summary>One file that could not be flattened or copied.</summary>
public sealed class PdfFlattenFailure
{
    public string RelativePath { get; init; } = string.Empty;

    public string Error { get; init; } = string.Empty;
}

/// <summary>Summary of a folder flatten/copy run.</summary>
public sealed class PdfFlattenResult
{
    public string SourceRoot { get; init; } = string.Empty;

    public string DestinationRoot { get; init; } = string.Empty;

    public long TotalFiles { get; init; }

    public long Flattened { get; init; }

    public long Copied { get; init; }

    public long Skipped { get; init; }

    public long Failed { get; init; }

    public bool IsCancelled { get; init; }

    public IReadOnlyList<PdfFlattenFailure> Failures { get; init; } = Array.Empty<PdfFlattenFailure>();
}

/// <summary>
/// Copies a folder tree next to the source and flattens PDFs into page images.
/// The visible page and signature stamp are kept, but the original AcroForm,
/// digital signature fields, object streams and xref streams are removed.
/// Originals are never modified.
/// </summary>
public sealed class PdfFlattenService
{
    public const int DefaultDpi = 300;
    public const int DefaultJpegQuality = 90;

    private static readonly byte[][] FlattenMarkers =
    [
        Encoding.ASCII.GetBytes("/AcroForm"),
        Encoding.ASCII.GetBytes("/Sig"),
        Encoding.ASCII.GetBytes("/ByteRange"),
        Encoding.ASCII.GetBytes("/ObjStm"),
        Encoding.ASCII.GetBytes("/XRef"),
    ];

    /// <summary>
    /// True when the PDF has forms, digital signatures, object streams or xref
    /// streams. Classic, already-flat PDFs return false and can be copied.
    /// </summary>
    public static bool NeedsFlattening(string pdfPath)
    {
        var data = File.ReadAllBytes(pdfPath);
        foreach (var marker in FlattenMarkers)
        {
            if (data.AsSpan().IndexOf(marker) >= 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Copies and flattens a folder. The destination must not exist yet, or
    /// must be empty. Non-PDF files are copied when <paramref name="copyNonPdf"/>
    /// is true.
    /// </summary>
    public PdfFlattenResult Run(
        string sourceRoot,
        string destinationRoot,
        bool flattenAllPdfs,
        bool copyNonPdf,
        IProgress<PdfFlattenProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var source = NormalizeRoot(sourceRoot);
        var destination = NormalizeRoot(destinationRoot);
        if (source.Length == 0)
        {
            throw new InvalidOperationException("Choose a source folder.");
        }

        if (destination.Length == 0)
        {
            throw new InvalidOperationException("Choose a destination folder.");
        }

        if (!Directory.Exists(source))
        {
            throw new DirectoryNotFoundException($"Source folder does not exist: {source}");
        }

        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The destination must be a new folder, not the source folder.");
        }

        if (IsInside(destination, source))
        {
            throw new InvalidOperationException("The destination cannot be inside the source folder.");
        }

        if (Directory.Exists(destination) &&
            Directory.EnumerateFileSystemEntries(destination).Any())
        {
            throw new InvalidOperationException(
                "The destination folder already contains files. Choose a new folder.");
        }

        Directory.CreateDirectory(destination);

        var files = Directory
            .EnumerateFiles(source, "*", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        long flattened = 0;
        long copied = 0;
        long skipped = 0;
        long failed = 0;
        long processed = 0;
        var failures = new List<PdfFlattenFailure>();

        try
        {
            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var relative = Path.GetRelativePath(source, file);
                var target = Path.Combine(destination, relative);
                var targetDirectory = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(targetDirectory))
                {
                    Directory.CreateDirectory(targetDirectory);
                }

                var isPdf = string.Equals(
                    Path.GetExtension(file), ".pdf", StringComparison.OrdinalIgnoreCase);

                try
                {
                    if (isPdf)
                    {
                        if (flattenAllPdfs || NeedsFlattening(file))
                        {
                            FlattenPdf(file, target, cancellationToken);
                            flattened++;
                        }
                        else
                        {
                            File.Copy(file, target, overwrite: true);
                            copied++;
                        }
                    }
                    else if (copyNonPdf)
                    {
                        File.Copy(file, target, overwrite: true);
                        copied++;
                    }
                    else
                    {
                        skipped++;
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    failed++;
                    failures.Add(new PdfFlattenFailure
                    {
                        RelativePath = relative,
                        Error = ex.Message,
                    });

                    // Keep the copy complete even when a PDF cannot be flattened.
                    try
                    {
                        File.Copy(file, target, overwrite: true);
                    }
                    catch
                    {
                        // The failure is already recorded; keep processing.
                    }
                }

                processed++;
                if (processed == 1 || processed % 10 == 0 || processed == files.Count)
                {
                    ReportProgress(
                        progress,
                        new PdfFlattenProgress(
                            processed,
                            files.Count,
                            relative,
                            flattened,
                            copied,
                            skipped,
                            failed,
                            "Flattening"));
                }
            }
        }
        catch (OperationCanceledException)
        {
            return new PdfFlattenResult
            {
                SourceRoot = source,
                DestinationRoot = destination,
                TotalFiles = files.Count,
                Flattened = flattened,
                Copied = copied,
                Skipped = skipped,
                Failed = failed,
                IsCancelled = true,
                Failures = failures,
            };
        }

        return new PdfFlattenResult
        {
            SourceRoot = source,
            DestinationRoot = destination,
            TotalFiles = files.Count,
            Flattened = flattened,
            Copied = copied,
            Skipped = skipped,
            Failed = failed,
            Failures = failures,
        };
    }

    /// <summary>
    /// Renders each page at 300 DPI, including annotations and form widgets, and
    /// writes a clean image-only PDF. The visible signature remains in the image.
    /// </summary>
    public void FlattenPdf(
        string sourcePath,
        string destinationPath,
        CancellationToken cancellationToken = default)
    {
        var tempPath = destinationPath + ".flattening.pdf";
        try
        {
            using var sourceStream = File.OpenRead(sourcePath);
            var options = new RenderOptions
            {
                Dpi = DefaultDpi,
                WithAnnotations = true,
                WithFormFill = true,
                Grayscale = false,
            };

            using var output = new PdfDocument();
            var pages = 0;
            foreach (var bitmap in Conversion.ToImages(
                         sourceStream,
                         leaveOpen: false,
                         password: null,
                         options: options))
            {
                cancellationToken.ThrowIfCancellationRequested();
                using (bitmap)
                {
                    using var jpeg = bitmap.Encode(
                        SKEncodedImageFormat.Jpeg,
                        DefaultJpegQuality);
                    using var image = XImage.FromStream(
                        () => new MemoryStream(jpeg.ToArray()));

                    var page = output.AddPage();
                    page.Width = XUnit.FromPoint(bitmap.Width * 72.0 / DefaultDpi);
                    page.Height = XUnit.FromPoint(bitmap.Height * 72.0 / DefaultDpi);
                    using var graphics = XGraphics.FromPdfPage(page);
                    graphics.DrawImage(
                        image,
                        0,
                        0,
                        page.Width.Point,
                        page.Height.Point);
                    pages++;
                }
            }

            if (pages == 0)
            {
                throw new InvalidOperationException("The PDF has no pages.");
            }

            output.Info.Title = Path.GetFileNameWithoutExtension(sourcePath);
            output.Info.Creator = "PDF Page Counter";
            output.Save(tempPath);
            File.Move(tempPath, destinationPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch
                {
                    // Best effort cleanup.
                }
            }
        }
    }

    private static string NormalizeRoot(string path) =>
        string.IsNullOrWhiteSpace(path)
            ? string.Empty
            : Path.GetFullPath(path.Trim())
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static bool IsInside(string candidate, string root) =>
        candidate.StartsWith(
            root + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);

    private static void ReportProgress(
        IProgress<PdfFlattenProgress>? progress,
        PdfFlattenProgress value)
    {
        try
        {
            progress?.Report(value);
        }
        catch
        {
            // A progress sink must never stop the job.
        }
    }
}
