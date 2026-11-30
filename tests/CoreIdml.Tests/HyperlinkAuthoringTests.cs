using System.Xml.Linq;
using CoreIdml.Dom;

namespace CoreIdml.Tests;

/// <summary>
/// Hyperlinks, cross-references, text anchors and bookmarks made with <see cref="HyperlinkCatalog"/>, checked against
/// the XML InDesign 20 wrote in doc-samples 11-long-links-bookmarks (designmap.xml and Story_u10e, u150, u186, quoted
/// in each test). The sample itself is rebuilt in CoreIdml.Pdf.Tests (HyperlinkTests.Authoring) when it is present.
/// </summary>
public class HyperlinkAuthoringTests
{
    /// <summary>Four Letter pages; page 1 the sample's p1 text, page 3 its two headings, as one story each.</summary>
    private static (IdmlDocument Document, Story Links, Story Headings) Sample()
    {
        var document = IdmlDocument.Create(new DocumentOptions { PageSize = new Size(612, 792), PageCount = 4 });
        var links = document.Pages[0].AddText(new Rect(36, 90, 540, 200),
            "Visit the Netherfield estate agent online for the lease. Read the full novel at the library site.").Story;
        var headings = document.Pages[2].AddText(new Rect(36, 90, 540, 200),
            "The Ball\nThe whole neighbourhood came to the assembly rooms.\nThe Proposal\nMr. Collins made his offer in the morning.").Story;
        return (document, links, headings);
    }

    private static string Xml(XElement element) =>
        element.ToString(SaveOptions.DisableFormatting).Replace(" xmlns:idPkg=\"http://ns.adobe.com/AdobeInDesign/idml/1.0/packaging\"", string.Empty, StringComparison.Ordinal);

    private static XElement Run(Story story) => story.Element.Descendants("CharacterStyleRange").First();

    [Fact]
    public void A_url_hyperlink_on_text_is_written_as_InDesign_writes_it()
    {
        var (document, story, _) = Sample();
        using var _ = document;

        var link = document.Hyperlinks.Add(story.FindRange("Netherfield estate agent"), HyperlinkTarget.Url("https://example.com/netherfield", "Netherfield URL"),
            new HyperlinkOptions { Name = "Agent link", SourceName = "Agent link source", Visible = true, BorderColor = "Blue" });

        // Story_u10e: <Content>Visit the </Content><HyperlinkTextSource Self="u125" Name="Agent link source" Hidden="false"
        // AppliedCharacterStyle="n"><Content>Netherfield estate agent</Content></HyperlinkTextSource><Content> online ...
        var run = Run(story);
        var source = run.Element("HyperlinkTextSource")!;
        Assert.Equal(["Content", "HyperlinkTextSource", "Content"], run.Elements().Select(e => e.Name.LocalName));
        Assert.Equal("Visit the ", run.Elements().First().Value);
        Assert.Equal($"""<HyperlinkTextSource Self="{source.Attribute("Self")!.Value}" Name="Agent link source" Hidden="false" AppliedCharacterStyle="n"><Content>Netherfield estate agent</Content></HyperlinkTextSource>""", Xml(source));
        // designmap.xml: the destination, then the hyperlink with its key, appearance and Properties.
        Assert.Equal("""<HyperlinkURLDestination Self="HyperlinkURLDestination/Netherfield URL" DestinationUniqueKey="1" Name="Netherfield URL" DestinationURL="https://example.com/netherfield" Hidden="false" />""",
            Xml(document.DesignMap.Element("HyperlinkURLDestination")!));
        Assert.Equal($"""<Hyperlink Self="{link.Id}" Name="Agent link" Source="{source.Attribute("Self")!.Value}" Visible="true" Highlight="None" Width="Thin" BorderStyle="Solid" Hidden="false" DestinationUniqueKey="1"><Properties><BorderColor type="enumeration">Blue</BorderColor><Destination type="object">HyperlinkURLDestination/Netherfield URL</Destination></Properties></Hyperlink>""",
            Xml(link.Element));
        Assert.Equal(("text", "Netherfield estate agent", "https://example.com/netherfield"), (link.Kind, link.Text, link.Url));
        Assert.Empty(IdmlValidator.Validate(document).Issues);
    }

