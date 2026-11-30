using System.Text.Json.Nodes;
using CoreIdml.Dom;
using CoreIdml.Pdf;

namespace CoreIdml.Cli.Tools;

/// <summary>
/// idml_hyperlinks: hyperlinks, cross-references, text anchors and bookmarks in one tool. They share destinations (a
/// URL, a page, a text anchor) and the way text is addressed, and agents use them rarely, so one tool with an action and
/// a kind costs one entry in every tool listing instead of four. The work is done by <see cref="HyperlinkCatalog"/>.
/// </summary>
internal static class HyperlinkTools
{
    private static readonly string[] Views = ["fixed", "fitWindow", "fitWidth", "fitHeight", "fitVisible", "inheritZoom"];

    public static ToolDefinition Definition { get; } = new()
    {
        Name = "idml_hyperlinks",
        Title = "Hyperlinks, cross-references and bookmarks",
        Description =
            "Add, edit or remove hyperlinks, cross-references, text anchors and bookmarks (kind; default hyperlink), as InDesign writes them; update regenerates cross-reference text. " +
            "Text is addressed as in idml_get_story and idml_replace_text: storyId with runIndex (to lastRunIndex) or paragraphIndex, and/or find (occurrence; without storyId, every story). " +
            "hyperlink: the text, or itemId (a frame); to url (mailto: for email), page (0-based; view) or anchor. " +
            "crossReference: to anchor; format (default \"Full Paragraph & Page Number\") builds the text from the anchor's paragraph and page, replacing the text or insert before/after it. " +
            "anchor: name at the text; paragraph: true marks its paragraph (for cross-references). " +
            "bookmark: name to page, anchor or itemId; parent, index (edit moves). " +
            "edit/remove: id (id or name from idml_summarize hyperlinks, bookmarks, anchors); name renames. Remove keeps the text and drops destinations nothing else uses.",
        InputSchema = Schema.Edit(
            """ "action":{"type":"string","enum":["add","edit","remove","update"]},"kind":{"type":"string","enum":["hyperlink","crossReference","anchor","bookmark"]},""" +
            """ "id":{"type":"string","description":"edit/remove/update: id or name"},"name":{"type":"string"},""" +
            """ "storyId":{"type":"string"},"runIndex":{"type":"integer","minimum":0},"lastRunIndex":{"type":"integer","minimum":0},"paragraphIndex":{"type":"integer","minimum":0},""" +
            """ "find":{"type":"string"},"occurrence":{"type":"integer","minimum":1},"itemId":{"type":"string"},""" +
            """ "url":{"type":"string"},"page":{"type":"integer","minimum":0},"view":{"type":"string","enum":["fixed","fitWindow","fitWidth","fitHeight","fitVisible","inheritZoom"]},"anchor":{"type":"string"},"destinationName":{"type":"string"},""" +
            """ "format":{"type":"string"},"insert":{"type":"string","enum":["before","after"]},"paragraph":{"type":"boolean"},"parent":{"type":"string","description":"Bookmark id or name; \"\" top level"},"index":{"type":"integer","minimum":0},""" +
            """ "visible":{"type":"boolean","description":"Visible rectangle; default false"},"highlight":{"type":"string","enum":["none","invert","outline","inset"]},"width":{"type":"string","enum":["thin","medium","thick"]},"dashed":{"type":"boolean"},"borderColor":{"type":"string","description":"Black, Blue, Red, Green..."},"characterStyle":{"type":"string"},""" +
            PdfTools.FontProperties,
            "action"),
        Access = ToolAccess.Edit,
        Apply = Apply,
    };

    private static string Apply(EditContext edit)
    {
        var args = edit.Args;
        var action = args.String("action");
        var kind = args.OptionalString("kind");
        try
        {
            using var pages = new AnchorPages(edit);
            return action switch
            {
                "add" => Add(edit, kind ?? "hyperlink", pages),
                "edit" => Edit(edit, kind, pages),
                "remove" => Remove(edit, kind),
                "update" => Update(edit, pages),
                _ => throw ToolException.Invalid($"Unknown action '{action}': add, edit, remove or update."),
            };
        }
        catch (IdmlException exception) when (exception.Kind is IdmlErrorKind.InvalidOperation or IdmlErrorKind.Unsupported)
        {
            // The library's refusals (a name in use, text across paragraphs, an anchor still used) are input errors here.
            throw ToolException.Invalid(exception.Message);
        }
    }

