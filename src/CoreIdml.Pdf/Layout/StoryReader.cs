using System.Text;
using System.Xml.Linq;
using CoreIdml.Dom;
using CoreIdml.Pdf.Fonts;

namespace CoreIdml.Pdf.Layout;

/// <summary>
/// Turns story (or table cell) XML into paragraphs of styled inline items, resolving every run's formatting
/// through <see cref="AttributeResolver"/> (local, character style, paragraph, paragraph style, BasedOn chains).
/// </summary>
internal sealed class StoryReader
{
    private static readonly HashSet<string> Transparent =
        ["ParagraphStyleRange", "CharacterStyleRange", "XMLElement", "HyperlinkTextSource", "HyperlinkTextDestination", "Change", "Story"];

    private static readonly HashSet<string> Skipped =
        ["Properties", "Note", "XMLAttribute", "XMLComment", "XMLInstruction", "DTD", "StoryPreference", "InCopyExportOption",
         "Rectangle", "Oval", "Polygon", "GraphicLine", "TextFrame", "Group", "Button", "EPSText", "Image", "PDF", "EPS", "Index", "Bookmark"];

    private readonly IdmlDocument document;
    private readonly AttributeResolver resolver;
    private readonly FontLibrary fonts;
    private readonly Dictionary<XElement, RunStyle> runStyles = [];
    private readonly Dictionary<XElement, ParagraphFormatting> paragraphFormats = [];
    private readonly NestedStyles nestedStyles;

    // Anchored items live in a story, not a spread; their geometry does not depend on the spread they are wrapped with.
    private Spread? anchorSpread;

    public StoryReader(IdmlDocument document, AttributeResolver resolver, FontLibrary fonts)
    {
        this.document = document;
        this.resolver = resolver;
        this.fonts = fonts;
        nestedStyles = new NestedStyles(this);
    }

    public AttributeResolver Resolver => resolver;

    /// <summary>Reads the paragraphs of a story or of a table cell.</summary>
    public IReadOnlyList<ParagraphModel> Read(XElement container)
    {
        var paragraphs = new List<ParagraphModel>();
        var items = new List<InlineItem>();
        // The element each item came from, and zero-width special characters between items, for nested and GREP styles.
        var sources = new List<XElement>();
        var hidden = new List<(int Before, char Code)>();
        // Text anchors (HyperlinkTextDestination, ParagraphDestination) and the index of the item they come before.
        var anchors = new List<(int Index, string Id)>();
        XElement? currentRange = null;
        // Where the paragraph's text starts: its list marker takes this character's formatting.
        XElement? firstText = null;
        RunStyle? lastStyle = null;
        var markers = new ListMarkers(this, container.Name.LocalName == "Story" ? CarriedInto(container) : null);

        void EndParagraph(XElement? markSource)
        {
            var range = currentRange ?? markSource?.AncestorsAndSelf("ParagraphStyleRange").FirstOrDefault();
            NestedStyleText? lineStyles = null;
            var markStyle = markSource is not null ? StyleOf(markSource) : lastStyle ?? (range is not null ? StyleOf(range) : DefaultStyle());
            MarkLinks(items, sources, anchors);
            if (range is not null && nestedStyles.Apply(range, items, sources, hidden) is { } styled)
            {
                items = [.. styled.Items(0, styled.LineStyle(0))];
                lineStyles = styled.HasLineStyles ? styled : null;
            }
            if (range is not null && markers.Marker(range, firstText ?? markSource ?? range) is { } marker)
            {
                items.InsertRange(0, marker);
            }
            paragraphs.Add(new ParagraphModel(range is null ? new ParagraphFormatting() : FormatOf(range), items, markStyle)
            {
                ParagraphStyle = range?.Attribute("AppliedParagraphStyle")?.Value,
                LineStyles = lineStyles,
            });
            items = [];
            sources.Clear();
            hidden.Clear();
            currentRange = null;
            firstText = null;
        }

        void Walk(XElement element)
        {
            foreach (var child in element.Elements())
            {
                var name = child.Name.LocalName;
                switch (name)
                {
                    case "Content":
                        currentRange ??= child.Ancestors("ParagraphStyleRange").FirstOrDefault();
                        if (firstText is null && child.Nodes().Any())
                        {
                            firstText = child;
                        }
                        var style = StyleOf(child);
                        lastStyle = style;
                        AddContent(child, style, items, hidden);
                        break;
                    case "Br":
                        currentRange ??= child.Ancestors("ParagraphStyleRange").FirstOrDefault();
                        EndParagraph(child);
                        break;
                    case "Table":
                        currentRange ??= child.Ancestors("ParagraphStyleRange").FirstOrDefault();
                        items.Add(new TableItem(child, StyleOf(child)));
                        break;
                    case "TextVariableInstance":
                        currentRange ??= child.Ancestors("ParagraphStyleRange").FirstOrDefault();
                        firstText ??= child;
                        lastStyle = StyleOf(child);
                        items.Add(new TextVariableItem(child, lastStyle));
                        break;
                    case "Footnote":
                        // Its paragraphs are its own text, composed at the foot of the column; here only its number.
                        currentRange ??= child.Ancestors("ParagraphStyleRange").FirstOrDefault();
                        items.Add(new FootnoteItem(child, NoteMarkerStyle(child, Footnotes.MarkerStyle, Footnotes.MarkerPositioning)) { Generated = true });
                        break;
                    case "Endnote":
                        currentRange ??= child.Ancestors("ParagraphStyleRange").FirstOrDefault();
                        items.Add(new TextItem(EndnoteNumber(child.Attribute("Self")?.Value, reference: true), NoteMarkerStyle(child, Endnotes.MarkerStyle, Endnotes.MarkerPositioning)) { Generated = true });
                        break;
                    case "Cell" or "Row" or "Column":
                        break;
                    case var _ when TextVisibility.IsHiddenScope(child):
                        // Deleted tracked text and text hidden by its conditions are not drawn: InDesign lays out the
                        // document's current text (11-long-tracked-changes, 11-long-conditional-text).
                        break;
                    case "HyperlinkTextDestination" or "ParagraphDestination":
                        if (child.Attribute("Self")?.Value is { } anchor)
                        {
                            anchors.Add((items.Count, anchor));
                        }
                        break;
                    case "Rectangle" or "Oval" or "Polygon" or "GraphicLine" or "TextFrame" or "Group":
                        if (InlineObject(child) is { } inline)
                        {
                            currentRange ??= child.Ancestors("ParagraphStyleRange").FirstOrDefault();
                            items.Add(inline);
                        }
                        break;
                    case var _ when Skipped.Contains(name):
                        break;
                    case var _ when Transparent.Contains(name):
                        Walk(child);
                        break;
                    default:
                        Walk(child);
                        break;
                }
                while (sources.Count < items.Count)
                {
                    sources.Add(child);
                }
            }
        }

        Walk(container);
        // The last paragraph has no Br; it exists when anything was written after the last Br.
        if (items.Count > 0 || paragraphs.Count == 0 || currentRange is not null)
        {
            EndParagraph(null);
        }
        return paragraphs;
    }