    [Fact]
    public void New_hyperlinks_default_to_an_invisible_thin_black_rectangle_like_the_samples_library_link()
    {
        var (document, story, _) = Sample();
        using var _ = document;

        var link = document.Hyperlinks.Add(story.FindRange("library site"), HyperlinkTarget.Url("https://example.com/library"));

        // <Hyperlink ... Name="Library link" Visible="false" Highlight="None" Width="Thin" BorderStyle="Solid" Hidden="false">
        // with BorderColor Black.
        Assert.Equal(("false", "None", "Thin", "Solid", "false"),
            (link.GetAttribute("Visible"), link.GetAttribute("Highlight"), link.GetAttribute("Width"), link.GetAttribute("BorderStyle"), link.GetAttribute("Hidden")));
        Assert.Equal("Black", link.BorderColor);
        Assert.Equal("library site", link.Name);
        // Without a name the destination is named after its URL.
        Assert.Equal("HyperlinkURLDestination/https%3a//example.com/library", link.Target);
    }

    [Fact]
    public void Designmap_keeps_InDesigns_order_and_keys_count_up_across_kinds()
    {
        var (document, story, headings) = Sample();
        using var _ = document;
        var links = document.Hyperlinks;

        // The sample made three URL links (keys 1-3), then a page link (4), a text anchor (5), a paragraph anchor (6), a
        // bookmark's page destination (7) and a text anchor (8); designmap.xml lists the page destinations first.
        links.Add(story.FindRange("Netherfield"), HyperlinkTarget.Url("https://example.com/a"));
        links.Add(story.FindRange("library"), HyperlinkTarget.Url("https://example.com/b"));
        var box = document.Pages[0].AddRectangle(new Rect(36, 300, 160, 50));
        links.Add(box, HyperlinkTarget.Url("https://example.com/c"));
        links.Add(story.FindRange("lease"), HyperlinkTarget.ToPage(document.Pages[2]));
        var ball = links.AddAnchor(headings.FindRange("The Ball"), "Ballroom");
        var paragraph = links.AddAnchor(headings.ParagraphRange(0), "Ball paragraph", paragraph: true);
        links.AddBookmark("Bookmarks page", HyperlinkTarget.ToPage(document.Pages[3]));
        var proposal = links.AddAnchor(headings.FindRange("The Proposal"), "Proposal");

        var order = document.DesignMap.Elements().Where(e => e.Name.LocalName.StartsWith("Hyperlink", StringComparison.Ordinal) || e.Name.LocalName == "Bookmark")
            .Select(e => e.Name.LocalName).ToList();
        Assert.Equal(["HyperlinkPageDestination", "HyperlinkPageDestination", "HyperlinkURLDestination", "HyperlinkURLDestination", "HyperlinkURLDestination",
            "HyperlinkPageItemSource", "Hyperlink", "Hyperlink", "Hyperlink", "Hyperlink", "Bookmark"], order);
        Assert.Equal(["4", "7"], document.DesignMap.Elements("HyperlinkPageDestination").Select(e => e.Attribute("DestinationUniqueKey")!.Value));
        Assert.Equal(["1", "2", "3"], document.DesignMap.Elements("HyperlinkURLDestination").Select(e => e.Attribute("DestinationUniqueKey")!.Value));
        Assert.Equal(("5", "6", "8"), (ball.GetAttribute("DestinationUniqueKey"), paragraph.GetAttribute("DestinationUniqueKey"), proposal.GetAttribute("DestinationUniqueKey")));
        // The link elements come after the stories, before what follows them in a new document.
        var stories = document.DesignMap.Elements(CoreIdml.Xml.IdmlNames.PackagingNamespace + "Story").Last();
        Assert.Equal("HyperlinkPageDestination", stories.ElementsAfterSelf().First().Name.LocalName);
        Assert.Empty(IdmlValidator.Validate(document).Issues);
    }