    private static string Add(EditContext edit, string kind, AnchorPages pages)
    {
        var (document, args) = (edit.Document, edit.Args);
        var links = document.Hyperlinks;
        switch (kind)
        {
            case "hyperlink":
            {
                var target = Target(document, args, forBookmark: false) ?? throw ToolException.Invalid("Pass the destination: url, page or anchor.");
                var options = Options(document, args);
                var link = args.OptionalString("itemId") is { } itemId
                    ? links.Add(LayoutTools.RequireItem(document, args, itemId), target, options)
                    : links.Add(Range(document, args), target, options);
                return Describe(link);
            }
            case "crossReference":
            {
                var anchor = RequireAnchor(document, args.OptionalString("anchor") ?? throw ToolException.Invalid("Pass anchor: the name of the text anchor (or paragraph anchor) the cross-reference goes to."));
                var placement = args.OptionalString("insert") switch
                {
                    null => CrossReferencePlacement.Replace,
                    "before" => CrossReferencePlacement.Before,
                    "after" => CrossReferencePlacement.After,
                    var other => throw ToolException.Invalid($"insert is 'before' or 'after', not '{other}'."),
                };
                return Describe(links.AddCrossReference(Range(document, args), anchor, args.OptionalString("format"), Options(document, args), placement, pages.Locate));
            }
            case "anchor":
            {
                var name = args.OptionalString("name") ?? throw ToolException.Invalid("Pass name: the anchor's name.");
                return Describe(links.AddAnchor(Range(document, args), name, args.Bool("paragraph")));
            }
            case "bookmark":
            {
                var name = args.OptionalString("name") ?? throw ToolException.Invalid("Pass name: the bookmark's title.");
                var target = Target(document, args, forBookmark: true) ?? throw ToolException.Invalid("Pass the destination: page, anchor or itemId.");
                return Describe(links.AddBookmark(name, target, Parent(document, args), args.OptionalInt("index")));
            }
            default:
                throw ToolException.Invalid($"Unknown kind '{kind}': hyperlink, crossReference, anchor or bookmark.");
        }
    }

    private static string Edit(EditContext edit, string? kind, AnchorPages pages)
    {
        var (document, args) = (edit.Document, edit.Args);
        switch (Find(document, args, kind))
        {
            case Hyperlink link:
            {
                if (Target(document, args, forBookmark: false) is { } target)
                {
                    link.SetTarget(target, pages.Locate);
                }
                if (args.OptionalString("format") is { } format)
                {
                    link.SetFormat(format, pages.Locate);
                }
                if (args.OptionalString("name") is { } name)
                {
                    link.Name = name;
                }
                if (args.OptionalBool("visible") is { } visible)
                {
                    link.Visible = visible;
                }
                if (Highlight(args) is { } highlight)
                {
                    link.Highlight = highlight;
                }
                if (Width(args) is { } width)
                {
                    link.Width = width;
                }
                if (args.OptionalBool("dashed") is { } dashed)
                {
                    link.Dashed = dashed;
                }
                if (args.OptionalString("borderColor") is { } color)
                {
                    link.BorderColor = color;
                }
                return Describe(link);
            }
            case Bookmark bookmark:
            {
                if (Target(document, args, forBookmark: true) is { } target)
                {
                    bookmark.SetTarget(target);
                }
                if (args.OptionalString("name") is { } name)
                {
                    bookmark.Name = name;
                }
                if (args.Has("parent") || args.Has("index"))
                {
                    bookmark.Move(args.Has("parent") ? Parent(document, args) : bookmark.Parent, args.OptionalInt("index"));
                }
                return Describe(bookmark);
            }
            default:
                throw ToolException.Invalid("Text anchors cannot be edited: remove the anchor and add it again (after removing what goes to it).");
        }
    }

    private static string Remove(EditContext edit, string? kind)
    {
        var found = Find(edit.Document, edit.Args, kind);
        var removed = new JsonObject { ["removed"] = found switch { Hyperlink link => link.Name, Bookmark bookmark => bookmark.Name, TextAnchor anchor => anchor.Name, _ => null } };
        switch (found)
        {
            case Hyperlink link:
                removed["kind"] = link.Kind == "crossReference" ? "crossReference" : "hyperlink";
                link.Remove();
                break;
            case Bookmark bookmark:
                removed["kind"] = "bookmark";
                bookmark.Remove();
                break;
            case TextAnchor anchor:
                removed["kind"] = "anchor";
                anchor.Remove();
                break;
        }
        return JsonText.Write(removed);
    }