    /// <summary>
    /// Tags the paragraph's items with the hyperlink source they are in (from the element each came from) and with the
    /// text anchors that come before them. Anchors after the paragraph's last item go on to the next paragraph.
    /// </summary>
    private static void MarkLinks(List<InlineItem> items, List<XElement> sources, List<(int Index, string Id)> anchors)
    {
        for (var i = 0; i < Math.Min(items.Count, sources.Count); i++)
        {
            var source = sources[i].AncestorsAndSelf()
                .FirstOrDefault(element => element.Name.LocalName is "HyperlinkTextSource" or "CrossReferenceSource")?.Attribute("Self")?.Value;
            if (source is not null && items[i].LinkSource != source)
            {
                items[i] = items[i] with { LinkSource = source };
            }
        }
        if (anchors.Count == 0)
        {
            return;
        }
        var carried = new List<(int Index, string Id)>();
        foreach (var (index, id) in anchors)
        {
            if (index < items.Count)
            {
                items[index] = items[index] with { Anchors = [.. items[index].Anchors ?? [], id] };
            }
            else
            {
                carried.Add((0, id));
            }
        }
        anchors.Clear();
        anchors.AddRange(carried);
    }

    // ---- lists continued across stories ----------------------------------------------------------------

    // Counters each story starts with, by story id, for the lists that continue across stories; null until needed.
    private Dictionary<string, Dictionary<string, ListMarkers.ListState>>? carriedByStory;

    /// <summary>
    /// The counters <paramref name="story"/> starts with for the lists that continue across stories
    /// (<c>NumberingList@ContinueNumbersAcrossStories="true"</c>): what the stories before it left. Null when the
    /// document has no such list. Stories are ordered by their first frame: page, then top, then left.
    /// </summary>
    private Dictionary<string, ListMarkers.ListState>? CarriedInto(XElement story)
    {
        if (carriedByStory is null)
        {
            carriedByStory = new Dictionary<string, Dictionary<string, ListMarkers.ListState>>(StringComparer.Ordinal);
            var continued = document.DesignMap.Elements("NumberingList")
                .Where(list => list.Attribute("ContinueNumbersAcrossStories")?.Value == "true")
                .Select(list => list.Attribute("Self")?.Value)
                .OfType<string>()
                .ToHashSet(StringComparer.Ordinal);
            if (continued.Count > 0)
            {
                var stories = document.Stories.ToDictionary(s => s.Id, s => s.Element, StringComparer.Ordinal);
                var carried = new Dictionary<string, ListMarkers.ListState>(StringComparer.Ordinal);
                foreach (var id in StoriesInLayoutOrder())
                {
                    if (!stories.TryGetValue(id, out var element))
                    {
                        continue;
                    }
                    carriedByStory[id] = carried;
                    var markers = new ListMarkers(this, carried);
                    CountParagraphs(element, markers);
                    carried = markers.Carried(continued);
                }
            }
        }
        var storyId = story.Attribute("Self")?.Value;
        return storyId is not null && carriedByStory.TryGetValue(storyId, out var state) ? state : null;
    }