    [Fact]
    public void A_page_item_source_lives_in_designmap_and_leaves_the_item_alone()
    {
        var (document, _, _) = Sample();
        using var _ = document;
        var box = document.Pages[0].AddRectangle(new Rect(36, 300, 160, 50));
        var before = Xml(box.Element);

        var link = document.Hyperlinks.Add(box, HyperlinkTarget.Url("https://example.com/longbourn", "Longbourn URL"), new HyperlinkOptions { Name = "Box link", SourceName = "Box source" });

        // <HyperlinkPageItemSource Self="u12d" Name="Box source" SourcePageItem="u12c" Hidden="false" />
        var source = document.DesignMap.Element("HyperlinkPageItemSource")!;
        Assert.Equal($"""<HyperlinkPageItemSource Self="{source.Attribute("Self")!.Value}" Name="Box source" SourcePageItem="{box.Id}" Hidden="false" />""", Xml(source));
        Assert.Equal(before, Xml(box.Element));
        Assert.Equal(("pageItem", box.Id), (link.Kind, link.SourceItemId));
        Assert.Throws<IdmlException>(() => document.Hyperlinks.Add(box, HyperlinkTarget.Url("https://example.com/x")));

        link.Remove();
        Assert.Null(document.DesignMap.Element("HyperlinkPageItemSource"));
        Assert.Null(document.DesignMap.Element("HyperlinkURLDestination"));
    }

    [Fact]
    public void A_page_destination_carries_InDesigns_view_settings()
    {
        var (document, story, _) = Sample();
        using var _ = document;

        document.Hyperlinks.Add(story.FindRange("lease"), HyperlinkTarget.ToPage(document.Pages[2], name: "Page three"),
            new HyperlinkOptions { Visible = true, Highlight = HyperlinkHighlight.Invert, Width = HyperlinkWidth.Medium, BorderColor = "Green" });

        // <HyperlinkPageDestination Self="HyperlinkPageDestination/Page three" Name="Page three" NameManually="true"
        // DestinationPage="u16d" ViewSetting="Fixed" ViewPercentage="100" Hidden="false" DestinationUniqueKey="4">
        // <Properties><ViewBounds Top="1e+256" Left="1e+256" Bottom="1e+256" Right="1e+256" /></Properties>
        Assert.Equal($"""<HyperlinkPageDestination Self="HyperlinkPageDestination/Page three" Name="Page three" NameManually="true" DestinationPage="{document.Pages[2].Id}" ViewSetting="Fixed" ViewPercentage="100" Hidden="false" DestinationUniqueKey="1"><Properties><ViewBounds Top="1e+256" Left="1e+256" Bottom="1e+256" Right="1e+256" /></Properties></HyperlinkPageDestination>""",
            Xml(document.DesignMap.Element("HyperlinkPageDestination")!));
        var hyperlink = document.Hyperlinks.All.Single();
        Assert.Equal(("true", "Invert", "Medium", "Green"), (hyperlink.GetAttribute("Visible"), hyperlink.GetAttribute("Highlight"), hyperlink.GetAttribute("Width"), hyperlink.BorderColor));
        Assert.Equal(document.Pages[2].Id, hyperlink.Page?.Id);
    }