    private static string Update(EditContext edit, AnchorPages pages)
    {
        var links = edit.Document.Hyperlinks;
        Hyperlink? only = null;
        if (edit.Args.OptionalString("id") is { } id)
        {
            only = links.Find(id) ?? throw ToolException.NotFound($"No cross-reference '{id}' (idml_summarize hyperlinks lists them).");
        }
        return JsonText.Write(new JsonObject { ["updated"] = links.UpdateCrossReferences(pages.Locate, only) });
    }

    // ---- arguments ----------------------------------------------------------------------------------------------

    /// <summary>The text the arguments address: runs or a paragraph of a story, narrowed or found by find.</summary>
    private static TextRange Range(IdmlDocument document, ToolArguments args)
    {
        var find = args.OptionalString("find");
        var occurrence = args.OptionalInt("occurrence") ?? 1;
        if (find is { Length: 0 })
        {
            throw ToolException.Invalid("Argument 'find' is empty.");
        }
        if (args.OptionalString("storyId") is not { } storyId)
        {
            if (find is null)
            {
                throw ToolException.Invalid("Pass the text: storyId with runIndex or paragraphIndex, and/or find.");
            }
            // Every story in turn, counting occurrences across the document.
            var seen = 0;
            foreach (var story in document.Stories)
            {
                var count = story.CountMatches(find);
                if (seen + count >= occurrence)
                {
                    return story.FindRange(find, occurrence - seen);
                }
                seen += count;
            }
            throw ToolException.NotFound(seen == 0 ? $"\"{find}\" is in no story." : $"\"{find}\" is in the document {seen} time(s); occurrence {occurrence} does not exist.");
        }
        var target = DocumentTools.RequireStory(document, storyId);
        TextRange? range = null;
        if (args.OptionalInt("runIndex") is { } run)
        {
            range = target.RunRange(run, args.OptionalInt("lastRunIndex"));
        }
        else if (args.OptionalInt("paragraphIndex") is { } paragraph)
        {
            range = target.ParagraphRange(paragraph);
        }
        return (range, find) switch
        {
            (not null, not null) => range.Find(find, occurrence),
            (not null, null) => range,
            (null, not null) => target.FindRange(find, occurrence),
            _ => throw ToolException.Invalid("Pass runIndex, paragraphIndex or find with storyId."),
        };
    }

    /// <summary>The destination the arguments name, or null when they name none.</summary>
    private static HyperlinkTarget? Target(IdmlDocument document, ToolArguments args, bool forBookmark)
    {
        var view = args.OptionalString("view") is { } name
            ? Enum.Parse<PageView>(Views.Contains(name) ? name : throw ToolException.Invalid($"view is one of {string.Join(", ", Views)}."), ignoreCase: true)
            : (PageView?)null;
        var targets = new List<HyperlinkTarget>();
        if (args.OptionalString("url") is { } url)
        {
            targets.Add(HyperlinkTarget.Url(url, args.OptionalString("destinationName")));
        }
        if (args.OptionalInt("page") is { } page)
        {
            targets.Add(HyperlinkTarget.ToPage(LayoutTools.RequirePage(document, page), view, args.OptionalString("destinationName")));
        }
        if (args.OptionalString("anchor") is { } anchor)
        {
            targets.Add(HyperlinkTarget.ToAnchor(RequireAnchor(document, anchor)));
        }
        if (forBookmark && args.OptionalString("itemId") is { } itemId)
        {
            targets.Add(HyperlinkTarget.ToItem(LayoutTools.RequireItem(document, args, itemId)));
        }
        return targets.Count switch
        {
            0 => null,
            1 => targets[0],
            _ => throw ToolException.Invalid("Pass one destination: url, page or anchor" + (forBookmark ? " (or itemId)." : ".")),
        };
    }

    private static TextAnchor RequireAnchor(IdmlDocument document, string name) =>
        document.Hyperlinks.FindAnchor(name)
            ?? throw ToolException.NotFound($"No text anchor '{name}' (anchors: {string.Join(", ", document.Hyperlinks.Anchors.Select(anchor => anchor.Name).DefaultIfEmpty("none"))}); add one with kind anchor.");

    private static Bookmark? Parent(IdmlDocument document, ToolArguments args) =>
        args.OptionalString("parent") is { Length: > 0 } parent
            ? document.Hyperlinks.FindBookmark(parent) ?? throw ToolException.NotFound($"No bookmark '{parent}' to nest under.")
            : null;

