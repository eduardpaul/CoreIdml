using System.Xml.Linq;
using CoreIdml.Xml;

namespace CoreIdml.Dom;

/// <summary>A place in a story's text: a <c>Content</c> element and a character offset in its text.</summary>
internal readonly record struct TextPoint(XElement Content, int Offset);

/// <summary>
/// A stretch of a story's text inside one paragraph, addressed the way the text tools address text: content-run indices
/// (<see cref="Story.ContentRuns"/>, from <c>idml_get_story</c>), a paragraph index (<see cref="StoryStyling.Paragraphs"/>),
/// or text found in the story (as <c>idml_replace_text</c> finds it: a match may span runs, never a paragraph break).
/// Resolve it and use it right away: editing the story moves the text it points at.
/// </summary>
public sealed class TextRange
{
    internal TextRange(Story story, TextPoint start, TextPoint end, string text)
    {
        Story = story;
        Start = start;
        End = end;
        Text = text;
    }

    public Story Story { get; }

    /// <summary>The range's text.</summary>
    public string Text { get; }

    internal TextPoint Start { get; }

    internal TextPoint End { get; }

    /// <summary>
    /// The <paramref name="occurrence"/>-th (1-based) match of <paramref name="find"/> inside this range: narrows a run or
    /// paragraph to the words that matter.
    /// </summary>
    public TextRange Find(string find, int occurrence = 1, StringComparison comparison = StringComparison.Ordinal) =>
        TextRanges.FindIn(Story, TextRanges.SegmentOf(Story, Start.Content), find, occurrence, comparison, this);
}

/// <summary>
/// Finding text ranges in a story, and the XML surgery on them that hyperlinks and cross-references need: splitting a
/// <c>Content</c> at a character, wrapping a range in an element (splitting <c>CharacterStyleRange</c>s when the range
/// crosses them) and unwrapping it again, merging the pieces back.
/// </summary>
public static class TextRanges
{
    private static readonly HashSet<string> Scopes = ["Cell", "Footnote", "Note", "Story"];

    /// <summary>Content runs <paramref name="firstRun"/> to <paramref name="lastRun"/> (inclusive; default the first alone), in one paragraph.</summary>
    public static TextRange RunRange(this Story story, int firstRun, int? lastRun = null)
    {
        ArgumentNullException.ThrowIfNull(story);
        var contents = story.Element.Descendants("Content").ToList();
        var last = lastRun ?? firstRun;
        if (firstRun < 0 || firstRun >= contents.Count || last < firstRun || last >= contents.Count)
        {
            throw new IdmlException(IdmlErrorKind.NotFound, $"Story \"{story.Id}\" has {contents.Count} content run(s); runs {firstRun} to {last} do not exist.");
        }
        var segment = SegmentOf(story, contents[firstRun]);
        if (!segment.Contains(contents[last]))
        {
            throw new IdmlException($"Runs {firstRun} to {last} of story \"{story.Id}\" are not in one paragraph; link text within a paragraph.");
        }
        if (contents.Skip(firstRun).Take(last - firstRun + 1).Any(TextVisibility.IsHidden))
        {
            throw new IdmlException($"Runs {firstRun} to {last} of story \"{story.Id}\" include hidden text (deleted or hidden by its conditions).");
        }
        var start = segment.IndexOf(contents[firstRun]);
        var end = segment.IndexOf(contents[last]);
        var text = string.Concat(segment.Skip(start).Take(end - start + 1).Select(content => content.Value));
        return new TextRange(story, new TextPoint(contents[firstRun], 0), new TextPoint(contents[last], contents[last].Value.Length), text);
    }