    [Fact]
    public void Text_anchors_go_before_their_character_the_later_one_first()
    {
        var (document, _, headings) = Sample();
        using var _ = document;

        document.Hyperlinks.AddAnchor(headings.FindRange("The Ball"), "Ballroom");
        document.Hyperlinks.AddAnchor(headings.ParagraphRange(0), "Ball paragraph", paragraph: true);
        document.Hyperlinks.AddAnchor(headings.FindRange("Proposal"), "Proposal");

        // Story_u186: <ParagraphDestination Self="ParagraphDestination/Ball paragraph" Name="Ball paragraph" Hidden="false"
        // DestinationUniqueKey="6" /><HyperlinkTextDestination Self="HyperlinkTextDestination/Ballroom" Name="Ballroom"
        // Hidden="false" DestinationUniqueKey="5" /><Content>The Ball</Content>
        var run = Run(headings);
        Assert.Equal("""<ParagraphDestination Self="ParagraphDestination/Ball paragraph" Name="Ball paragraph" Hidden="false" DestinationUniqueKey="2" />""", Xml(run.Elements().First()));
        Assert.Equal("""<HyperlinkTextDestination Self="HyperlinkTextDestination/Ballroom" Name="Ballroom" Hidden="false" DestinationUniqueKey="1" />""", Xml(run.Elements().ElementAt(1)));
        Assert.StartsWith("The Ball", run.Elements().ElementAt(2).Value, StringComparison.Ordinal);
        // Mid-text, the content is split around the anchor; the text itself is unchanged.
        var proposal = run.Elements("HyperlinkTextDestination").Last();
        Assert.EndsWith("The ", proposal.ElementsBeforeSelf("Content").Last().Value, StringComparison.Ordinal);
        Assert.StartsWith("Proposal", proposal.ElementsAfterSelf("Content").First().Value, StringComparison.Ordinal);
        Assert.Contains("The Proposal\n", headings.Text, StringComparison.Ordinal);
        Assert.Equal(["Ball paragraph", "Ballroom", "Proposal"], document.Hyperlinks.Anchors.Select(anchor => anchor.Name).Order(StringComparer.Ordinal));
        Assert.Throws<IdmlException>(() => document.Hyperlinks.AddAnchor(headings.FindRange("Mr."), "Ballroom"));
    }

    [Fact]
    public void A_cross_reference_stores_the_text_its_format_builds_with_typographers_quotes()
    {
        var (document, story, headings) = Sample();
        using var _ = document;
        var anchor = document.Hyperlinks.AddAnchor(headings.ParagraphRange(0), "Ball paragraph", paragraph: true);

        var xref = document.Hyperlinks.AddCrossReference(story.FindRange("library site"), anchor, "Full Paragraph", new HyperlinkOptions { Name = "Xref", SourceName = "Xref source" });

        // Story_u150: <CrossReferenceSource Self="u1db" AppliedFormat="ua0" Name="Xref source" Hidden="false"
        // AppliedCharacterStyle="n"><Content>“The Ball”</Content></CrossReferenceSource>, format "Full Paragraph" (ua0:
        // a straight quote, the paragraph, a straight quote), the hyperlink invisible and black.
        var format = document.Hyperlinks.Formats.Single(f => f.Name == "Full Paragraph");
        var source = xref.SourceElement!;
        Assert.Equal($"""<CrossReferenceSource Self="{source.Attribute("Self")!.Value}" AppliedFormat="{format.Id}" Name="Xref source" Hidden="false" AppliedCharacterStyle="n"><Content>“The Ball”</Content></CrossReferenceSource>""", Xml(source));
        Assert.Equal("Visit the Netherfield estate agent online for the lease. Read the full novel at the “The Ball”.", story.Text);
        Assert.Equal(("false", "Black", "ParagraphDestination/Ball paragraph"), (xref.GetAttribute("Visible"), xref.BorderColor, xref.Target));
        Assert.Equal(("crossReference", "Full Paragraph"), (xref.Kind, xref.Format?.Name));

        // The default format adds the page: the anchor's frame is on page 3.
        var page = document.Hyperlinks.AddCrossReference(story.FindRange("Visit"), anchor, placement: CrossReferencePlacement.After);
        Assert.Equal("“The Ball” on page 3", page.Text);
        Assert.StartsWith("Visit“The Ball” on page 3 the", story.Text, StringComparison.Ordinal);
        var number = document.Hyperlinks.AddCrossReference(story.FindRange("Visit"), anchor, "Page Number", placement: CrossReferencePlacement.Before);
        Assert.Equal("page 3", number.Text);
    }

