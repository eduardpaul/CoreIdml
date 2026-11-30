using System.Text;
using System.Xml.Linq;
using CoreIdml.Xml;

namespace CoreIdml.Dom;

/// <summary>
/// The text of a cross-reference, built from its format's building blocks as InDesign builds it. Measured in
/// doc-samples 11-long-links-bookmarks: the cross-reference to the paragraph "The Ball" with "Full Paragraph" (blocks
/// <c>"</c>, the paragraph, <c>"</c>) stores <c>“The Ball”</c>, so the format's straight quotes became the language's
/// typographic ones (the document has Use Typographer's Quotes on, English: USA). InDesign keeps that text in the
/// <c>CrossReferenceSource</c> and exports it as stored; it does not build it again when it opens a document, it marks
/// out-of-date cross-references in the Hyperlinks panel until they are updated (from memory).
/// </summary>
internal static class CrossReferenceText
{
    public const string DefaultFormat = "Full Paragraph & Page Number";

    /// <summary>InDesign's built-in formats, block by block, as every document stores them (11-long-links-bookmarks, designmap.xml).</summary>
    private static readonly (string Name, (string Type, string Text)[] Blocks)[] BuiltIns =
    [
        ("Full Paragraph & Page Number", [("CustomString", "\""), ("FullParagraph", ""), ("CustomString", "\" on page "), ("PageNumber", "")]),
        ("Full Paragraph", [("CustomString", "\""), ("FullParagraph", ""), ("CustomString", "\"")]),
        ("Paragraph Text & Page Number", [("CustomString", "\""), ("ParagraphText", ""), ("CustomString", "\" on page "), ("PageNumber", "")]),
        ("Paragraph Text", [("CustomString", "\""), ("ParagraphText", ""), ("CustomString", "\"")]),
        ("Paragraph Number & Page Number", [("ParagraphNumber", ""), ("CustomString", " on page "), ("PageNumber", "")]),
        ("Paragraph Number", [("ParagraphNumber", "")]),
        ("Text Anchor Name & Page Number", [("CustomString", "\""), ("BookmarkName", ""), ("CustomString", "\" on page "), ("PageNumber", "")]),
        ("Text Anchor Name", [("CustomString", "\""), ("BookmarkName", ""), ("CustomString", "\"")]),
        ("Page Number", [("CustomString", "page "), ("PageNumber", "")]),
    ];

    public static IEnumerable<string> BuiltInNames => BuiltIns.Select(format => format.Name);

    /// <summary>Adds a built-in format the document lacks, after its other formats (InDesign's place: after the document users).</summary>
    public static CrossReferenceFormat? AddBuiltInFormat(IdmlDocument document, string name)
    {
        var builtIn = BuiltIns.FirstOrDefault(format => string.Equals(format.Name, name, StringComparison.OrdinalIgnoreCase));
        if (builtIn.Name is null)
        {
            return null;
        }
        var self = document.NewId();
        var element = new XElement("CrossReferenceFormat",
            new XAttribute("Self", self),
            new XAttribute("Name", builtIn.Name),
            new XAttribute("AppliedCharacterStyle", IdmlNames.NoReference),
            builtIn.Blocks.Select((block, index) => new XElement("BuildingBlock",
                new XAttribute("Self", self + "BuildingBlock" + index),
                new XAttribute("BlockType", block.Type + "BuildingBlock"),
                new XAttribute("AppliedCharacterStyle", IdmlNames.NoReference),
                new XAttribute("CustomText", block.Text.Length == 0 ? IdmlNames.EmptyString : block.Text),
                new XAttribute("AppliedDelimiter", IdmlNames.EmptyString),
                new XAttribute("IncludeDelimiter", "false"))));
        var map = document.DesignMap;
        var anchor = map.Elements("CrossReferenceFormat").LastOrDefault() ?? map.Elements("DocumentUser").LastOrDefault();
        if (anchor is not null)
        {
            anchor.AddAfterSelf(element);
        }
        else if (map.Element(IdmlNames.PackagingNamespace + "BackingStory") is { } backing)
        {
            backing.AddBeforeSelf(element);
        }
        else
        {
            map.Add(element);
        }
        return new CrossReferenceFormat(document, element);
    }

