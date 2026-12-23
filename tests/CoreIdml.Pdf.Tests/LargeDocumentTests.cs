using CoreIdml.Dom;
using CoreIdml.Json;

namespace CoreIdml.Pdf.Tests;

public class LargeDocumentTests
{
    /// <summary>
    /// Four times the pages allocate about four times the memory (more than eight times when each frame searched every
    /// page for its own). Memory rather than time, which depends on the machine.
    /// </summary>
    [Fact]
    public void Exporting_allocates_in_proportion_to_the_pages()
    {
        static long Allocated(int pages)
        {
            var spec = new DocumentSpec
            {
                Pages = [.. Enumerable.Range(0, pages).Select(_ => new PageSpec
                {
                    Items = [.. Enumerable.Range(0, 4).Select(i => new ItemSpec { Type = "text", X = 10, Y = 10 + (i * 15), Width = 200, Height = 14, Text = "Text" })],
                })],
            };
            using var document = IdmlJson.CreateDocument(spec);
            var before = GC.GetAllocatedBytesForCurrentThread();
            var result = IdmlPdf.Export(document, Stream.Null, TestSupport.ExportOptions());
            Assert.Equal(pages, result.PageCount);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
        var fonts = Allocated(1);

        var ratio = (double)(Allocated(400) - fonts) / (Allocated(100) - fonts);

        Assert.InRange(ratio, 2, 6);
    }

    /// <summary>Frames of pages and masters print the number of their page in the document, not among the pages exported.</summary>
    [Fact]
    public void Frames_know_their_page_in_a_document_exported_in_part()
    {
        using var document = IdmlJson.CreateDocument("""
            {"masters":[{"name":"B-Folio","items":[{"type":"text","x":10,"y":10,"width":200,"height":20,"paragraphs":[{"runs":[{"text":"Folio "},{"marker":"pageNumber"}]}]}]}],
             "pages":[{"master":"B"},{"master":"B"},{"master":"B","items":[{"type":"text","x":10,"y":100,"width":200,"height":20,"text":"Third"}]}]}
            """);
        var options = TestSupport.ExportOptions();
        options.Pages = [3, 2];

        using var pdf = UglyToad.PdfPig.PdfDocument.Open(TestSupport.Export(document, options));

        string[] texts = [.. pdf.GetPages().Select(page => string.Join(' ', page.GetWords().Select(word => word.Text)))];
        Assert.Equal(["Folio 3 Third", "Folio 2"], texts);
    }
}