    /// <summary>The hyperlink, bookmark or anchor <c>id</c> names: of <paramref name="kind"/>, else the first kind that has it.</summary>
    private static object Find(IdmlDocument document, ToolArguments args, string? kind)
    {
        var id = args.OptionalString("id") ?? throw ToolException.Invalid("Pass id: the id or name of the hyperlink, cross-reference, bookmark or anchor (idml_summarize lists them).");
        var links = document.Hyperlinks;
        object? found = kind switch
        {
            null => (object?)links.Find(id) ?? (object?)links.FindBookmark(id) ?? links.FindAnchor(id),
            "hyperlink" or "crossReference" => links.Find(id),
            "bookmark" => links.FindBookmark(id),
            "anchor" => links.FindAnchor(id),
            _ => throw ToolException.Invalid($"Unknown kind '{kind}': hyperlink, crossReference, anchor or bookmark."),
        };
        return found ?? throw ToolException.NotFound($"No {kind ?? "hyperlink, bookmark or anchor"} '{id}' (idml_summarize with sections hyperlinks lists them).");
    }

    private static HyperlinkOptions Options(IdmlDocument document, ToolArguments args) => new()
    {
        Name = args.OptionalString("name"),
        Visible = args.OptionalBool("visible"),
        Highlight = Highlight(args),
        Width = Width(args),
        Dashed = args.OptionalBool("dashed"),
        BorderColor = args.OptionalString("borderColor"),
        CharacterStyle = args.OptionalString("characterStyle") is { } style
            ? document.Styles.FindCharacterStyle(style) ?? throw ToolException.NotFound($"No character style '{style}' (styles: {string.Join(", ", document.Styles.CharacterStyles.Select(s => s.DisplayName))}); create it with idml_define_style.")
            : null,
    };

    private static HyperlinkHighlight? Highlight(ToolArguments args) =>
        args.OptionalString("highlight") is { } value
            ? Enum.TryParse<HyperlinkHighlight>(value, ignoreCase: true, out var highlight) ? highlight : throw ToolException.Invalid("highlight is none, invert, outline or inset.")
            : null;

    private static HyperlinkWidth? Width(ToolArguments args) =>
        args.OptionalString("width") is { } value
            ? Enum.TryParse<HyperlinkWidth>(value, ignoreCase: true, out var width) ? width : throw ToolException.Invalid("width is thin, medium or thick.")
            : null;

    // ---- results ------------------------------------------------------------------------------------------------

    private static string Describe(Hyperlink link)
    {
        var result = new JsonObject { ["id"] = link.Id, ["name"] = link.Name, ["kind"] = link.Kind == "crossReference" ? "crossReference" : "hyperlink", ["source"] = link.Kind };
        if (link.Text is { } text)
        {
            result["text"] = text;
        }
        if (link.SourceItemId is { } item)
        {
            result["itemId"] = item;
        }
        if (link.Url is { } url)
        {
            result["url"] = url;
        }
        if (link.Page is { } page)
        {
            result["page"] = page.Name;
        }
        if (link.Anchor is { } anchor)
        {
            result["anchor"] = anchor.Name;
        }
        if (link.Format is { } format)
        {
            result["format"] = format.Name;
        }
        return JsonText.Write(result);
    }

    private static string Describe(Bookmark bookmark)
    {
        var result = new JsonObject { ["id"] = bookmark.Id, ["name"] = bookmark.Name, ["kind"] = "bookmark" };
        if (bookmark.Parent is { } parent)
        {
            result["parent"] = parent.Name;
        }
        if (bookmark.Page is { } page)
        {
            result["page"] = page.Name;
        }
        if (bookmark.Anchor is { } anchor)
        {
            result["anchor"] = anchor.Name;
        }
        if (bookmark.ItemId is { } item)
        {
            result["itemId"] = item;
        }
        return JsonText.Write(result);
    }

    private static string Describe(TextAnchor anchor)
    {
        var result = new JsonObject { ["name"] = anchor.Name, ["kind"] = "anchor", ["storyId"] = anchor.Story.Id };
        if (anchor.IsParagraph)
        {
            result["paragraph"] = true;
        }
        return JsonText.Write(result);
    }

    /// <summary>
    /// The pages text anchors land on, measured with the PDF export's composer and fonts (the tool's fonts arguments):
    /// what a cross-reference's page number shows. Composed only when a cross-reference needs it.
    /// </summary>
    private sealed class AnchorPages(EditContext edit) : IDisposable
    {
        private TextMeasurer? measurer;

        public Page? Locate(TextAnchor anchor) =>
            (measurer ??= new TextMeasurer(edit.Document, PdfTools.ExportOptions(edit.Args, edit.DocumentPath).Fonts)).PageOf(anchor);

        public void Dispose() => measurer?.Dispose();
    }
}