    /// <summary>Ids of the stories shown on document pages, ordered by their first frame: page, then top, then left.</summary>
    private List<string> StoriesInLayoutOrder()
    {
        var pageIndex = document.Pages.Select((page, index) => (page.Id, index)).ToDictionary(pair => pair.Id, pair => pair.index, StringComparer.Ordinal);
        var first = new Dictionary<string, (int Page, double Top, double Left)>(StringComparer.Ordinal);
        foreach (var frame in document.Spreads.SelectMany(spread => spread.AllPageItems).OfType<TextFrame>())
        {
            if (frame.StoryId.Length == 0)
            {
                continue;
            }
            var page = frame.Page;
            var bounds = frame.Bounds;
            var key = (page is not null && pageIndex.TryGetValue(page.Id, out var index) ? index : int.MaxValue, Math.Round(bounds.Top, 3), Math.Round(bounds.Left, 3));
            if (!first.TryGetValue(frame.StoryId, out var known) || key.CompareTo(known) < 0)
            {
                first[frame.StoryId] = key;
            }
        }
        return first.OrderBy(pair => pair.Value).ThenBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Key).ToList();
    }

    /// <summary>Advances <paramref name="markers"/> through the paragraphs of a story, as <see cref="Read"/> splits them.</summary>
    private void CountParagraphs(XElement container, ListMarkers markers)
    {
        XElement? currentRange = null;
        var hasItems = false;
        var count = 0;

        void EndParagraph(XElement? markSource)
        {
            if ((currentRange ?? markSource?.AncestorsAndSelf("ParagraphStyleRange").FirstOrDefault()) is { } range)
            {
                markers.Count(range);
            }
            count++;
            hasItems = false;
            currentRange = null;
        }

        void Walk(XElement element)
        {
            foreach (var child in element.Elements())
            {
                var name = child.Name.LocalName;
                switch (name)
                {
                    case "Content":
                        currentRange ??= child.Ancestors("ParagraphStyleRange").FirstOrDefault();
                        hasItems |= child.Value.Length > 0 || child.Nodes().OfType<XProcessingInstruction>().Any();
                        break;
                    case "Br":
                        currentRange ??= child.Ancestors("ParagraphStyleRange").FirstOrDefault();
                        EndParagraph(child);
                        break;
                    case "Table" or "TextVariableInstance" or "Footnote" or "Endnote":
                        currentRange ??= child.Ancestors("ParagraphStyleRange").FirstOrDefault();
                        hasItems = true;
                        break;
                    case "Cell" or "Row" or "Column":
                        break;
                    case var _ when TextVisibility.IsHiddenScope(child):
                        break;
                    case "Rectangle" or "Oval" or "Polygon" or "GraphicLine" or "TextFrame" or "Group":
                        if (InlineObject(child) is not null)
                        {
                            currentRange ??= child.Ancestors("ParagraphStyleRange").FirstOrDefault();
                            hasItems = true;
                        }
                        break;
                    case var _ when Skipped.Contains(name):
                        break;
                    default:
                        Walk(child);
                        break;
                }
            }
        }

        Walk(container);
        if (hasItems || count == 0 || currentRange is not null)
        {
            EndParagraph(null);
        }
    }

    // ---- footnotes and endnotes -------------------------------------------------------------------------

    private FootnoteOptions? footnoteOptions;
    private EndnoteOptions? endnoteOptions;
    private Dictionary<string, int>? endnoteOrdinals;
    private Dictionary<string, int>? footnotesBefore;

    /// <summary>The document's footnote options.</summary>
    public FootnoteOptions Footnotes => footnoteOptions ??= FootnoteOptions.Read(document);

    private EndnoteOptions Endnotes => endnoteOptions ??= EndnoteOptions.Read(document);

    /// <summary>
    /// The formatting of a note's reference number: the text's where the note is (11-long-footnotes-endnotes keeps
    /// every reference in a run of its own with <c>Position="Superscript"</c>: 5.83 pt, 3.33 pt up in 10 pt text),
    /// under the options' character style, superscript or subscript as the options' marker positioning says
    /// (<c>SuperscriptMarker</c>; <c>SubscriptMarker</c>, and <c>NormalMarker</c> leaving the run's own position,
    /// from memory).
    /// </summary>
    private RunStyle NoteMarkerStyle(XElement note, string? characterStyle, string positioning)
    {
        var style = characterStyle is null ? StyleOf(note) : StyleOf(note, [characterStyle]);
        return positioning switch
        {
            "SuperscriptMarker" when style.Position != "Superscript" => style with { Position = "Superscript" },
            "SubscriptMarker" when style.Position != "Subscript" => style with { Position = "Subscript" },
            _ => style,
        };
    }

    /// <summary>
    /// The number of endnote <paramref name="id"/> (an <c>Endnote@Self</c>): its place among the endnotes of the
    /// document's endnote stories (<c>EndnoteRange@SourceEndnote</c>, in story order: InDesign keeps them in the order
    /// of their references; 11-long-footnotes-endnotes p5 numbers the three references 1, 2, 3), from
    /// <c>StartEndnoteNumberAt</c>. An endnote missing from them takes its place among the document's references.
    /// Restarting by section is not done.
    /// </summary>
    private string EndnoteNumber(string? id, bool reference)
    {
        if (endnoteOrdinals is null)
        {
            endnoteOrdinals = new Dictionary<string, int>(StringComparer.Ordinal);
            var endnoteStories = document.Stories.Where(story => story.Element.Attribute("IsEndnoteStory")?.Value == "true").ToList();
            foreach (var range in endnoteStories.SelectMany(story => story.Element.Descendants("EndnoteRange")))
            {
                if (range.Attribute("SourceEndnote")?.Value is { } source)
                {
                    endnoteOrdinals.TryAdd(source, endnoteOrdinals.Count);
                }
            }
            var listed = endnoteOrdinals.Count;
            foreach (var endnote in document.Stories.SelectMany(story => story.Element.Descendants("Endnote")).Where(endnote => !TextVisibility.IsHidden(endnote)))
            {
                if (endnote.Attribute("Self")?.Value is { } self && !endnoteOrdinals.ContainsKey(self))
                {
                    endnoteOrdinals[self] = listed++;
                }
            }
        }
        var ordinal = id is not null && endnoteOrdinals.TryGetValue(id, out var known) ? known : 0;
        return Endnotes.Format(Endnotes.StartAt + ordinal, reference);
    }

    /// <summary>
    /// How many footnotes the stories before <paramref name="story"/> hold (in layout order: page, then top, then
    /// left): where its numbering goes on when footnotes are numbered through the document without restarting.
    /// </summary>
    public int FootnotesBefore(XElement story)
    {
        if (footnotesBefore is null)
        {
            footnotesBefore = new Dictionary<string, int>(StringComparer.Ordinal);
            var stories = document.Stories.ToDictionary(s => s.Id, s => s.Element, StringComparer.Ordinal);
            var count = 0;
            foreach (var id in StoriesInLayoutOrder())
            {
                footnotesBefore[id] = count;
                if (stories.TryGetValue(id, out var element))
                {
                    count += element.Descendants("Footnote").Count(footnote => !TextVisibility.IsHidden(footnote));
                }
            }
        }
        return story.Attribute("Self")?.Value is { } storyId && footnotesBefore.TryGetValue(storyId, out var before) ? before : 0;
    }

    /// <summary>
    /// A page item anchored in the text: inline (InDesign's default), above the line or custom-positioned
    /// (<c>AnchoredPosition</c> <c>InlinePosition</c>, <c>AboveLine</c>, <c>Anchored</c>). Each
    /// <c>AnchoredObjectSetting</c> attribute comes from the item, else its object style chain.
    /// </summary>
    private InlineObjectItem? InlineObject(XElement element)
    {
        var settings = resolver.ObjectChain(element).Select(source => source.Element("AnchoredObjectSetting")).OfType<XElement>().ToList();
        string? Setting(string name) => settings.Select(setting => setting.Attribute(name)?.Value).FirstOrDefault(value => value is not null);
        double Number(string name) => Values.Number(Setting(name), 0);
        var position = Setting("AnchoredPosition") ?? "InlinePosition";
        if (position is not ("InlinePosition" or "AboveLine" or "Anchored"))
        {
            return null;
        }
        anchorSpread ??= new Spread(document, string.Empty, new XElement("Spread"));
        if (PageItem.TryWrap(document, anchorSpread, element) is not { } item)
        {
            return null;
        }
        var bounds = VisibleBounds(item);
        if (bounds.Width <= 0 && bounds.Height <= 0)
        {
            return null;
        }
        // Inline: a positive Y offset raises the object above the baseline.
        return new InlineObjectItem(element, bounds, Number("AnchorYoffset"), StyleOf(element))
        {
            Anchored = position == "InlinePosition"
                ? null
                : new AnchorSettings(
                    position == "AboveLine",
                    Setting("AnchorPoint") ?? "BottomRightAnchor",
                    Setting("HorizontalAlignment") ?? "LeftAlign",
                    Setting("HorizontalReferencePoint") ?? "TextFrame",
                    Setting("VerticalAlignment") ?? "TopAlign",
                    Setting("VerticalReferencePoint") ?? "LineBaseline",
                    Number("AnchorXoffset"),
                    Number("AnchorYoffset"),
                    Number("AnchorSpaceAbove"),
                    Setting("PinPosition") != "false",
                    Setting("SpineRelative") == "true")
                {
                    // Around the box (an object-shape wrap too); the spine sides as on a right page.
                    Wrap = position == "Anchored" && WrapRegion.Read(WrapRegion.PreferenceOf(resolver.ObjectChain(element)), leftPage: false) is { } wrap
                        ? wrap with { Box = bounds }
                        : null,
                },
        };
    }

    /// <summary>Bounds including the part of the stroke outside the path, as InDesign sizes an inline object.</summary>
    private Rect VisibleBounds(PageItem item)
    {
        if (item is Group group && group.Items.Count > 0)
        {
            var children = group.Items.Select(VisibleBounds).ToList();
            return Rect.FromEdges(children.Min(r => r.Left), children.Min(r => r.Top), children.Max(r => r.Right), children.Max(r => r.Bottom));
        }
        var bounds = item.SpreadBounds;
        var weight = Values.Number(resolver.Item(item.Element, "StrokeWeight"), 0);
        var color = resolver.Item(item.Element, "StrokeColor");
        if (weight <= 0 || color is null || color == "Swatch/None")
        {
            return bounds;
        }
        var outside = (resolver.Item(item.Element, "StrokeAlignment") ?? "CenterAlignment") switch
        {
            "InsideAlignment" => 0,
            "OutsideAlignment" => weight,
            _ => weight / 2,
        };
        return Rect.FromEdges(bounds.Left - outside, bounds.Top - outside, bounds.Right + outside, bounds.Bottom + outside);
    }

    private void AddContent(XElement content, RunStyle style, List<InlineItem> items, List<(int Before, char Code)> hidden)
    {
        var text = new StringBuilder();
        var run = content.Ancestors("CharacterStyleRange").FirstOrDefault();
        void Flush()
        {
            if (text.Length > 0)
            {
                items.Add(new TextItem(text.ToString(), style) { CharacterStyle = run?.Attribute("AppliedCharacterStyle")?.Value });
                text.Clear();
            }
        }
        foreach (var node in content.Nodes())
        {
            switch (node)
            {
                case XText value:
                    foreach (var c in value.Value)
                    {
                        switch (c)
                        {
                            case '\t':
                                Flush();
                                items.Add(new TabItem(style));
                                break;
                            case '\u2028' or '\n' or '\r':
                                Flush();
                                items.Add(new LineBreakItem(style));
                                break;
                            case (char)0xFEFF:
                                // Zero width no-break space: nothing to draw (InDesign wraps each endnote's text in
                                // the endnote story in them, 11-long-footnotes-endnotes p6).
                                break;
                            default:
                                text.Append(c);
                                break;
                        }
                    }
                    break;
                case XProcessingInstruction { Target: "ACE" } instruction:
                    switch (instruction.Data.Trim())
                    {
                        case "4":
                            // The note's number at the start of its text: known once its reference is placed (a
                            // footnote), or from the order of the endnote story (an endnote; the sample's endnotes
                            // have none, so their form there is from memory).
                            Flush();
                            items.Add(content.Ancestors("EndnoteRange").FirstOrDefault() is { } range
                                ? new TextItem(EndnoteNumber(range.Attribute("SourceEndnote")?.Value, reference: false), style) { Generated = true }
                                : new FootnoteNumberItem(style) { Generated = true });
                            break;
                        case "18":
                            // Current, next and previous page numbers share the code; the run's PageNumberType
                            // tells them apart (11-long-markers-variables, jump lines).
                            Flush();
                            items.Add(new PageNumberItem(style, run?.Attribute("PageNumberType")?.Value switch
                            {
                                "NextPageNumber" => PageMarker.Next,
                                "PreviousPageNumber" => PageMarker.Previous,
                                _ => PageMarker.Current,
                            }));
                            break;
                        case "19":
                            Flush();
                            items.Add(new PageNumberItem(style, PageMarker.Section));
                            break;
                        case "8":
                            Flush();
                            items.Add(new TabItem(style, RightIndentTab: true));
                            break;
                        case "3":
                        case "7":
                            // End nested style here, indent to here: not drawn, but nested and GREP styles see them.
                            Flush();
                            hidden.Add((items.Count, (char)(instruction.Data.Trim() == "3" ? 3 : 7)));
                            break;
                    }
                    break;
            }
        }
        Flush();
    }

    /// <summary>The formatting of text at a Content/Br/run element.</summary>
    public RunStyle StyleOf(XElement element)
    {
        var run = element.AncestorsAndSelf("CharacterStyleRange").FirstOrDefault()
            ?? element.AncestorsAndSelf("ParagraphStyleRange").FirstOrDefault();
        if (run is null)
        {
            return DefaultStyle();
        }
        if (runStyles.TryGetValue(run, out var cached))
        {
            return cached;
        }
        // Every attribute resolves along the same chain (run, character style, paragraph, paragraph style).
        var style = Build(resolver.TextChain(run), run, null, null);
        runStyles[run] = style;
        return style;
    }

    private readonly Dictionary<(XElement, string), RunStyle> layeredStyles = [];

    /// <summary>
    /// The formatting of text at <paramref name="element"/> under character styles applied by the paragraph's nested,
    /// line and GREP styles (<paramref name="layers"/>, lowest first): each sits above the run's own character style and
    /// below its local formatting, and defines only the attributes it sets (see <see cref="NestedStyles"/>).
    /// </summary>
    public RunStyle StyleOf(XElement element, IReadOnlyList<string> layers)
    {
        if (layers.Count == 0)
        {
            return StyleOf(element);
        }
        var run = element.AncestorsAndSelf("CharacterStyleRange").FirstOrDefault()
            ?? element.AncestorsAndSelf("ParagraphStyleRange").FirstOrDefault();
        if (run is null)
        {
            return DefaultStyle();
        }
        var key = (run, string.Join('\n', layers));
        if (!layeredStyles.TryGetValue(key, out var style))
        {
            var chain = new List<XElement>(resolver.TextChain(run));
            var at = run.Name.LocalName == "CharacterStyleRange" ? 1 : 0;
            for (var i = layers.Count - 1; i >= 0; i--)
            {
                var layer = resolver.StyleChain(layers[i]);
                chain.InsertRange(at, layer);
                at += layer.Count;
            }
            style = Build(chain, run, null, null);
            layeredStyles[key] = style;
        }
        return style;
    }

    private readonly Dictionary<(XElement, string?, string?, string?), RunStyle> markerStyles = [];

    /// <summary>
    /// The formatting of a list's bullet or number: the text at <paramref name="firstText"/> under the list's
    /// character style (<paramref name="characterStyle"/>), in the bullet's own font when it has one.
    /// </summary>
    public RunStyle MarkerStyle(XElement firstText, string? characterStyle, string? family, string? fontStyle)
    {
        var run = firstText.AncestorsAndSelf("CharacterStyleRange").FirstOrDefault()
            ?? firstText.AncestorsAndSelf("ParagraphStyleRange").FirstOrDefault();
        if (run is null)
        {
            return DefaultStyle();
        }
        var key = (run, characterStyle, family, fontStyle);
        if (!markerStyles.TryGetValue(key, out var style))
        {
            var listStyle = resolver.StyleChain(characterStyle);
            style = listStyle.Count == 0 && family is null
                ? StyleOf(firstText)
                : Build([.. listStyle, .. resolver.TextChain(run)], run, family, fontStyle);
            markerStyles[key] = style;
        }
        return style;
    }

    /// <summary>
    /// A paragraph property stored as an element with attributes (<c>BulletChar</c>, <c>NumberingRestartPolicies</c>):
    /// the paragraph's own, else its style chain's.
    /// </summary>
    public XElement? ParagraphProperty(XElement range, string name) =>
        range.Element("Properties")?.Element(name)
        ?? resolver.StyleChain(range.Attribute("AppliedParagraphStyle")?.Value)
            .Select(style => style.Element("Properties")?.Element(name))
            .FirstOrDefault(element => element is not null);

    private RunStyle Build(IReadOnlyList<XElement> chain, XElement run, string? familyOverride, string? fontStyleOverride)
    {
        string? Get(string name) => AttributeResolver.First(chain, name);
        var family = familyOverride ?? Get("AppliedFont") ?? "Minion Pro";
        var fontStyle = fontStyleOverride ?? (familyOverride is not null ? "Regular" : null) ?? Get("FontStyle") ?? "Regular";
        var size = Values.Number(Get("PointSize"), 12);
        if (size <= 0)
        {
            size = 12;
        }
        var fillReference = Get("FillColor") ?? "Color/Black";
        var fill = document.Swatches.ResolveColor(fillReference);
        var tint = Values.Number(Get("FillTint"), -1);
        if (fill is not null && tint >= 0)
        {
            fill = fill.WithTint(tint);
        }
        if (fill is not null && Get("OverprintFill") == "true")
        {
            // Overprint Fill on text (Character Color panel), as on page items.
            fill = fill with { Overprint = true };
        }
        TextGradient? GradientOf(string part, string? reference) =>
            reference is not null && document.Swatches.ResolveGradient(reference) is { } resolved
                ? new TextGradient(resolved, Values.List(Get($"Gradient{part}Start")) is [var x, var y] ? new Point(x, y) : default,
                    Values.Number(Get($"Gradient{part}Length"), -1), Values.Number(Get($"Gradient{part}Angle"), 0))
                : null;
        var gradient = fill is null ? GradientOf("Fill", fillReference) : null;
        var leadingValue = Get("Leading");
        double? leading = leadingValue is null || leadingValue == "Auto" ? null : Values.Number(leadingValue);
        var kerning = Get("KerningMethod") ?? "$ID/Metrics";
        return new RunStyle
        {
            Font = fonts.Resolve(family, fontStyle, PostScriptName(family, fontStyle), run.AncestorsAndSelf("Story").FirstOrDefault()?.Attribute("Self")?.Value),
            FontIsSubstitute = !fonts.IsAvailable(family, fontStyle),
            Size = size,
            Fill = fill,
            FillGradient = gradient,
            Tracking = Values.Number(Get("Tracking"), 0),
            HorizontalScale = Math.Max(0.01, Values.Number(Get("HorizontalScale"), 100) / 100),
            VerticalScale = Math.Max(0.01, Values.Number(Get("VerticalScale"), 100) / 100),
            BaselineShift = Values.Number(Get("BaselineShift"), 0),
            Capitalization = Get("Capitalization") ?? "Normal",
            Position = Get("Position") ?? "Normal",
            Underline = Get("Underline") == "true" ? Rule(Get, "Underline") : null,
            StrikeThrough = Get("StrikeThru") == "true" ? Rule(Get, "StrikeThrough") : null,
            Stroke = Stroke(Get, GradientOf),
            Skew = Values.Number(Get("Skew"), 0),
            Kerning = kerning is not ("None" or "$ID/None"),
            Ligatures = Get("Ligatures") != "false",
            Leading = leading is > 0 ? leading : null,
            AutoLeading = Values.Number(Get("AutoLeading"), 120) / 100,
            Language = Get("AppliedLanguage"),
            NoBreak = Get("NoBreak") == "true",
        };
    }

    /// <summary>
    /// The stroke on the glyph outlines: <c>StrokeColor</c> (a swatch, a tint or a gradient; [None] for none, the
    /// default), <c>StrokeWeight</c>, <c>StrokeTint</c>, <c>StrokeAlignment</c>, <c>EndJoin</c> and <c>MiterLimit</c>.
    /// </summary>
    private TextStroke? Stroke(Func<string, string?> get, Func<string, string?, TextGradient?> gradientOf)
    {
        var reference = get("StrokeColor");
        var weight = Values.Number(get("StrokeWeight"), 1);
        if (reference is null || weight <= 0)
        {
            return null;
        }
        var color = document.Swatches.ResolveColor(reference);
        var tint = Values.Number(get("StrokeTint"), -1);
        if (color is not null && tint >= 0)
        {
            color = color.WithTint(tint);
        }
        if (color is not null && get("OverprintStroke") == "true")
        {
            color = color with { Overprint = true };
        }
        var gradient = color is null ? gradientOf("Stroke", reference) : null;
        if (color is null && gradient is null)
        {
            return null;
        }
        return new TextStroke(color, gradient, weight, (get("StrokeAlignment") ?? "OutsideAlignment") == "OutsideAlignment",
            get("EndJoin") switch { "RoundEndJoin" => 1, "BevelEndJoin" => 2, _ => 0 }, Values.Number(get("MiterLimit"), 4));
    }

    /// <summary>
    /// An underline (<paramref name="prefix"/> <c>Underline</c>) or strikethrough (<c>StrikeThrough</c>) and its
    /// options: weight and offset (−9999, InDesign's "auto", gives null), colour (<c>Text Color</c> or a swatch, a
    /// child element under Properties), tint, type and gap colour and tint.
    /// </summary>
    private TextRule Rule(Func<string, string?> get, string prefix)
    {
        static double? Explicit(string? value) => Values.Number(value) is { } number and > -9999 ? number : null;
        var colorReference = get(prefix + "Color") ?? "Text Color";
        var textColor = colorReference == "Text Color";
        var gap = document.Swatches.ResolveColor(get(prefix + "GapColor"));
        var gapTint = Values.Number(get(prefix + "GapTint"), -1);
        return new TextRule(
            Explicit(get(prefix + "Weight")) is { } weight ? Math.Max(0, weight) : null,
            Explicit(get(prefix + "Offset")),
            textColor,
            textColor ? null : document.Swatches.ResolveColor(colorReference),
            Values.Number(get(prefix + "Tint"), -1),
            get(prefix + "Type") ?? "StrokeStyle/$ID/Solid",
            (gap is not null && gapTint >= 0 ? gap.WithTint(gapTint) : gap) is { } gapColor ? gapColor with { Overprint = get(prefix + "GapOverprint") == "true" } : null,
            get(prefix + "Overprint") == "true");
    }

    private Dictionary<(string, string), string>? postScriptNames;

    /// <summary>The PostScript name InDesign recorded for a family and style in Resources/Fonts.xml.</summary>
    private string? PostScriptName(string family, string style)
    {
        if (postScriptNames is null)
        {
            postScriptNames = [];
            foreach (var font in document.Package.TryGetXml("Resources/Fonts.xml")?.Root?.Descendants("Font") ?? [])
            {
                var key = (font.Attribute("FontFamily")?.Value ?? string.Empty, font.Attribute("FontStyleName")?.Value ?? string.Empty);
                if (font.Attribute("PostScriptName")?.Value is { Length: > 0 } name && name != "$ID/")
                {
                    postScriptNames.TryAdd(key, name);
                }
            }
        }
        return postScriptNames.TryGetValue((family, style), out var value) ? value : null;
    }

    public RunStyle DefaultStyle() => new() { Font = fonts.Resolve("Minion Pro", "Regular") };

    /// <summary>
    /// The story's optical margin size when Optical Margin Alignment is on (<c>StoryPreference</c>, which InDesign writes
    /// in every story) and the paragraph does not ignore it; null for text in a table cell (from memory).
    /// </summary>
    private static double? OpticalMarginSize(XElement range, bool ignored)
    {
        if (ignored || range.Ancestors("Cell").Any() || range.Ancestors("Story").FirstOrDefault()?.Element("StoryPreference") is not { } preference
            || preference.Attribute("OpticalMarginAlignment")?.Value != "true")
        {
            return null;
        }
        return Values.Number(preference.Attribute("OpticalMarginSize")?.Value, 12) is var size and > 0 ? size : null;
    }

    public ParagraphFormatting FormatOf(XElement range)
    {
        if (paragraphFormats.TryGetValue(range, out var cached))
        {
            return cached;
        }
        string? Get(string name) => resolver.Paragraph(range, name);
        var tabs = new List<ResolvedTab>();
        var tabSource = range.Element("Properties")?.Element("TabList")
            ?? resolver.StyleChain(range.Attribute("AppliedParagraphStyle")?.Value)
                .Select(style => style.Element("Properties")?.Element("TabList")).FirstOrDefault(list => list is not null);
        if (tabSource is not null)
        {
            foreach (var item in tabSource.Elements("ListItem"))
            {
                var position = Values.Number(item.Element("Position")?.Value);
                if (position is not null)
                {
                    tabs.Add(new ResolvedTab(position.Value, item.Element("Alignment")?.Value ?? "LeftAlign",
                        item.Element("AlignmentCharacter")?.Value is { Length: > 0 } character ? character : ".", item.Element("Leader")?.Value ?? string.Empty));
                }
            }
        }
        var format = new ParagraphFormatting
        {
            Justification = Get("Justification") ?? "LeftAlign",
            SpaceBefore = Values.Number(Get("SpaceBefore"), 0),
            SpaceAfter = Values.Number(Get("SpaceAfter"), 0),
            LeftIndent = Values.Number(Get("LeftIndent"), 0),
            RightIndent = Values.Number(Get("RightIndent"), 0),
            FirstLineIndent = Values.Number(Get("FirstLineIndent"), 0),
            LastLineIndent = Values.Number(Get("LastLineIndent"), 0),
            Tabs = tabs.OrderBy(tab => tab.Position).ToList(),
            Hyphenation = new HyphenationSettings(
                Get("Hyphenation") != "false",
                (int)Values.Number(Get("HyphenateAfterFirst"), 2),
                (int)Values.Number(Get("HyphenateBeforeLast"), 2),
                (int)Values.Number(Get("HyphenateWordsLongerThan"), 5),
                Get("HyphenateCapitalizedWords") != "false",
                Values.Number(Get("HyphenationZone"), 36),
                (int)Values.Number(Get("HyphenateLadderLimit"), 3)),
            ParagraphComposer = !(Get("Composer") ?? "HL Composer").Contains("Single", StringComparison.Ordinal),
            Spacing = JustificationSettings.FromPercentages(
                Values.Number(Get("MinimumWordSpacing"), 80), Values.Number(Get("DesiredWordSpacing"), 100), Values.Number(Get("MaximumWordSpacing"), 133),
                Values.Number(Get("MinimumLetterSpacing"), 0), Values.Number(Get("DesiredLetterSpacing"), 0), Values.Number(Get("MaximumLetterSpacing"), 0),
                Values.Number(Get("MinimumGlyphScaling"), 100), Values.Number(Get("DesiredGlyphScaling"), 100), Values.Number(Get("MaximumGlyphScaling"), 100),
                Get("SingleWordJustification") ?? "FullyJustified"),
            // The other GridAlignment values (AlignEmTop, AlignEmCenter, ...) align to a CJK layout grid, not done.
            AlignToBaselineGrid = Get("GridAlignment") == "AlignBaseline",
            OpticalMarginSize = OpticalMarginSize(range, Get("IgnoreOpticalMargin") == "true"),
            GridAlignFirstLineOnly = Get("GridAlignFirstLineOnly") == "true",
            Keeps = new KeepOptions(
                (int)Values.Number(Get("KeepWithNext"), 0),
                Get("KeepLinesTogether") == "true",
                Get("KeepAllLinesTogether") == "true",
                (int)Values.Number(Get("KeepFirstLines"), 2),
                (int)Values.Number(Get("KeepLastLines"), 2),
                Get("StartParagraph") ?? "Anywhere"),
            DropCap = (int)Values.Number(Get("DropCapLines"), 0) is var lines and > 0 && (int)Values.Number(Get("DropCapCharacters"), 0) is var characters and > 0
                ? new DropCapFormat(lines, characters, ((int)Values.Number(Get("DropcapDetail"), 0) & 1) != 0)
                : null,
            ColumnSpan = Get("SpanColumnType") is "SpanColumns" or "SplitColumns"
                ? new ColumnSpanFormat(
                    Get("SpanColumnType") == "SplitColumns",
                    // "All" (InDesign's default) spans every column; a split paragraph then takes two sub-columns.
                    (int)Values.Number(Get("SpanSplitColumnCount"), Get("SpanColumnType") == "SplitColumns" ? 2 : 0),
                    Values.Number(Get("SplitColumnInsideGutter"), 6),
                    Values.Number(Get("SplitColumnOutsideGutter"), 0),
                    Values.Number(Get("SpanColumnMinSpaceBefore"), 0),
                    Values.Number(Get("SpanColumnMinSpaceAfter"), 0))
                : null,
            RuleAbove = ParagraphDecorations.Rule(Get, "RuleAbove", document.Swatches),
            RuleBelow = ParagraphDecorations.Rule(Get, "RuleBelow", document.Swatches),
            Border = ParagraphDecorations.Border(Get, document.Swatches),
            Shading = ParagraphDecorations.Shading(Get, document.Swatches),
        };
        paragraphFormats[range] = format;
        return format;
    }
}