    /// <summary>
    /// The text <paramref name="format"/> builds for a cross-reference to <paramref name="anchor"/>, written at
    /// <paramref name="context"/> (whose language gives the quotes). Paragraph numbers, chapter numbers and partial
    /// paragraphs with a special delimiter are not built: formats using them for a numbered paragraph are refused.
    /// </summary>
    public static string Generate(IdmlDocument document, CrossReferenceFormat format, TextAnchor anchor, XElement context, Func<TextAnchor, Page?>? locate)
    {
        // Text InDesign does not show has no page and no visible paragraph to quote (from memory: no sample refers to
        // hidden text); refused rather than quoting the paragraph after it.
        if (TextVisibility.IsHidden(anchor.Element))
        {
            throw new IdmlException($"Text anchor \"{anchor.Name}\" is in hidden text (hidden conditional or deleted tracked text); show it before referring to it.");
        }
        var builder = new StringBuilder();
        var resolver = new AttributeResolver(document);
        var (paragraphText, numbered) = Paragraph(anchor.Story, anchor.Element, resolver);
        var quotes = Quotes(document, context, resolver);
        var quotePositions = new List<int>();
        foreach (var block in format.Element.Elements("BuildingBlock"))
        {
            var type = block.Attribute("BlockType")?.Value ?? string.Empty;
            switch (type)
            {
                case "CustomStringBuildingBlock":
                    AppendCustom(builder, Text(block.Attribute("CustomText")?.Value), quotePositions);
                    break;
                case "FullParagraphBuildingBlock" when numbered:
                case "ParagraphNumberBuildingBlock" when numbered:
                    throw new IdmlException(IdmlErrorKind.Unsupported,
                        $"The paragraph of anchor \"{anchor.Name}\" is numbered, and format \"{format.Name}\" shows its number, which CoreIdml does not compute; use \"Paragraph Text\" or \"Paragraph Text & Page Number\".");
                case "FullParagraphBuildingBlock" or "ParagraphTextBuildingBlock":
                    builder.Append(paragraphText);
                    break;
                case "ParagraphNumberBuildingBlock":
                    break;
                case "PartialParagraphBuildingBlock":
                    var delimiter = Text(block.Attribute("AppliedDelimiter")?.Value);
                    var cut = delimiter.Length == 1 ? paragraphText.IndexOf(delimiter[0], StringComparison.Ordinal) : -1;
                    builder.Append(cut < 0 ? paragraphText : paragraphText[..(block.Attribute("IncludeDelimiter")?.Value == "true" ? cut + 1 : cut)]);
                    break;
                case "BookmarkNameBuildingBlock":
                    builder.Append(anchor.Name);
                    break;
                case "PageNumberBuildingBlock":
                    builder.Append(PageNumber(anchor, locate));
                    break;
                case "FileNameBuildingBlock":
                    builder.Append(document.DesignMap.Attribute("Name")?.Value is { Length: > 0 } file ? file : "Untitled");
                    break;
                default:
                    throw new IdmlException(IdmlErrorKind.Unsupported, $"Format \"{format.Name}\" uses a {type}, which CoreIdml does not build.");
            }
        }
        return quotes is { } typographic ? Typographic(builder, quotePositions, typographic) : builder.ToString();
    }

    private static string Text(string? value) => value is null or IdmlNames.EmptyString ? string.Empty : value;

    /// <summary>
    /// The page number the anchor is on: from <paramref name="locate"/> (a composer), else the page of the story's frame
    /// (its first frame when threaded). Text on no page shows "PB" (pasteboard) and overset text "OV" (from memory).
    /// </summary>
    private static string PageNumber(TextAnchor anchor, Func<TextAnchor, Page?>? locate)
    {
        if (locate is not null)
        {
            return locate(anchor)?.Name ?? (anchor.Story.Frames.Any(frame => frame.Page is not null) ? "OV" : "PB");
        }
        return anchor.Story.Frames.Select(frame => frame.Page).FirstOrDefault(page => page is not null)?.Name ?? "PB";
    }

    /// <summary>The text of the paragraph the anchor is in (hidden text left out, without its break).</summary>
    public static string ParagraphText(Story story, XElement anchor) => Paragraph(story, anchor, new AttributeResolver(story.Document)).Text;

