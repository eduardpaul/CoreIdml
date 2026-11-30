using CoreIdml.Dom;
using CoreIdml.Json;
using CoreIdml.Pdf.Imaging;
using UglyToad.PdfPig;

namespace CoreIdml.Pdf.Tests;

/// <summary>
/// Masters authored through the spec, exported: folios print each page's own number, Hide Master Items leaves the
/// master out (01-doc-masters p10 and p11 have no master item in InDesign's PDF), and a master's override of the
/// master it is based on hides that item on every page applying it.
/// </summary>
public sealed class MasterRenderingTests
{
    private static List<string> PageTexts(IdmlDocument document)
    {
        using var reader = PdfDocument.Open(TestSupport.Export(document));
        return reader.GetPages().Select(page => string.Join(" ", page.GetWords().Select(word => word.Text))).ToList();
    }

    private const string Spec = """
        { "page": { "size": "A4", "facingPages": true },
          "paragraphStyles": [ { "name": "Folio", "font": "Liberation Sans", "size": 9 } ],
          "masters": [ {
            "name": "A-Master",
            "items": [ { "type": "text", "name": "Head", "x": 36, "y": 20, "width": 300, "height": 14, "paragraphs": [ { "style": "Folio", "text": "Running head" } ] } ],
            "left":  [ { "type": "text", "x": 36, "y": 800, "width": 100, "height": 14, "paragraphs": [ { "style": "Folio", "runs": [ { "text": "Page " }, { "marker": "pageNumber" } ] } ] } ],
            "right": [ { "type": "text", "x": 459, "y": 800, "width": 100, "height": 14, "paragraphs": [ { "style": "Folio", "align": "right", "runs": [ { "text": "Page " }, { "marker": "pageNumber" } ] } ] } ] } ],
          "pages": [ {}, {}, {}, { "master": "none" } ] }
        """;

    [Fact]
    public void A_master_folio_prints_each_pages_number()
    {
        using var document = IdmlJson.CreateDocument(Spec);

        var texts = PageTexts(document);

        Assert.Equal(["Running head Page 1", "Running head Page 2", "Running head Page 3", ""], texts);
    }

    [Fact]
    public void Hide_master_items_leaves_the_master_out_of_the_spread()
    {
        using var document = IdmlJson.CreateDocument(Spec);
        // Pages 2 and 3 share a spread (facing pages after a single first page).
        document.Pages[1].Spread.ShowMasterItems = false;

        var texts = PageTexts(document);

        Assert.Equal(["Running head Page 1", "", "", ""], texts);
    }

    [Fact]
    public void Master_and_page_items_stack_by_layer()
    {
        // 01-doc-masters p2: the master's A-Top (layer Top) covers the page's rectangle (layer Content); A-Content
        // (layer Content) stays under it. Layers stack in designmap order, the first at the bottom.
        using var document = IdmlJson.CreateDocument("""
            { "colors": [ { "name": "Red", "rgb": [255, 0, 0] }, { "name": "Blue", "rgb": [0, 0, 255] }, { "name": "Green", "rgb": [0, 160, 0] } ],
              "masters": [ { "name": "A-Master", "items": [
                { "type": "rectangle", "x": 100, "y": 100, "width": 100, "height": 100, "fill": "Red", "layer": "Top" },
                { "type": "rectangle", "x": 300, "y": 100, "width": 100, "height": 100, "fill": "Green" } ] } ],
              "pages": [ { "items": [ { "type": "rectangle", "x": 50, "y": 50, "width": 400, "height": 100, "fill": "Blue" } ] } ] }
            """);
        Assert.Equal(["Layer 1", "Top"], document.Layers.All.Select(layer => layer.Name));

        var page = Rasterizer.Render(TestSupport.Export(document), 0, 72);

        Assert.Equal((255, 0, 0), Pixel(page, 150, 125));   // master on a higher layer: over the page
        Assert.Equal((0, 0, 255), Pixel(page, 350, 125));   // master on the same layer: under the page
        Assert.Equal((0, 160, 0), Pixel(page, 350, 175));
    }

    private static (int R, int G, int B) Pixel(RasterImage image, int x, int y)
    {
        var i = ((y * image.Width) + x) * image.Channels;
        return (image.Pixels[i], image.Pixels[i + 1], image.Pixels[i + 2]);
    }

    [Fact]
    public void A_masters_override_of_its_based_on_master_hides_that_item_on_its_pages()
    {
        using var document = IdmlJson.CreateDocument(Spec);
        var a = document.MasterSpreads[0];
        var b = document.AddMasterSpread("B-Opener", basedOn: a);
        document.Pages[0].AppliedMaster = b;
        // B's right page overrides A's running head, as B-Master's pages override A's primary text frame (01-doc-masters).
        var head = a.Pages[1].PageItems.First(item => item.Name == "Head");
        b.Pages[1].OverrideMasterItem(head).Remove();

        var texts = PageTexts(document);

        Assert.Equal("Page 1", texts[0]);
        Assert.Equal("Running head Page 3", texts[2]);
    }
}