    /// <summary>The text from the start of <paramref name="first"/> to the end of <paramref name="last"/>, two <c>Content</c>s of one paragraph.</summary>
    internal static TextRange ContentRange(Story story, XElement first, XElement last)
    {
        var segment = SegmentOf(story, first);
        var from = segment.IndexOf(first);
        var to = segment.IndexOf(last);
        var text = from >= 0 && to >= from ? string.Concat(segment.Skip(from).Take(to - from + 1).Select(content => content.Value)) : first.Value;
        return new TextRange(story, new TextPoint(first, 0), new TextPoint(last, last.Value.Length), text);
    }

    /// <summary>The text of body paragraph <paramref name="paragraphIndex"/> (see <see cref="StoryStyling.Paragraphs"/>), without its break.</summary>
    public static TextRange ParagraphRange(this Story story, int paragraphIndex)
    {
        ArgumentNullException.ThrowIfNull(story);
        var paragraphs = story.Paragraphs();
        if (paragraphIndex < 0 || paragraphIndex >= paragraphs.Count)
        {
            throw new IdmlException(IdmlErrorKind.NotFound, $"Story \"{story.Id}\" has {paragraphs.Count} paragraph(s); paragraph {paragraphIndex} does not exist.");
        }
        var paragraph = paragraphs[paragraphIndex];
        if (paragraph.FirstRun < 0)
        {
            throw new IdmlException($"Paragraph {paragraphIndex} of story \"{story.Id}\" holds no text.");
        }
        var contents = story.Element.Descendants("Content").ToList();
        var first = contents[paragraph.FirstRun];
        var last = contents[paragraph.LastRun];
        return new TextRange(story, new TextPoint(first, 0), new TextPoint(last, last.Value.Length), paragraph.Text);
    }

    /// <summary>
    /// The <paramref name="occurrence"/>-th (1-based) match of <paramref name="find"/> in the story, in reading order
    /// (tables, footnotes and notes included; hidden text skipped). Matches may span runs, not paragraphs.
    /// </summary>
    public static TextRange FindRange(this Story story, string find, int occurrence = 1, StringComparison comparison = StringComparison.Ordinal)
    {
        ArgumentNullException.ThrowIfNull(story);
        return FindIn(story, null, find, occurrence, comparison, null);
    }

    /// <summary>How many times <paramref name="find"/> is in the story's text (as <see cref="FindRange"/> finds it).</summary>
    public static int CountMatches(this Story story, string find, StringComparison comparison = StringComparison.Ordinal)
    {
        ArgumentNullException.ThrowIfNull(story);
        ArgumentException.ThrowIfNullOrEmpty(find);
        return Matches(story, null, find, comparison, null).Count();
    }