    [Fact]
    public void Cross_reference_text_follows_the_document_and_can_be_updated()
    {
        var (document, story, headings) = Sample();
        using var _ = document;
        var anchor = document.Hyperlinks.AddAnchor(headings.FindRange("The Proposal"), "Proposal");
        var xref = document.Hyperlinks.AddCrossReference(story.FindRange("library site"), anchor, "Text Anchor Name & Page Number");
        Assert.Equal("“Proposal” on page 3", xref.Text);

        // Use Typographer's Quotes off: the format's straight quotes stay.
        var preference = document.Package.GetXml("Resources/Preferences.xml").Root!.Element("TextPreference")!;
        preference.SetAttributeValue("TypographersQuotes", "false");
        headings.FindRange("Proposal").Start.Content.Value = "The Offer";
        Assert.Equal(1, document.Hyperlinks.UpdateCrossReferences(locate: _ => document.Pages[1]));
        Assert.Equal("\"Proposal\" on page 2", xref.Text);
        Assert.Equal(0, document.Hyperlinks.UpdateCrossReferences(locate: _ => document.Pages[1]));

        // A paragraph's text follows its edits on update; the format can change.
        var paragraph = document.Hyperlinks.AddAnchor(headings.ParagraphRange(2), "Offer paragraph", paragraph: true);
        xref.SetTarget(HyperlinkTarget.ToAnchor(paragraph));
        xref.SetFormat("Paragraph Text");
        Assert.Equal("\"The Offer\"", xref.Text);
        Assert.Throws<IdmlException>(() => xref.SetTarget(HyperlinkTarget.Url("https://example.com")));
    }

    [Fact]
    public void Removing_a_hyperlink_gives_the_text_back_and_drops_destinations_nothing_uses()
    {
        var (document, story, _) = Sample();
        using var _ = document;
        var before = Xml(story.Element);
        var first = document.Hyperlinks.Add(story.FindRange("estate agent online"), HyperlinkTarget.ToPage(document.Pages[1]));
        document.Hyperlinks.AddBookmark("Page two", HyperlinkTarget.ToPage(document.Pages[1]));

        first.Remove();

        Assert.Equal(before, Xml(story.Element));
        // The bookmark still goes to the page destination; removing it removes the destination.
        Assert.Single(document.DesignMap.Elements("HyperlinkPageDestination"));
        document.Hyperlinks.Bookmarks.Single().Remove();
        Assert.Empty(document.DesignMap.Elements("HyperlinkPageDestination"));
    }

    [Fact]
    public void A_link_over_a_formatting_change_wraps_whole_runs_and_unwraps_back()
    {
        using var document = IdmlDocument.Create();
        var bold = document.Styles.AddCharacterStyle("Bold", new CharacterFormat { FontStyle = "Bold" });
        var frame = document.Pages[0].AddTextFrame(new Rect(36, 36, 400, 200));
        frame.Story.AddParagraph("Read ").AddText("the full", bold).AddText(" novel online.");
        var before = Xml(frame.Story.Element);

        var link = document.Hyperlinks.Add(frame.Story.FindRange("Read the full novel"), HyperlinkTarget.Url("https://example.com"));

        var paragraph = frame.Story.Element.Descendants("ParagraphStyleRange").Single();
        var source = paragraph.Element("HyperlinkTextSource")!;
        Assert.Equal(["CharacterStyleRange", "CharacterStyleRange", "CharacterStyleRange"], source.Elements().Select(e => e.Name.LocalName));
        Assert.Equal("Read the full novel", TextOpsText(source));
        Assert.Equal("Read the full novel online.", frame.Story.Text);
        link.Remove();
        Assert.Equal(before, Xml(frame.Story.Element));
    }

