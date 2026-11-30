using System.Xml.Linq;
using CoreIdml.Xml;

namespace CoreIdml.Dom;

/// <summary>
/// Applying conditions to text and moving hidden text in and out of <c>HiddenText</c>, in the form InDesign 20 writes
/// (doc-samples <c>11-long-conditional-text</c>, whose five stories were read element by element):
/// <list type="bullet">
/// <item>A run's conditions are <c>CharacterStyleRange@AppliedConditions</c>, a space-separated list of references in
/// the order of the <c>Condition</c> elements in designmap.xml (<c>"Condition/Online Condition/Print"</c>,
/// <c>"Condition/Editor Condition/Print"</c>). Unconditional runs have no attribute. A range is split where its
/// conditions change, and adjacent ranges with the same attributes are one range.</item>
/// <item>Text whose conditions are all hidden moves into a <c>HiddenText</c> element at its place. The element holds a
/// <c>ParagraphStyleRange</c> per paragraph range it came from (with that range's attributes) and the runs as they
/// were, conditions included. It sits in the run before it, at its end (p1: <c>" " HiddenText " and she…"</c>, the
/// runs on both sides merged because they are alike; p2, the middle of three spans; p5, at the end of the story).
/// After a paragraph break it starts the run after it instead (p3: <c>"…ends here." Br HiddenText "The last…"</c>;
/// the runs on both sides are alike there and merge, so the sample cannot tell the two places apart: which run takes
/// it when they differ is from memory).
/// Hidden text that ends with a paragraph break gets an empty last paragraph, <c>[Basic Paragraph]</c> with an empty
/// <c>[No character style]</c> run (p3); InDesign writes no such paragraph after a span (p1, p2, p5).</item>
/// <item>Text with one visible condition among hidden ones stays out of <c>HiddenText</c> (p4: Print + Online).</item>
/// </list>
/// Every change goes through the same steps: the story's hidden text is put back in place, the runs are split and
/// their conditions changed, alike neighbours are merged, and the text whose conditions are all hidden is moved into
/// <c>HiddenText</c> again. So the result depends only on the text, its conditions and their visibility: hiding a
/// condition and showing it again gives back the same XML. Adjacent hidden runs are one <c>HiddenText</c> (from
/// memory: no sample has two hidden spans side by side). The sample hides only text; tables, anchored objects, notes,
/// footnotes and tracked changes inside a hidden run move with it (from memory: InDesign hides the anchor character
/// and its object with it).
/// </summary>
internal static class ConditionalTextEditing
{
    private static readonly HashSet<string> Scopes = ["Cell", "Footnote", "Note"];

    // Elements inside a run that wrap text rather than being one character of it.
    private static readonly HashSet<string> Wrappers = ["XMLElement", "HyperlinkTextSource", "Change"];

    /// <summary>A stretch of text to change: from <c>First</c> to <c>Last</c>, both included, with character offsets in
    /// Content elements (null: the whole element).</summary>
    internal readonly record struct TextSpan(XElement First, int? StartOffset, XElement Last, int? EndOffset);

    // ---- condition references ----------------------------------------------------------------------------------

    public static List<string> References(XElement run) =>
        run.Attribute("AppliedConditions")?.Value is { Length: > 0 } applied
            ? [.. applied.Split(' ', StringSplitOptions.RemoveEmptyEntries)]
            : [];

    /// <summary>Sets the run's conditions in <paramref name="order"/> (designmap order); none removes the attribute.</summary>
    public static void SetReferences(XElement run, IEnumerable<string> references, IReadOnlyList<string> order)
    {
        var sorted = references.Distinct(StringComparer.Ordinal)
            .OrderBy(reference => order.IndexOf(reference) is var index and >= 0 ? index : int.MaxValue)
            .ThenBy(reference => reference, StringComparer.Ordinal)
            .ToList();
        run.SetAttributeValue("AppliedConditions", sorted.Count == 0 ? null : string.Join(' ', sorted));
    }