    internal static TextRange FindIn(Story story, List<XElement>? onlySegment, string find, int occurrence, StringComparison comparison, TextRange? within)
    {
        ArgumentException.ThrowIfNullOrEmpty(find);
        if (occurrence < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(occurrence), occurrence, "Occurrences count from 1.");
        }
        var seen = 0;
        foreach (var match in Matches(story, onlySegment, find, comparison, within))
        {
            if (++seen == occurrence)
            {
                return match;
            }
        }
        var where = within is null ? $"story \"{story.Id}\"" : $"\"{within.Text}\"";
        throw new IdmlException(IdmlErrorKind.NotFound, seen == 0
            ? $"\"{find}\" is not in {where}."
            : $"\"{find}\" is in {where} {seen} time(s); occurrence {occurrence} does not exist.");
    }

    private static IEnumerable<TextRange> Matches(Story story, List<XElement>? onlySegment, string find, StringComparison comparison, TextRange? within)
    {
        foreach (var segment in onlySegment is null ? Segments(story.Element) : [onlySegment])
        {
            // Text with special characters (page numbers, ...) is not searched, as idml_replace_text does.
            foreach (var piece in SplitAtSpecials(segment))
            {
                var starts = new int[piece.Count + 1];
                for (var i = 0; i < piece.Count; i++)
                {
                    starts[i + 1] = starts[i] + piece[i].Value.Length;
                }
                var joined = string.Concat(piece.Select(content => content.Value));
                int from = 0, to = joined.Length;
                if (within is not null)
                {
                    if (piece.IndexOf(within.Start.Content) is var a and >= 0 && piece.IndexOf(within.End.Content) is var b and >= 0)
                    {
                        (from, to) = (starts[a] + within.Start.Offset, starts[b] + within.End.Offset);
                    }
                    else
                    {
                        continue;
                    }
                }
                for (var index = joined.IndexOf(find, from, comparison); index >= 0 && index + find.Length <= to; index = joined.IndexOf(find, index + find.Length, comparison))
                {
                    var end = index + find.Length;
                    // The content holding the first character, and the one holding the last (empty contents skipped).
                    var first = 0;
                    while (starts[first + 1] <= index)
                    {
                        first++;
                    }
                    var last = first;
                    while (starts[last + 1] < end)
                    {
                        last++;
                    }
                    yield return new TextRange(story, new TextPoint(piece[first], index - starts[first]), new TextPoint(piece[last], end - starts[last]), joined[index..end]);
                }
            }
        }
    }

    /// <summary>
    /// The story's text as paragraphs of visible <c>Content</c> elements: a paragraph break, or a change of scope (table
    /// cell, footnote, note), ends one.
    /// </summary>
    internal static List<List<XElement>> Segments(XElement story)
    {
        var segments = new List<List<XElement>>();
        var current = new List<XElement>();
        XElement? scope = null;
        foreach (var element in story.Descendants())
        {
            var name = element.Name.LocalName;
            if (name is not ("Content" or "Br") || TextVisibility.IsHidden(element))
            {
                continue;
            }
            var elementScope = element.Ancestors().First(ancestor => Scopes.Contains(ancestor.Name.LocalName));
            if (name == "Br" || elementScope != scope)
            {
                if (current.Count > 0)
                {
                    segments.Add(current);
                }
                current = [];
                scope = elementScope;
            }
            if (name == "Content")
            {
                current.Add(element);
            }
        }
        if (current.Count > 0)
        {
            segments.Add(current);
        }
        return segments;
    }

    /// <summary>The paragraph (see <see cref="Segments"/>) holding <paramref name="content"/>, hidden text included.</summary>
    internal static List<XElement> SegmentOf(Story story, XElement content)
    {
        var segments = new List<List<XElement>>();
        var current = new List<XElement>();
        XElement? scope = null;
        foreach (var element in story.Element.Descendants())
        {
            var name = element.Name.LocalName;
            if (name is not ("Content" or "Br"))
            {
                continue;
            }
            var elementScope = element.Ancestors().First(ancestor => Scopes.Contains(ancestor.Name.LocalName));
            // A hidden paragraph break does not end the paragraph InDesign shows.
            if ((name == "Br" && !TextVisibility.IsHidden(element)) || elementScope != scope)
            {
                if (current.Contains(content))
                {
                    return current;
                }
                current = [];
                scope = elementScope;
            }
            if (name == "Content")
            {
                current.Add(element);
            }
        }
        return current.Contains(content) ? current : [content];
    }

    private static IEnumerable<List<XElement>> SplitAtSpecials(List<XElement> segment)
    {
        var piece = new List<XElement>();
        foreach (var content in segment)
        {
            if (content.Nodes().OfType<XProcessingInstruction>().Any())
            {
                if (piece.Count > 0)
                {
                    yield return piece;
                }
                piece = [];
                continue;
            }
            piece.Add(content);
        }
        if (piece.Count > 0)
        {
            yield return piece;
        }
    }

    // ---- XML surgery ---------------------------------------------------------------------------------------

    /// <summary>
    /// Splits the <c>Content</c> at <paramref name="point"/> into two siblings when the point falls inside it. Returns
    /// the element the point is just after (null at the start of the content) and the one it is just before (null at its end).
    /// </summary>
    internal static (XElement? Before, XElement? After) Split(TextPoint point)
    {
        var content = point.Content;
        var text = content.Value;
        if (point.Offset <= 0)
        {
            return (null, content);
        }
        if (point.Offset >= text.Length)
        {
            return (content, null);
        }
        if (content.Nodes().OfType<XProcessingInstruction>().Any())
        {
            throw new IdmlException("The text range starts or ends inside a special character (such as a page number).");
        }
        var rest = new XElement(content.Name, content.Attributes(), text[point.Offset..]);
        content.Value = text[..point.Offset];
        content.AddAfterSelf(rest);
        return (content, rest);
    }

    /// <summary>
    /// Wraps the text from <paramref name="first"/> to <paramref name="last"/> (from <see cref="Isolate"/>) in
    /// <paramref name="wrapper"/>. Inside one <c>CharacterStyleRange</c> the wrapper goes around the <c>Content</c>, as
    /// InDesign writes a <c>HyperlinkTextSource</c> (11-long-links-bookmarks, Story_u10e). Text crossing formatting
    /// changes splits the ranges at its ends and the wrapper holds whole <c>CharacterStyleRange</c>s (from memory: no
    /// sample has a link over two formats).
    /// </summary>
    internal static void WrapContents(XElement first, XElement last, XElement wrapper, Story story)
    {
        if (first.Parent == last.Parent)
        {
            WrapSiblings(first, last, wrapper);
            return;
        }
        var common = first.Ancestors().First(ancestor => last.Ancestors().Contains(ancestor));
        if (common.Name.LocalName is not ("ParagraphStyleRange" or "CharacterStyleRange" or "XMLElement"))
        {
            throw new IdmlException($"Story \"{story.Id}\": the text range crosses paragraphs; link text within one paragraph.");
        }
        WrapSiblings(LiftStart(first, common, story), LiftEnd(last, common, story), wrapper);
    }

    /// <summary>
    /// Splits <c>CharacterStyleRange</c>s so that the text from <paramref name="first"/> to <paramref name="last"/> has
    /// runs of its own, and returns them (to apply a character style to that text alone).
    /// </summary>
    internal static IReadOnlyList<XElement> IsolateRuns(XElement first, XElement last, Story story)
    {
        var firstRun = first.Ancestors("CharacterStyleRange").FirstOrDefault();
        var lastRun = last.Ancestors("CharacterStyleRange").FirstOrDefault();
        if (firstRun is null || lastRun is null || firstRun.Parent != lastRun.Parent)
        {
            throw new IdmlException($"Story \"{story.Id}\": the text range crosses a tag or a paragraph; style it in InDesign.");
        }
        var start = LiftStart(first, firstRun.Parent!, story);
        var end = LiftEnd(last, lastRun.Parent!, story);
        var runs = new List<XElement>();
        for (XNode? node = start; node is not null; node = node.NextNode)
        {
            if (node is XElement { Name.LocalName: "CharacterStyleRange" } run)
            {
                runs.Add(run);
            }
            if (node == end)
            {
                break;
            }
        }
        return runs;
    }

    /// <summary>Splits at both ends of the range; returns its first and last <c>Content</c>.</summary>
    internal static (XElement First, XElement Last) Isolate(TextRange range)
    {
        if (range.Text.Length == 0)
        {
            throw new IdmlException("The text range is empty.");
        }
        // The end first: splitting it leaves the start's element and offset as they were.
        var sameContent = range.Start.Content == range.End.Content;
        var (endBefore, _) = Split(range.End);
        var last = endBefore ?? range.End.Content;
        var (_, startAfter) = Split(range.Start);
        // A start at the very end of a content is the start of the next one.
        var first = startAfter ?? range.Story.Element.Descendants("Content").SkipWhile(content => content != range.Start.Content).Skip(1).First();
        if (sameContent && range.Start.Offset > 0)
        {
            // The start split cut the end's piece in two: the range ends at the piece after the start.
            last = first;
        }
        return (first, last);
    }

    /// <summary>
    /// Puts <paramref name="text"/> in the story as its own <c>Content</c>: instead of the range's text, or where it
    /// starts or ends. Returns the new content.
    /// </summary>
    internal static XElement Insert(TextRange range, string text, CrossReferencePlacement placement)
    {
        var content = new XElement("Content", IdmlXml.SanitizeText(text));
        if (placement == CrossReferencePlacement.Replace)
        {
            var (first, last) = Isolate(range);
            var segment = SegmentOf(range.Story, first);
            var from = segment.IndexOf(first);
            var to = segment.IndexOf(last);
            first.AddBeforeSelf(content);
            // Hidden text (deleted, or hidden by its conditions) in between stays where it is.
            foreach (var old in segment.Skip(from).Take(to - from + 1).Where(old => !TextVisibility.IsHidden(old)))
            {
                var parent = old.Parent;
                old.Remove();
                // A run left with nothing but its properties goes too.
                if (parent is { Name.LocalName: "CharacterStyleRange" } && !parent.Nodes().Any(node => node is XElement { Name.LocalName: not "Properties" } || node is XText { Value: var value } && !string.IsNullOrWhiteSpace(value)))
                {
                    parent.Remove();
                }
            }
            return content;
        }
        var (before, after) = Split(placement == CrossReferencePlacement.Before ? range.Start : range.End);
        if (before is not null)
        {
            before.AddAfterSelf(content);
        }
        else
        {
            after!.AddBeforeSelf(content);
        }
        return content;
    }

    /// <summary>
    /// Puts an empty marker (a text anchor) before the character at <paramref name="point"/>, in front of the markers
    /// already there: InDesign wrote the sample's later <c>ParagraphDestination</c> (key 6) before its
    /// <c>HyperlinkTextDestination</c> (key 5) at the same place.
    /// </summary>
    internal static void InsertMarker(TextPoint point, XElement marker)
    {
        var (before, after) = Split(point);
        if (after is null)
        {
            before!.AddAfterSelf(marker);
            return;
        }
        var target = after;
        while (PreviousElement(target) is { Name.LocalName: "HyperlinkTextDestination" or "ParagraphDestination" } previous)
        {
            target = previous;
        }
        target.AddBeforeSelf(marker);
    }

    private static void WrapSiblings(XElement first, XElement last, XElement wrapper)
    {
        var nodes = new List<XNode>();
        for (XNode? node = first; node is not null; node = node.NextNode)
        {
            nodes.Add(node);
            if (node == last)
            {
                break;
            }
        }
        first.AddBeforeSelf(wrapper);
        foreach (var node in nodes)
        {
            node.Remove();
        }
        wrapper.Add(nodes);
    }

    /// <summary>
    /// Splits every element between <paramref name="node"/> and <paramref name="top"/> so that the branch holding the
    /// node starts with it; returns that branch's child of <paramref name="top"/>.
    /// </summary>
    private static XElement LiftStart(XElement node, XElement top, Story story)
    {
        var current = node;
        while (current.Parent != top)
        {
            var level = current.Parent!;
            CheckSplittable(level, story);
            var before = current.NodesBeforeSelf().Where(child => child is not XElement { Name.LocalName: "Properties" }).ToList();
            if (before.Any(Meaningful))
            {
                var copy = TextOps.ShallowCopy(level);
                foreach (var child in before)
                {
                    child.Remove();
                }
                copy.Add(before);
                level.AddBeforeSelf(copy);
            }
            current = level;
        }
        return current;
    }

    /// <summary>As <see cref="LiftStart"/>, for the end: the branch holding the node ends with it.</summary>
    private static XElement LiftEnd(XElement node, XElement top, Story story)
    {
        var current = node;
        while (current.Parent != top)
        {
            var level = current.Parent!;
            CheckSplittable(level, story);
            var after = current.NodesAfterSelf().ToList();
            if (after.Any(Meaningful))
            {
                var copy = TextOps.ShallowCopy(level);
                foreach (var child in after)
                {
                    child.Remove();
                }
                copy.Add(after);
                level.AddAfterSelf(copy);
            }
            current = level;
        }
        return current;
    }

    private static bool Meaningful(XNode node) => node is XElement || (node is XText text && !string.IsNullOrWhiteSpace(text.Value));

    private static void CheckSplittable(XElement level, Story story)
    {
        if (level.Attribute("Self") is { } self)
        {
            throw new IdmlException($"Story \"{story.Id}\": the text range crosses a {level.Name.LocalName} ({self.Value}), such as an XML tag or hyperlink.");
        }
    }

    /// <summary>
    /// Replaces <paramref name="wrapper"/> with what it holds, merging the pieces at its edges back with their neighbours
    /// (the <c>Content</c> split around it, or <c>CharacterStyleRange</c>s split to wrap it), so that wrapping and
    /// unwrapping gives the story back as it was.
    /// </summary>
    internal static void Unwrap(XElement wrapper)
    {
        var children = wrapper.Nodes().ToList();
        var previous = PreviousElement(wrapper);
        var next = NextElement(wrapper);
        if (children.Count == 0)
        {
            wrapper.Remove();
            Merge(previous, next);
            return;
        }
        foreach (var child in children)
        {
            child.Remove();
        }
        wrapper.ReplaceWith(children);
        var firstElement = children.OfType<XElement>().FirstOrDefault();
        var lastElement = children.OfType<XElement>().LastOrDefault();
        Merge(lastElement, next);
        Merge(previous, firstElement);
    }

    /// <summary>Removes an empty marker element (a text anchor) and merges the text on either side of it.</summary>
    internal static void RemoveMarker(XElement marker)
    {
        var previous = PreviousElement(marker);
        var next = NextElement(marker);
        marker.Remove();
        Merge(previous, next);
    }

    private static XElement? PreviousElement(XElement element) =>
        element.NodesBeforeSelf().Reverse().FirstOrDefault(node => node is XElement || !IsBlank(node)) as XElement;

    private static XElement? NextElement(XElement element) =>
        element.NodesAfterSelf().FirstOrDefault(node => node is XElement || !IsBlank(node)) as XElement;

    private static bool IsBlank(XNode node) => node is XText text && string.IsNullOrWhiteSpace(text.Value);

    /// <summary>Merges two adjacent siblings when they are plain text, or runs formatted alike (then their facing children too).</summary>
    private static void Merge(XElement? left, XElement? right)
    {
        if (left is null || right is null || left.Parent != right.Parent || left.Name != right.Name)
        {
            return;
        }
        if (left.Name.LocalName == "Content")
        {
            if (left.Nodes().Any(node => node is not XText) || right.Nodes().Any(node => node is not XText))
            {
                return;
            }
            left.Value += right.Value;
            right.Remove();
            return;
        }
        if (left.Name.LocalName != "CharacterStyleRange" || !SameFormat(left, right))
        {
            return;
        }
        var lastOfLeft = left.Elements().LastOrDefault(element => element.Name != IdmlXml.Properties);
        var moved = right.Nodes().Where(node => node is not XElement { Name.LocalName: "Properties" }).ToList();
        foreach (var node in moved)
        {
            node.Remove();
        }
        left.Add(moved);
        right.Remove();
        Merge(lastOfLeft, moved.OfType<XElement>().FirstOrDefault());
    }

    private static bool SameFormat(XElement left, XElement right)
    {
        static string Attributes(XElement element) =>
            string.Join('\u0001', element.Attributes().Select(attribute => attribute.Name + "=" + attribute.Value).Order(StringComparer.Ordinal));
        static string Properties(XElement element) =>
            element.Element(IdmlXml.Properties)?.ToString(SaveOptions.DisableFormatting) ?? string.Empty;
        return Attributes(left) == Attributes(right) && Properties(left) == Properties(right);
    }
}