    [Fact]
    public void A_character_style_goes_on_the_linked_text_alone()
    {
        var (document, story, _) = Sample();
        using var _ = document;
        var style = document.Styles.AddCharacterStyle("Link", new CharacterFormat { Underline = true });

        var link = document.Hyperlinks.Add(story.FindRange("library site"), HyperlinkTarget.Url("https://example.com/library"), new HyperlinkOptions { CharacterStyle = style });

        var run = link.SourceElement!.Parent!;
        Assert.Equal(("CharacterStyleRange", style.Reference, style.Reference), (run.Name.LocalName, run.Attribute("AppliedCharacterStyle")!.Value, link.SourceElement!.Attribute("AppliedCharacterStyle")!.Value));
        Assert.Equal("library site", run.Value);
        Assert.Equal(3, story.Element.Descendants("CharacterStyleRange").Count());
    }

    [Fact]
    public void Bookmarks_nest_reorder_and_go_to_pages_anchors_and_items()
    {
        var (document, _, headings) = Sample();
        using var _ = document;
        var links = document.Hyperlinks;
        var ballroom = links.AddAnchor(headings.FindRange("The Ball"), "Ballroom");

        var ball = links.AddBookmark("The Ball", HyperlinkTarget.ToAnchor(ballroom));
        var page = links.AddBookmark("Bookmarks page", HyperlinkTarget.ToPage(document.Pages[3]));
        var nested = links.AddBookmark("Nested", HyperlinkTarget.ToPage(document.Pages[2]), ball);
        var box = document.Pages[1].AddRectangle(new Rect(36, 300, 160, 50));
        var item = links.AddBookmark("Box", HyperlinkTarget.ToItem(box), index: 0);

        // <Bookmark Self="u1df" Name="The Ball" Destination="HyperlinkTextDestination/Ballroom"><Bookmark Self="u1e5" .../></Bookmark>
        Assert.Equal($"""<Bookmark Self="{ball.Id}" Name="The Ball" Destination="HyperlinkTextDestination/Ballroom"><Bookmark Self="{nested.Id}" Name="Nested" Destination="HyperlinkPageDestination/Bookmark 3" /></Bookmark>""", Xml(ball.Element));
        // A bookmark's own page destination: hidden, Fit in Window, named after the bookmark's number
        // (<HyperlinkPageDestination ... Name="Bookmark 3" ... ViewSetting="FitWindow" ... Hidden="true" ...>).
        var destination = document.DesignMap.Elements("HyperlinkPageDestination").First();
        Assert.Equal(("Bookmark 2", "FitWindow", "true"), (destination.Attribute("Name")!.Value, destination.Attribute("ViewSetting")!.Value, destination.Attribute("Hidden")!.Value));
        Assert.Equal(box.Id, item.Target);
        Assert.Equal(["Box", "The Ball", "Bookmarks page"], links.Bookmarks.Select(b => b.Name));

        page.Move(ball, 0);
        Assert.Equal(["Bookmarks page", "Nested"], ball.Children.Select(b => b.Name));
        Assert.Throws<IdmlException>(() => ball.Move(nested));
        nested.Move(null);
        Assert.Equal(["Box", "The Ball", "Nested"], links.Bookmarks.Select(b => b.Name));
        Assert.Throws<IdmlException>(() => ballroom.Remove());
        ball.Remove();
        Assert.Equal(["Box", "Nested"], links.Bookmarks.Select(b => b.Name));
        // "Bookmarks page" went with its parent, and so did its hidden destination.
        Assert.Equal(["Bookmark 3"], document.DesignMap.Elements("HyperlinkPageDestination").Select(e => e.Attribute("Name")!.Value));
        ballroom.Remove();
        Assert.Empty(links.Anchors);
        Assert.Throws<IdmlException>(() => links.AddBookmark("Web", HyperlinkTarget.Url("https://example.com")));
    }