    private static (string Text, bool Numbered) Paragraph(Story story, XElement anchor, AttributeResolver resolver)
    {
        var scopes = new HashSet<string>(StringComparer.Ordinal) { "Cell", "Footnote", "Note", "Story" };
        var anchorScope = anchor.Ancestors().First(ancestor => scopes.Contains(ancestor.Name.LocalName));
        var text = new StringBuilder();
        var found = false;
        XElement? range = anchor.Ancestors("ParagraphStyleRange").FirstOrDefault();
        foreach (var element in story.Element.Descendants())
        {
            if (element == anchor)
            {
                found = true;
                continue;
            }
            var name = element.Name.LocalName;
            if (name is not ("Content" or "Br") || TextVisibility.IsHidden(element)
                || element.Ancestors().First(ancestor => scopes.Contains(ancestor.Name.LocalName)) != anchorScope)
            {
                continue;
            }
            if (name == "Br")
            {
                if (found)
                {
                    break;
                }
                text.Clear();
                continue;
            }
            text.Append(element.Value);
            range ??= element.Ancestors("ParagraphStyleRange").FirstOrDefault();
        }
        var numbered = range is not null && resolver.Paragraph(range, "BulletsAndNumberingListType") == "NumberedList";
        return (text.ToString(), numbered);
    }

    /// <summary>The opening and closing double and single quotes for text at <paramref name="context"/>, or null without Use Typographer's Quotes.</summary>
    private static (char Open, char Close, char SingleOpen, char SingleClose)? Quotes(IdmlDocument document, XElement context, AttributeResolver resolver)
    {
        var preference = document.Package.TryGetXml("Resources/Preferences.xml")?.Root?.Element("TextPreference");
        if (preference?.Attribute("TypographersQuotes")?.Value == "false")
        {
            return null;
        }
        var language = resolver.Text(context, "AppliedLanguage");
        var definition = document.DesignMap.Elements("Language").FirstOrDefault(element => element.Attribute("Name")?.Value == language);
        var doubles = definition?.Attribute("DoubleQuotes")?.Value is { Length: 2 } d ? d : "“”";
        var singles = definition?.Attribute("SingleQuotes")?.Value is { Length: 2 } s ? s : "‘’";
        return (doubles[0], doubles[1], singles[0], singles[1]);
    }

    /// <summary>Appends a custom string, noting where its straight quotes are (the text a format quotes is left as it is).</summary>
    private static void AppendCustom(StringBuilder builder, string text, List<int> quotePositions)
    {
        foreach (var character in text)
        {
            if (character is '"' or '\'')
            {
                quotePositions.Add(builder.Length);
            }
            builder.Append(character);
        }
    }

    /// <summary>
    /// The custom strings' straight quotes made typographic once the whole text is known: opening where a word follows
    /// and nothing or a space or an opening bracket comes before, closing otherwise. So "Full Paragraph" around a
    /// paragraph ending with a space still closes its quote.
    /// </summary>
    private static string Typographic(StringBuilder builder, List<int> positions, (char Open, char Close, char SingleOpen, char SingleClose) q)
    {
        foreach (var position in positions)
        {
            var before = position == 0 ? (char?)null : builder[position - 1];
            var after = position + 1 < builder.Length ? builder[position + 1] : (char?)null;
            var opening = (before is null || char.IsWhiteSpace(before.Value) || before is '(' or '[' or '{' || before == q.Open || before == q.SingleOpen)
                && after is { } next && !char.IsWhiteSpace(next);
            builder[position] = builder[position] == '"' ? (opening ? q.Open : q.Close) : (opening ? q.SingleOpen : q.SingleClose);
        }
        return builder.ToString();
    }

    /// <summary>Replaces a cross-reference source's text, keeping the source and its runs.</summary>
    public static void SetSourceText(XElement source, string text)
    {
        var contents = source.Descendants("Content").ToList();
        var holder = contents.FirstOrDefault()?.Parent ?? source;
        var replacement = new XElement("Content", IdmlXml.SanitizeText(text));
        if (contents.Count > 0)
        {
            contents[0].AddBeforeSelf(replacement);
        }
        else
        {
            holder.Add(replacement);
        }
        foreach (var content in contents)
        {
            content.Remove();
        }
    }
}
