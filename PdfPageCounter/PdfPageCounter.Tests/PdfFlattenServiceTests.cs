using PdfPageCounter.Core.Services;
using PdfSharpDocument = PdfSharpCore.Pdf.PdfDocument;
using PdfPigDocument = UglyToad.PdfPig.PdfDocument;

namespace PdfPageCounter.Tests;

public sealed class PdfFlattenServiceTests : IDisposable
{
    private readonly string _root;

    public PdfFlattenServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "ppc-flatten-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    [Fact]
    public void NeedsFlattening_DetectsSignedOrObjectStreamPdf()
    {
        var plain = Path.Combine(_root, "plain.pdf");
        var flagged = Path.Combine(_root, "flagged.pdf");

        using (var document = new PdfSharpDocument())
        {
            document.AddPage();
            document.Save(plain);
        }

        using (var document = new PdfSharpDocument())
        {
            document.AddPage();
            document.Save(flagged);
        }

        File.AppendAllText(flagged, "% /AcroForm /Sig /ObjStm /XRef");

        Assert.False(PdfFlattenService.NeedsFlattening(plain));
        Assert.True(PdfFlattenService.NeedsFlattening(flagged));
    }

    [Fact]
    public void FlattenPdf_WritesCleanImageOnlyPdf()
    {
        var source = Path.Combine(_root, "source.pdf");
        var destination = Path.Combine(_root, "flattened.pdf");

        using (var document = new PdfSharpDocument())
        {
            document.AddPage();
            document.AddPage();
            document.Save(source);
        }

        var service = new PdfFlattenService();
        service.FlattenPdf(source, destination);

        Assert.True(File.Exists(destination));
        var data = File.ReadAllBytes(destination);
        Assert.DoesNotContain("/AcroForm", System.Text.Encoding.ASCII.GetString(data));
        Assert.DoesNotContain("/ObjStm", System.Text.Encoding.ASCII.GetString(data));
        Assert.DoesNotContain("/XRef", System.Text.Encoding.ASCII.GetString(data));

        using var flattened = PdfPigDocument.Open(destination);
        Assert.Equal(2, flattened.NumberOfPages);
    }

    [Fact]
    public void Run_CopiesNonPdfAndFlattensPdfIntoNewFolder()
    {
        var sourceRoot = Path.Combine(_root, "source");
        var destinationRoot = Path.Combine(_root, "source_FLATTENED");
        Directory.CreateDirectory(sourceRoot);

        var sourcePdf = Path.Combine(sourceRoot, "sample.pdf");
        using (var document = new PdfSharpDocument())
        {
            document.AddPage();
            document.Save(sourcePdf);
        }

        File.WriteAllText(Path.Combine(sourceRoot, "notes.txt"), "keep me");

        var service = new PdfFlattenService();
        var result = service.Run(
            sourceRoot,
            destinationRoot,
            flattenAllPdfs: true,
            copyNonPdf: true);

        Assert.False(result.IsCancelled);
        Assert.Equal(1, result.Flattened);
        Assert.Equal(1, result.Copied);
        Assert.Equal(0, result.Failed);
        Assert.True(File.Exists(Path.Combine(destinationRoot, "sample.pdf")));
        Assert.Equal("keep me", File.ReadAllText(Path.Combine(destinationRoot, "notes.txt")));
        Assert.True(File.Exists(sourcePdf));
    }

    [Fact]
    public void Run_RejectsNonEmptyDestination()
    {
        var sourceRoot = Path.Combine(_root, "source");
        var destinationRoot = Path.Combine(_root, "source_FLATTENED");
        Directory.CreateDirectory(sourceRoot);
        Directory.CreateDirectory(destinationRoot);
        File.WriteAllText(Path.Combine(sourceRoot, "notes.txt"), "keep");
        File.WriteAllText(Path.Combine(destinationRoot, "existing.txt"), "existing");

        var service = new PdfFlattenService();

        Assert.Throws<InvalidOperationException>(() => service.Run(
            sourceRoot,
            destinationRoot,
            flattenAllPdfs: false,
            copyNonPdf: true));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // Best effort cleanup.
        }
    }
}