    [Fact]
    public void Shared_destinations_are_reused_and_emails_are_mailto_urls()
    {
        var (document, story, _) = Sample();
        using var _ = document;
        var links = document.Hyperlinks;

        links.Add(story.FindRange("Netherfield"), HyperlinkTarget.Url("https://example.com/a"));
        links.Add(story.FindRange("library"), HyperlinkTarget.Url("https://example.com/a"));
        var mail = links.Add(story.FindRange("lease"), HyperlinkTarget.Url("someone@example.com"));

        Assert.Equal(2, document.DesignMap.Elements("HyperlinkURLDestination").Count());
        Assert.Equal("mailto:someone@example.com", mail.Url);
        Assert.Equal(["Netherfield", "library", "lease"], links.All.Select(link => link.Name));
        Assert.Throws<IdmlException>(() => links.Add(story.FindRange("Visit"), HyperlinkTarget.Url("https://example.com/z"), new HyperlinkOptions { Name = "lease" }));
        Assert.Throws<IdmlException>(() => links.Add(story.FindRange("Visit"), HyperlinkTarget.Url("https://example.com/z"), new HyperlinkOptions { BorderColor = "Chartreuse" }));
    }

    [Fact]
    public void Text_is_addressed_by_runs_paragraphs_and_find_as_the_text_tools_do()
    {
        var (document, story, headings) = Sample();
        using var _ = document;

        Assert.Equal("The Proposal", headings.ParagraphRange(2).Text);
        Assert.Equal("Proposal", headings.ParagraphRange(2).Find("Proposal").Text);
        Assert.Equal("the", story.FindRange("the", occurrence: 2).Text);
        Assert.Equal(story.Text, story.RunRange(0).Text);
        Assert.Throws<IdmlException>(() => story.FindRange("Collins"));
        Assert.Throws<IdmlException>(() => story.FindRange("the", occurrence: 9));
        // A link inside a link is refused: the range would cross the first one's source.
        document.Hyperlinks.Add(story.FindRange("estate agent"), HyperlinkTarget.Url("https://example.com/a"));
        Assert.Throws<IdmlException>(() => document.Hyperlinks.Add(story.FindRange("Netherfield estate"), HyperlinkTarget.Url("https://example.com/b")));
        // So is a link on part of a link, or around one.
        Assert.Throws<IdmlException>(() => document.Hyperlinks.Add(story.FindRange("agent"), HyperlinkTarget.Url("https://example.com/b")));
        Assert.Throws<IdmlException>(() => document.Hyperlinks.Add(story.FindRange("the Netherfield estate agent online"), HyperlinkTarget.Url("https://example.com/b")));
        Assert.Single(document.Hyperlinks.All);
    }

    [Fact]
    public void Validation_warns_about_links_whose_source_or_destination_is_gone()
    {
        var (document, story, headings) = Sample();
        using var _ = document;
        var box = document.Pages[0].AddRectangle(new Rect(36, 300, 160, 50));
        document.Hyperlinks.Add(box, HyperlinkTarget.Url("https://example.com"));
        var anchor = document.Hyperlinks.AddAnchor(headings.FindRange("The Ball"), "Ballroom");
        document.Hyperlinks.Add(story.FindRange("library"), HyperlinkTarget.ToAnchor(anchor), new HyperlinkOptions { Name = "To ballroom" });
        Assert.Empty(IdmlValidator.Validate(document).Issues);

        box.Remove();
        anchor.Element.Remove();

        var issues = IdmlValidator.Validate(document).Issues;
        Assert.Contains(issues, issue => issue.Code == "hyperlink-source-missing" && issue.Severity == IssueSeverity.Warning);
        Assert.Contains(issues, issue => issue.Code == "hyperlink-destination-missing" && issue.Message.Contains("To ballroom", StringComparison.Ordinal));
    }

    private static string TextOpsText(XElement element) => string.Concat(element.Descendants("Content").Select(content => content.Value));
}