    private static int IndexOf(this IReadOnlyList<string> list, string value)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (list[i] == value)
            {
                return i;
            }
        }
        return -1;
    }

    // ---- finding the text --------------------------------------------------------------------------------------

    /// <summary>The whole content run <paramref name="runIndex"/> (<see cref="Story.ContentRuns"/>: hidden runs included).</summary>
    public static TextSpan RunSpan(Story story, int runIndex)
    {
        var contents = story.Element.Descendants("Content").ToList();
        if (runIndex < 0 || runIndex >= contents.Count)
        {
            throw new IdmlException(IdmlErrorKind.NotFound, $"Story \"{story.Id}\" has {contents.Count} content run(s); run index {runIndex} does not exist.");
        }
        return new TextSpan(contents[runIndex], null, contents[runIndex], null);
    }

    /// <summary>
    /// Body paragraph <paramref name="paragraphIndex"/> (<see cref="StoryStyling.Paragraphs"/>), with its paragraph
    /// break: InDesign's sample applies Draft to a whole paragraph as one run ending with its <c>Br</c> (p3).
    /// </summary>
    public static TextSpan ParagraphSpan(Story story, int paragraphIndex)
    {
        var paragraphs = new List<List<XElement>> { new() };
        foreach (var leaf in VisibleLeaves(story.Element))
        {
            paragraphs[^1].Add(leaf);
            if (leaf.Name.LocalName == "Br")
            {
                paragraphs.Add([]);
            }
        }
        if (paragraphIndex < 0 || paragraphIndex >= paragraphs.Count)
        {
            throw new IdmlException(IdmlErrorKind.NotFound, $"Story \"{story.Id}\" has {paragraphs.Count} paragraph(s); paragraph {paragraphIndex} does not exist.");
        }
        var paragraph = paragraphs[paragraphIndex];
        return paragraph.Count == 0
            ? throw new IdmlException(IdmlErrorKind.NotFound, $"Paragraph {paragraphIndex} of story \"{story.Id}\" is empty.")
            : new TextSpan(paragraph[0], null, paragraph[^1], null);
    }

    /// <summary>
    /// Every occurrence of <paramref name="find"/> in the text InDesign shows (as <see cref="Story.ReplaceText"/>
    /// finds it: matches may span runs, not paragraphs, table cells or special characters).
    /// </summary>
    public static List<TextSpan> TextSpans(Story story, string find, StringComparison comparison = StringComparison.Ordinal)
    {
        ArgumentException.ThrowIfNullOrEmpty(find);
        var spans = new List<TextSpan>();
        var scopes = new List<XElement> { story.Element };
        scopes.AddRange(story.Element.Descendants().Where(element => Scopes.Contains(element.Name.LocalName) && !TextVisibility.IsHidden(element)));
        foreach (var scope in scopes)
        {
            foreach (var segment in TextOps.Paragraphs(scope))
            {
                var contents = segment.Where(element => element.Name.LocalName == "Content").ToList();
                var starts = new int[contents.Count];
                var text = new System.Text.StringBuilder();
                for (var i = 0; i < contents.Count; i++)
                {
                    starts[i] = text.Length;
                    text.Append(contents[i].Value);
                }
                var joined = text.ToString();
                for (var index = joined.IndexOf(find, comparison); index >= 0; index = joined.IndexOf(find, index + find.Length, comparison))
                {
                    var end = index + find.Length;
                    var first = LastIndexAtOrBefore(starts, index, contents);
                    var last = LastIndexAtOrBefore(starts, end - 1, contents);
                    spans.Add(new TextSpan(contents[first], index - starts[first], contents[last], end - starts[last]));
                    if (end >= joined.Length)
                    {
                        break;
                    }
                }
            }
        }
        return spans;
    }

    // The content holding character `position` (skipping empty contents).
    private static int LastIndexAtOrBefore(int[] starts, int position, List<XElement> contents)
    {
        var found = 0;
        for (var i = 0; i < starts.Length; i++)
        {
            if (starts[i] <= position && contents[i].Value.Length > 0)
            {
                found = i;
            }
        }
        return found;
    }

    /// <summary>
    /// The characters of the body in reading order, hidden text left out: Content and Br elements, and anchored items
    /// (tables, frames, notes, footnotes) as one character each.
    /// </summary>
    private static IEnumerable<XElement> VisibleLeaves(XElement container)
    {
        var inRun = container.Name.LocalName == "CharacterStyleRange" || (Wrappers.Contains(container.Name.LocalName) && container.Ancestors("CharacterStyleRange").Any());
        foreach (var child in container.Elements())
        {
            var name = child.Name.LocalName;
            if (name is "Properties" or "XMLAttribute" or "XMLComment" or "XMLInstruction" || TextVisibility.IsHiddenScope(child))
            {
                continue;
            }
            if (name is "Content" or "Br")
            {
                yield return child;
            }
            else if (name is "ParagraphStyleRange" or "CharacterStyleRange" || Wrappers.Contains(name))
            {
                foreach (var leaf in VisibleLeaves(child))
                {
                    yield return leaf;
                }
            }
            else if (inRun)
            {
                yield return child;
            }
        }
    }

    // ---- editing a story ---------------------------------------------------------------------------------------

    /// <summary>
    /// Changes the runs covering <paramref name="spans"/> (resolved before any change), then moves hidden text in or
    /// out of <c>HiddenText</c> for the visibility in <paramref name="visibility"/>. Returns the number of spans.
    /// </summary>
    public static int EditSpans(Story story, List<TextSpan> spans, Action<XElement> change, IReadOnlyDictionary<string, bool> visibility) =>
        EditSpans(story, [.. spans.Select(span => (span, change))], visibility);

    /// <summary>Changes the runs covering each span with its own change, in one pass (element references stay valid).</summary>
    public static int EditSpans(Story story, List<(TextSpan Span, Action<XElement> Change)> edits, IReadOnlyDictionary<string, bool> visibility)
    {
        if (edits.Count == 0)
        {
            return 0;
        }
        // Spans covering part of a hyperlink or cross-reference source are refused before anything changes.
        foreach (var (span, _) in edits)
        {
            CheckLinkEdge(span.First, span.StartOffset is > 0, start: true, story);
            CheckLinkEdge(span.Last, span.EndOffset is { } endOffset && endOffset < span.Last.Value.Length, start: false, story);
        }
        var root = story.Element;
        StripLayoutWhitespace(root);
        ExpandHiddenText(root);
        // Split inside Content elements last span first, so the offsets of earlier spans in the same element hold.
        var ranges = new List<(XElement First, XElement Last, Action<XElement> Change)>();
        foreach (var (span, change) in Enumerable.Reverse(edits))
        {
            var last = span.Last;
            if (span.EndOffset is { } end && end < last.Value.Length)
            {
                SplitContent(last, end);
            }
            var first = span.First;
            if (span.StartOffset is { } start and > 0)
            {
                first = SplitContent(span.First, start);
                if (span.First == span.Last)
                {
                    last = first;
                }
            }
            ranges.Add((LinkEdge(first, start: true, story), LinkEdge(last, start: false, story), change));
        }
        foreach (var (first, last, _) in ranges)
        {
            SplitRunBefore(first, story);
            StoryStyling.SplitAfter(last, RunOf(last), story);
        }
        foreach (var (first, last, change) in ranges)
        {
            var scope = ScopeOf(RunOf(first));
            var runs = RunsOf(scope);
            var from = runs.IndexOf(RunOf(first));
            var to = runs.IndexOf(RunOf(last));
            for (var i = from; i <= to && i >= 0; i++)
            {
                change(runs[i]);
            }
        }
        Normalize(root);
        CollapseHiddenText(root, visibility);
        Normalize(root);
        return edits.Count;
    }

    /// <summary>
    /// Changes or deletes runs of the whole story (<paramref name="change"/> returns false to delete the run), then
    /// moves hidden text in or out of <c>HiddenText</c> for <paramref name="visibility"/>.
    /// </summary>
    public static void EditRuns(Story story, Func<XElement, bool> change, IReadOnlyDictionary<string, bool> visibility)
    {
        var root = story.Element;
        StripLayoutWhitespace(root);
        ExpandHiddenText(root);
        foreach (var run in root.Descendants("CharacterStyleRange").ToList())
        {
            if (run.Parent is null || change(run))
            {
                continue;
            }
            var parent = run.Parent;
            run.Remove();
            if (parent.Name.LocalName == "ParagraphStyleRange" && !HasContent(parent))
            {
                if (parent.ElementsBeforeSelf("ParagraphStyleRange").Any() || parent.ElementsAfterSelf("ParagraphStyleRange").Any())
                {
                    parent.Remove();
                }
                else
                {
                    // A story, cell or note always keeps a paragraph, even an empty one.
                    parent.Add(new XElement("CharacterStyleRange", new XAttribute("AppliedCharacterStyle", IdmlNames.NoCharacterStyle)));
                }
            }
        }
        Normalize(root);
        CollapseHiddenText(root, visibility);
        Normalize(root);
    }

    /// <summary>Puts the story's hidden text back and hides it again for <paramref name="visibility"/>.</summary>
    public static void Recompose(Story story, IReadOnlyDictionary<string, bool> visibility) => EditRuns(story, _ => true, visibility);

    // ---- splitting ---------------------------------------------------------------------------------------------

    /// <summary>
    /// Where a span's edge splits its run when the edge is in a hyperlink or cross-reference source
    /// (<c>HyperlinkTextSource</c>, <c>CrossReferenceSource</c>, inside the run): a span that starts (or ends) where
    /// the source does takes the whole source, so the run is split around it and the source keeps its text. A span
    /// covering only part of a source is refused (from memory: no sample has conditional text in a hyperlink;
    /// InDesign allows it, but its <c>HiddenText</c> would then sit inside the source, which this code does not write).
    /// </summary>
    private static void CheckLinkEdge(XElement edge, bool cutsInside, bool start, Story story)
    {
        if (cutsInside && edge.Ancestors().TakeWhile(ancestor => ancestor.Name.LocalName != "CharacterStyleRange")
                .FirstOrDefault(ancestor => ancestor.Name.LocalName is "HyperlinkTextSource" or "CrossReferenceSource") is { } source)
        {
            throw new IdmlException($"Story \"{story.Id}\": conditions go on a whole hyperlink or cross-reference (\"{source.Attribute("Name")?.Value}\"), not on part of its text.");
        }
        LinkEdge(edge, start, story);
    }

    private static XElement LinkEdge(XElement edge, bool start, Story story)
    {
        var run = RunOf(edge);
        var current = edge;
        while (current.Parent is { } parent && parent != run)
        {
            var siblings = parent.Elements().Where(element => element.Name != IdmlXml.Properties).ToList();
            var atEdge = start ? siblings.FirstOrDefault() == current : siblings.LastOrDefault() == current;
            if (parent.Name.LocalName is "HyperlinkTextSource" or "CrossReferenceSource")
            {
                if (!atEdge)
                {
                    throw new IdmlException($"Story \"{story.Id}\": conditions go on a whole hyperlink or cross-reference (\"{parent.Attribute("Name")?.Value}\"), not on part of its text.");
                }
                current = parent;
                continue;
            }
            if (!atEdge)
            {
                break;
            }
            current = parent;
        }
        // Back down to the edge when no source was crossed: only a source changes where the run splits.
        return current.Name.LocalName is "HyperlinkTextSource" or "CrossReferenceSource" ? current : edge;
    }

    /// <summary>Cuts a Content element at <paramref name="offset"/>; returns the new element holding the rest.</summary>
    private static XElement SplitContent(XElement content, int offset)
    {
        if (content.Nodes().Any(node => node is not XText))
        {
            throw new IdmlException($"Content \"{content.Value}\" holds special characters and cannot be split.");
        }
        var text = content.Value;
        var rest = new XElement("Content", text[offset..]);
        content.Value = text[..offset];
        content.AddAfterSelf(rest);
        return rest;
    }

    private static XElement RunOf(XElement element) =>
        element.Ancestors("CharacterStyleRange").FirstOrDefault() ?? throw new IdmlException("Text outside a character range.");

    /// <summary>Starts a new run at <paramref name="node"/>.</summary>
    private static void SplitRunBefore(XElement node, Story story)
    {
        var run = RunOf(node);
        for (var current = node; current != run; current = current.Parent!)
        {
            if (current.ElementsBeforeSelf().LastOrDefault(element => element.Name != IdmlXml.Properties && element.Name.LocalName != "XMLAttribute") is { } previous)
            {
                StoryStyling.SplitAfter(previous, run, story);
                return;
            }
        }
    }

    private static XElement ScopeOf(XElement element) =>
        element.Ancestors().First(ancestor => Scopes.Contains(ancestor.Name.LocalName) || ancestor.Name.LocalName == "Story");

    /// <summary>The runs of a scope (the story, a cell, a footnote or a note) in reading order, nested scopes left out.</summary>
    private static List<XElement> RunsOf(XElement scope) =>
        [.. scope.Descendants("CharacterStyleRange").Where(run => ScopeOf(run) == scope)];

    // ---- HiddenText --------------------------------------------------------------------------------------------

    /// <summary>Puts all hidden text of the story back at its place, as InDesign shows it once its conditions are visible.</summary>
    private static void ExpandHiddenText(XElement root)
    {
        // Checked before anything moves, so a refused story is left as it was.
        if (root.Descendants("HiddenText").FirstOrDefault(hidden => hidden.Parent?.Name.LocalName != "CharacterStyleRange") is { } misplaced)
        {
            throw new IdmlException(IdmlErrorKind.Unsupported, $"Hidden conditional text inside a {misplaced.Parent?.Name.LocalName} element (not a character range) is not supported.");
        }
        while (root.Descendants("HiddenText").FirstOrDefault() is { } hidden)
        {
            Unwrap(hidden);
        }
    }

    private static void Unwrap(XElement hidden)
    {
        var paragraphs = hidden.Elements("ParagraphStyleRange").ToList();
        // The empty paragraph InDesign adds after hidden text ending with a paragraph break (p3).
        if (paragraphs.Count > 1 && !paragraphs[^1].Elements("CharacterStyleRange").Any(HasContent))
        {
            paragraphs.RemoveAt(paragraphs.Count - 1);
        }
        foreach (var paragraph in paragraphs)
        {
            paragraph.Remove();
        }
        var run = hidden.Parent!;
        if (run.Name.LocalName != "CharacterStyleRange")
        {
            throw new IdmlException(IdmlErrorKind.Unsupported, $"Hidden conditional text inside a {run.Name.LocalName} element (not a character range) is not supported.");
        }
        var runAfter = TextOps.ShallowCopy(run);
        foreach (var node in hidden.NodesAfterSelf().ToList())
        {
            node.Remove();
            runAfter.Add(node);
        }
        hidden.Remove();
        var container = run.Parent!;
        if (container.Name.LocalName == "ParagraphStyleRange")
        {
            var paragraphAfter = TextOps.ShallowCopy(container);
            if (HasContent(runAfter))
            {
                paragraphAfter.Add(runAfter);
            }
            foreach (var node in run.NodesAfterSelf().ToList())
            {
                node.Remove();
                paragraphAfter.Add(node);
            }
            container.AddAfterSelf([.. paragraphs, .. HasContent(paragraphAfter) ? [paragraphAfter] : Array.Empty<XElement>()]);
            if (!HasContent(run))
            {
                run.Remove();
            }
            if (!HasContent(container))
            {
                container.Remove();
            }
            return;
        }
        // From memory: no sample has hidden text in a run inside an XML tag; its runs go in its place, without their
        // paragraph ranges.
        var runs = paragraphs.SelectMany(paragraph => paragraph.Elements("CharacterStyleRange")).ToList();
        foreach (var inner in runs)
        {
            inner.Remove();
        }
        run.AddAfterSelf([.. runs, .. HasContent(runAfter) ? [runAfter] : Array.Empty<XElement>()]);
        if (!HasContent(run))
        {
            run.Remove();
        }
    }

    private static bool HasContent(XElement element) => element.Elements().Any(child => child.Name != IdmlXml.Properties);

    /// <summary>Moves the text whose conditions are all hidden into <c>HiddenText</c> elements, scope by scope.</summary>
    private static void CollapseHiddenText(XElement root, IReadOnlyDictionary<string, bool> visibility)
    {
        bool Hidden(XElement run) => References(run) is { Count: > 0 } references
            && references.All(reference => visibility.TryGetValue(reference, out var visible) && !visible);
        var scopes = new List<XElement> { root };
        scopes.AddRange(root.Descendants().Where(element => Scopes.Contains(element.Name.LocalName)));
        foreach (var scope in scopes)
        {
            var runs = RunsOf(scope);
            for (var i = 0; i < runs.Count; i++)
            {
                if (!Hidden(runs[i]))
                {
                    continue;
                }
                var start = i;
                while (i + 1 < runs.Count && Hidden(runs[i + 1]) && Adjacent(runs[i], runs[i + 1]))
                {
                    i++;
                }
                var before = start > 0 && Adjacent(runs[start - 1], runs[start]) ? runs[start - 1] : null;
                var after = i + 1 < runs.Count && Adjacent(runs[i], runs[i + 1]) ? runs[i + 1] : null;
                Hide(runs.GetRange(start, i - start + 1), before, after);
            }
        }
    }

    /// <summary>The second run follows the first with nothing in between: next in the same range, or first in the next paragraph range.</summary>
    private static bool Adjacent(XElement first, XElement second)
    {
        var next = first.ElementsAfterSelf().FirstOrDefault();
        if (next == second)
        {
            return true;
        }
        return next is null
            && first.Parent is { Name.LocalName: "ParagraphStyleRange" } firstRange
            && second.Parent is { Name.LocalName: "ParagraphStyleRange" } secondRange
            && second.ElementsBeforeSelf().All(element => element.Name == IdmlXml.Properties)
            && firstRange.ElementsAfterSelf().FirstOrDefault() == secondRange;
    }

    private static void Hide(List<XElement> group, XElement? before, XElement? after)
    {
        var hidden = new XElement("HiddenText");
        var copies = new Dictionary<XElement, XElement>();
        foreach (var run in group)
        {
            var parent = run.Parent!;
            if (!copies.ContainsKey(parent))
            {
                var range = parent.Name.LocalName == "ParagraphStyleRange" ? parent : parent.Ancestors("ParagraphStyleRange").First();
                var copy = TextOps.ShallowCopy(range);
                copies[parent] = copy;
                hidden.Add(copy);
            }
        }
        if (EndsParagraph(group[^1]))
        {
            hidden.Add(new XElement("ParagraphStyleRange", new XAttribute("AppliedParagraphStyle", IdmlNames.BasicParagraphStyle),
                new XElement("CharacterStyleRange", new XAttribute("AppliedCharacterStyle", IdmlNames.NoCharacterStyle))));
        }

        // Where InDesign anchors it: at the end of the run before (p1, p2, p5), or after a paragraph break at the start
        // of the run after (p3, where both runs are alike and merge: from memory when they are not).
        if (before is not null && (!EndsParagraph(before) || after is null))
        {
            before.Add(hidden);
        }
        else if (after is not null)
        {
            if (after.Elements().FirstOrDefault(element => element.Name != IdmlXml.Properties) is { } firstChild)
            {
                firstChild.AddBeforeSelf(hidden);
            }
            else
            {
                after.Add(hidden);
            }
        }
        else
        {
            // From memory: hidden text with no run around it (a story that is all hidden). Its anchor gets the first
            // hidden run's formatting, without conditions.
            var anchor = TextOps.ShallowCopy(group[0]);
            anchor.SetAttributeValue("AppliedConditions", null);
            anchor.Add(hidden);
            group[0].AddBeforeSelf(anchor);
        }

        foreach (var run in group)
        {
            var parent = run.Parent!;
            run.Remove();
            copies[parent].Add(run);
            if (parent.Name.LocalName == "ParagraphStyleRange" && !HasContent(parent))
            {
                parent.Remove();
            }
        }
    }

    /// <summary>The run's last character is a paragraph break.</summary>
    private static bool EndsParagraph(XElement run)
    {
        var last = run.Elements().LastOrDefault(element => element.Name != IdmlXml.Properties);
        while (last is not null && Wrappers.Contains(last.Name.LocalName))
        {
            last = last.Elements().LastOrDefault(element => element.Name != IdmlXml.Properties && element.Name.LocalName != "XMLAttribute");
        }
        return last?.Name.LocalName == "Br";
    }

    // ---- tidying -----------------------------------------------------------------------------------------------

    /// <summary>
    /// Removes the indentation between elements (text that is only white space, outside Content), so moved elements
    /// are written with InDesign's indentation when the part is saved.
    /// </summary>
    private static void StripLayoutWhitespace(XElement root)
    {
        foreach (var text in root.DescendantNodes().OfType<XText>()
            .Where(text => text.Parent is { } parent && parent.Name.LocalName != "Content" && parent.HasElements && string.IsNullOrWhiteSpace(text.Value))
            .ToList())
        {
            text.Remove();
        }
    }

    /// <summary>
    /// Merges adjacent paragraph ranges, then character ranges, with the same attributes and properties, and adjacent
    /// plain-text Content elements, as InDesign writes ranges (never two alike side by side).
    /// </summary>
    private static void Normalize(XElement root)
    {
        foreach (var parent in root.DescendantsAndSelf().ToList())
        {
            if (parent != root && parent.Parent is null)
            {
                continue;
            }
            MergeAlike(parent, "ParagraphStyleRange");
            MergeAlike(parent, "CharacterStyleRange");
            MergeContents(parent);
        }
    }

    private static void MergeAlike(XElement parent, string name)
    {
        XElement? previous = null;
        foreach (var child in parent.Elements().ToList())
        {
            if (previous is not null && child.Name.LocalName == name && previous.Name.LocalName == name && SameFormatting(previous, child))
            {
                foreach (var node in child.Nodes().Where(node => node is not XElement { Name.LocalName: "Properties" }).ToList())
                {
                    node.Remove();
                    previous.Add(node);
                }
                child.Remove();
                continue;
            }
            previous = child;
        }
    }

    private static void MergeContents(XElement parent)
    {
        XElement? previous = null;
        foreach (var child in parent.Elements().ToList())
        {
            if (child.Name.LocalName == "Content" && child.Nodes().All(node => node is XText))
            {
                if (previous is not null)
                {
                    previous.Value += child.Value;
                    child.Remove();
                    continue;
                }
                previous = child;
                continue;
            }
            previous = null;
        }
    }

    private static bool SameFormatting(XElement first, XElement second)
    {
        var a = first.Attributes().Select(attribute => (attribute.Name.LocalName, attribute.Value)).Order().ToList();
        var b = second.Attributes().Select(attribute => (attribute.Name.LocalName, attribute.Value)).Order().ToList();
        if (!a.SequenceEqual(b))
        {
            return false;
        }
        var firstProperties = first.Element(IdmlXml.Properties);
        var secondProperties = second.Element(IdmlXml.Properties);
        return firstProperties is null ? secondProperties is null : secondProperties is not null && XNode.DeepEquals(firstProperties, secondProperties);
    }
}
