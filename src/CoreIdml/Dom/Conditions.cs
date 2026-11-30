using System.Xml.Linq;
using CoreIdml.Xml;

namespace CoreIdml.Dom;

/// <summary>How InDesign marks conditional text on screen (never in print or PDF): <c>Condition@IndicatorMethod</c>.</summary>
public enum ConditionIndicator
{
    /// <summary><c>UseHighlight</c>: a coloured band behind the text.</summary>
    Highlight,

    /// <summary><c>UseUnderline</c>: a coloured underline, solid, wavy or dashed (<see cref="ConditionUnderline"/>).</summary>
    Underline,
}

/// <summary>The underline of <see cref="ConditionIndicator.Underline"/>: <c>Condition@UnderlineIndicatorAppearance</c>.</summary>
public enum ConditionUnderline
{
    /// <summary><c>Solid</c>.</summary>
    Solid,

    /// <summary><c>Wavy</c>, InDesign's default (every condition of 11-long-conditional-text).</summary>
    Wavy,

    /// <summary><c>Dashed</c>.</summary>
    Dashed,
}

/// <summary>What to set when defining or editing a condition; null keeps the current value (or InDesign's default).</summary>
public sealed record ConditionOptions
{
    /// <summary>Shown (true) or hidden. Hiding moves the text whose conditions are all hidden into <c>HiddenText</c>.</summary>
    public bool? Visible { get; init; }

    /// <summary>Highlight or underline. Default underline (from memory: InDesign's New Condition dialog).</summary>
    public ConditionIndicator? Indicator { get; init; }

    /// <summary>
    /// One of InDesign's UI colours (<see cref="ConditionCatalog.IndicatorColors"/>, such as <c>LightBlue</c>, <c>Red</c>,
    /// <c>Gray</c>). Default the first one no other condition uses (from memory).
    /// </summary>
    public string? IndicatorColor { get; init; }

    /// <summary>The underline's look; default wavy.</summary>
    public ConditionUnderline? Underline { get; init; }
}

/// <summary>A condition of conditional text: a <c>Condition</c> element in designmap.xml.</summary>
public sealed class Condition : IdmlNode
{
    internal Condition(IdmlDocument document, XElement element)
        : base(document, element)
    {
    }

    /// <summary>The name shown in InDesign's Conditional Text panel.</summary>
    public string Name => GetAttribute("Name") ?? string.Empty;

    /// <summary>The reference runs list in <c>AppliedConditions</c> (<c>Condition/Print</c>).</summary>
    public string Reference => GetAttribute("Self") ?? $"Condition/{Name}";

    /// <summary>Text with this condition is shown (unless all its other conditions are hidden too).</summary>
    public bool Visible => GetAttribute("Visible") != "false";

    /// <summary>How InDesign marks the text on screen.</summary>
    public ConditionIndicator Indicator => GetAttribute("IndicatorMethod") == "UseUnderline" ? ConditionIndicator.Underline : ConditionIndicator.Highlight;

    /// <summary>The indicator's UI colour (<c>Properties/IndicatorColor</c>), or null when it is a custom RGB colour.</summary>
    public string? IndicatorColor => Element.Element(IdmlXml.Properties)?.Element("IndicatorColor") is { } color && color.Attribute("type")?.Value == "enumeration" ? color.Value : null;

    /// <summary>The underline's look.</summary>
    public ConditionUnderline Underline => GetAttribute("UnderlineIndicatorAppearance") switch
    {
        "Solid" => ConditionUnderline.Solid,
        "Dashed" => ConditionUnderline.Dashed,
        _ => ConditionUnderline.Wavy,
    };
}

/// <summary>A condition set: a saved visibility for every condition (<c>ConditionSet</c> in designmap.xml).</summary>
public sealed class ConditionSet : IdmlNode
{
    internal ConditionSet(IdmlDocument document, XElement element)
        : base(document, element)
    {
    }

    /// <summary>The set's name.</summary>
    public string Name => GetAttribute("Name") ?? string.Empty;

    /// <summary>The reference <c>ConditionalTextPreference@ActiveConditionSet</c> holds when the set is active.</summary>
    public string Reference => GetAttribute("Self") ?? $"ConditionSet/{Name}";

    /// <summary>The visibility the set gives each condition, by condition name (conditions it does not list are left as they are).</summary>
    public IReadOnlyDictionary<string, bool> Visibility
    {
        get
        {
            var names = Document.Conditions.All.ToDictionary(condition => condition.Reference, condition => condition.Name, StringComparer.Ordinal);
            var visibility = new Dictionary<string, bool>(StringComparer.Ordinal);
            foreach (var pair in Element.Descendants("VisibilityPair"))
            {
                var reference = pair.Attribute("Condition")?.Value ?? string.Empty;
                visibility[names.GetValueOrDefault(reference) ?? reference] = pair.Attribute("Visibility")?.Value == "true";
            }
            return visibility;
        }
    }
}

/// <summary>
/// The document's conditions and condition sets, and the operations that change them, as InDesign 20 writes them
/// (doc-samples <c>11-long-conditional-text</c>):
/// <code>
/// &lt;Condition Self="Condition/Draft" Name="Draft" IndicatorMethod="UseUnderline" UnderlineIndicatorAppearance="Wavy" Visible="false"&gt;
///   &lt;Properties&gt;&lt;IndicatorColor type="enumeration"&gt;Gray&lt;/IndicatorColor&gt;&lt;/Properties&gt;
/// &lt;/Condition&gt;
/// &lt;ConditionSet Self="ConditionSet/Print Set" Name="Print Set"&gt;
///   &lt;Properties&gt;&lt;SetConditions&gt;&lt;VisibilityPair Condition="Condition/Draft" Visibility="false" /&gt;…&lt;/SetConditions&gt;&lt;/Properties&gt;
/// &lt;/ConditionSet&gt;
/// &lt;ConditionalTextPreference ShowConditionIndicators="ShowIndicators" ActiveConditionSet="n" /&gt;
/// </code>
/// Conditions come after the named grids and before the sets, which come before the preferences; the sample lists
/// both in alphabetical order, and so do the pairs of a set (one per condition). Changing a condition's visibility
/// moves its text in or out of <c>HiddenText</c> (see <see cref="ConditionalTextEditing"/>): InDesign's layout and
/// export, and CoreIdml's, follow <c>HiddenText</c>, not <c>Visible</c>.
/// </summary>
public sealed class ConditionCatalog
{
    private readonly IdmlDocument document;

    internal ConditionCatalog(IdmlDocument document)
    {
        this.document = document;
    }

    /// <summary>
    /// InDesign's UI colours, the values <c>IndicatorColor</c> takes as an enumeration (the sample uses Gray, Green,
    /// Red, Blue; the rest are from memory, InDesign's UIColors in its scripting order).
    /// </summary>
    public static IReadOnlyList<string> IndicatorColors { get; } =
    [
        "LightBlue", "Red", "Green", "Blue", "Yellow", "Magenta", "Cyan", "Gray", "Black", "Orange", "DarkGreen", "Teal",
        "Tan", "Brown", "Violet", "Gold", "DarkBlue", "Pink", "Lavender", "BrickRed", "OliveGreen", "Peach", "Burgundy",
        "GrassGreen", "Ochre", "Purple", "LightGray", "Charcoal", "GridBlue", "GridOrange", "Fiesta", "LightOlive",
        "Lipstick", "CuteTeal", "Sulphur", "GridGreen", "White",
    ];

    /// <summary>The conditions, in designmap order.</summary>
    public IReadOnlyList<Condition> All => document.DesignMap.Elements("Condition").Select(element => new Condition(document, element)).ToList();

    /// <summary>The condition sets, in designmap order.</summary>
    public IReadOnlyList<ConditionSet> Sets => document.DesignMap.Elements("ConditionSet").Select(element => new ConditionSet(document, element)).ToList();

    /// <summary>The set last applied (InDesign's active set), or null.</summary>
    public ConditionSet? ActiveSet =>
        Preference?.Attribute("ActiveConditionSet")?.Value is { } active ? Sets.FirstOrDefault(set => set.Reference == active) : null;

    /// <summary>The condition with this name (case-sensitive, then ignoring case), or null.</summary>
    public Condition? Find(string name) =>
        All.FirstOrDefault(condition => condition.Name == name) ?? All.FirstOrDefault(condition => string.Equals(condition.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The condition set with this name, or null.</summary>
    public ConditionSet? FindSet(string name) =>
        Sets.FirstOrDefault(set => set.Name == name) ?? Sets.FirstOrDefault(set => string.Equals(set.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The condition with this name, or an error listing the document's conditions.</summary>
    public Condition Require(string name) =>
        Find(name) ?? throw new IdmlException(IdmlErrorKind.NotFound,
            $"No condition '{name}' (conditions: {(All.Count == 0 ? "none" : string.Join(", ", All.Select(condition => condition.Name)))}).");

    /// <summary>The condition set with this name, or an error listing the document's sets.</summary>
    public ConditionSet RequireSet(string name) =>
        FindSet(name) ?? throw new IdmlException(IdmlErrorKind.NotFound,
            $"No condition set '{name}' (sets: {(Sets.Count == 0 ? "none" : string.Join(", ", Sets.Select(set => set.Name)))}).");

    /// <summary>How many runs (character ranges, hidden ones included) each condition is applied to, by name.</summary>
    public IReadOnlyDictionary<string, int> Usage()
    {
        var counts = All.ToDictionary(condition => condition.Reference, _ => 0, StringComparer.Ordinal);
        foreach (var story in document.Stories)
        {
            foreach (var run in story.Element.Descendants("CharacterStyleRange"))
            {
                foreach (var reference in ConditionalTextEditing.References(run))
                {
                    if (counts.TryGetValue(reference, out var count))
                    {
                        counts[reference] = count + 1;
                    }
                }
            }
        }
        return All.ToDictionary(condition => condition.Name, condition => counts[condition.Reference], StringComparer.Ordinal);
    }

    /// <summary>
    /// Creates a condition, or changes the one with this name: only the options given change. Making it hidden or
    /// visible moves its text as <see cref="SetVisible"/> does.
    /// </summary>
    public Condition Define(string name, ConditionOptions? options = null)
    {
        options ??= new ConditionOptions();
        if (options.IndicatorColor is { } requested && NormalizeColor(requested) is null)
        {
            throw new IdmlException($"Unknown indicator colour '{requested}'. Use one of InDesign's UI colours: {string.Join(", ", IndicatorColors)}.");
        }
        if (Find(name) is { } existing)
        {
            if (options.Indicator is { } indicator)
            {
                existing.SetAttribute("IndicatorMethod", IndicatorValue(indicator));
            }
            if (options.Underline is { } underline)
            {
                existing.SetAttribute("UnderlineIndicatorAppearance", underline.ToString());
            }
            if (options.IndicatorColor is { } color)
            {
                SetColor(existing.Element, NormalizeColor(color)!);
            }
            if (options.Visible is { } visible)
            {
                SetVisible([existing.Name], visible);
            }
            return existing;
        }
        CheckName(name, "condition");
        var element = new XElement("Condition",
            new XAttribute("Self", $"Condition/{name}"),
            new XAttribute("Name", name),
            new XAttribute("IndicatorMethod", IndicatorValue(options.Indicator ?? ConditionIndicator.Underline)),
            new XAttribute("UnderlineIndicatorAppearance", (options.Underline ?? ConditionUnderline.Wavy).ToString()),
            new XAttribute("Visible", options.Visible == false ? "false" : "true"));
        SetColor(element, options.IndicatorColor is { } chosen ? NormalizeColor(chosen)! : NextColor());
        InsertCondition(element);
        // A new condition is on no text yet: its visibility moves nothing.
        return new Condition(document, element);
    }

    /// <summary>Renames a condition, and every reference to it (runs, hidden ones included, and condition sets).</summary>
    public void Rename(string name, string newName)
    {
        var condition = Require(name);
        if (condition.Name == newName)
        {
            return;
        }
        if (Find(newName) is { } other && other.Element != condition.Element)
        {
            throw new IdmlException($"A condition named '{other.Name}' already exists.");
        }
        CheckName(newName, "condition");
        var oldReference = condition.Reference;
        var newReference = $"Condition/{newName}";
        condition.SetAttribute("Self", newReference);
        condition.SetAttribute("Name", newName);
        // Keep the designmap order alphabetical, as the sample has it; runs list their conditions in that order.
        condition.Element.Remove();
        InsertCondition(condition.Element);
        var order = Order();
        foreach (var story in document.Stories)
        {
            foreach (var run in story.Element.Descendants("CharacterStyleRange").Where(run => ConditionalTextEditing.References(run).Contains(oldReference)).ToList())
            {
                ConditionalTextEditing.SetReferences(run, ConditionalTextEditing.References(run).Select(reference => reference == oldReference ? newReference : reference), order);
            }
        }
        foreach (var pair in document.DesignMap.Descendants("VisibilityPair").Where(pair => pair.Attribute("Condition")?.Value == oldReference))
        {
            pair.SetAttributeValue("Condition", newReference);
        }
        // A set lists its pairs in condition order.
        foreach (var set in Sets)
        {
            SortPairs(set.Element);
        }
    }

    /// <summary>
    /// Deletes a condition. InDesign asks what to do with text it is applied to; here the caller says it:
    /// <paramref name="deleteText"/> false keeps the text without this condition (unconditional, and shown, when it
    /// had no other), true deletes every run it is applied to, also when other conditions are applied too. Null is
    /// only accepted when no text has the condition. Returns the number of runs that had it.
    /// </summary>
    public int Delete(string name, bool? deleteText = null)
    {
        var condition = Require(name);
        var reference = condition.Reference;
        var used = Usage()[condition.Name];
        if (used > 0 && deleteText is null)
        {
            throw new IdmlException(
                $"Condition '{condition.Name}' is applied to {used} run(s) of text. Say what happens to that text: deleteText false keeps it without " +
                "the condition (unconditional, so shown, when it has no other condition), deleteText true deletes it.");
        }
        if (used > 0 && deleteText == true)
        {
            document.Hyperlinks.CheckAnchorsNotUsed(StoriesUsing([reference])
                .SelectMany(story => story.Element.Descendants("CharacterStyleRange"))
                .Where(run => ConditionalTextEditing.References(run).Contains(reference)));
        }
        condition.Element.Remove();
        foreach (var pair in document.DesignMap.Descendants("VisibilityPair").Where(pair => pair.Attribute("Condition")?.Value == reference).ToList())
        {
            pair.Remove();
        }
        if (used == 0)
        {
            return 0;
        }
        var visibility = Visibility();
        var order = Order();
        foreach (var story in StoriesUsing([reference]))
        {
            ConditionalTextEditing.EditRuns(story, run =>
            {
                var references = ConditionalTextEditing.References(run);
                if (!references.Contains(reference))
                {
                    return true;
                }
                if (deleteText == true)
                {
                    return false;
                }
                ConditionalTextEditing.SetReferences(run, references.Where(other => other != reference), order);
                return true;
            }, visibility);
        }
        if (deleteText == true)
        {
            // Hyperlinks and cross-references whose text went with it go too (from memory: InDesign removes a hyperlink
            // when its source text is deleted).
            document.Hyperlinks.RemoveSourceless();
        }
        return used;
    }

    /// <summary>
    /// Shows or hides conditions (<c>Condition@Visible</c>) and, as InDesign does, moves the text whose conditions are
    /// now all hidden into a <c>HiddenText</c> element at its place, and the text with a visible condition back out.
    /// The active set stays named (from memory: InDesign marks it overridden, "Set +").
    /// </summary>
    public void SetVisible(IEnumerable<string> names, bool visible)
    {
        // Every name is checked before anything changes.
        var conditions = names.Select(Require).ToList();
        var changed = new List<string>();
        foreach (var condition in conditions)
        {
            if (condition.Visible != visible)
            {
                condition.SetAttribute("Visible", visible ? "true" : "false");
                changed.Add(condition.Reference);
            }
        }
        Recompose(changed);
    }

    /// <summary>
    /// Creates a condition set, or replaces the visibilities of the one with this name. <paramref name="visible"/>
    /// names the conditions the set shows; the others it hides. Null records the current visibility of every
    /// condition (from memory: InDesign's New Set). Pairs are written for every condition, in designmap order.
    /// </summary>
    public ConditionSet DefineSet(string name, IEnumerable<string>? visible = null)
    {
        var shown = visible?.Select(conditionName => Require(conditionName).Reference).ToHashSet(StringComparer.Ordinal);
        var pairs = new XElement("SetConditions", All.Select(condition => new XElement("VisibilityPair",
            new XAttribute("Condition", condition.Reference),
            new XAttribute("Visibility", (shown?.Contains(condition.Reference) ?? condition.Visible) ? "true" : "false"))));
        if (FindSet(name) is { } existing)
        {
            var properties = existing.Element.Element(IdmlXml.Properties);
            if (properties is null)
            {
                properties = new XElement(IdmlXml.Properties);
                existing.Element.AddFirst(properties);
            }
            properties.Elements("SetConditions").Remove();
            properties.Add(pairs);
            return existing;
        }
        CheckName(name, "condition set", allowSpaces: true);
        var element = new XElement("ConditionSet",
            new XAttribute("Self", $"ConditionSet/{name}"),
            new XAttribute("Name", name),
            new XElement(IdmlXml.Properties, pairs));
        var map = document.DesignMap;
        if (map.Elements("ConditionSet").LastOrDefault() is { } lastSet)
        {
            lastSet.AddAfterSelf(element);
        }
        else if (map.Elements("Condition").LastOrDefault() is { } lastCondition)
        {
            lastCondition.AddAfterSelf(element);
        }
        else
        {
            InsertBeforePreferences(element);
        }
        return new ConditionSet(document, element);
    }

    /// <summary>
    /// Applies a condition set: each condition it lists gets the set's visibility (text moving in or out of
    /// <c>HiddenText</c>), and the set becomes the active one (<c>ConditionalTextPreference@ActiveConditionSet</c>;
    /// from memory: the sample's preference is "n", no set applied).
    /// </summary>
    public void ApplySet(string name)
    {
        var set = RequireSet(name);
        var byReference = All.ToDictionary(condition => condition.Reference, StringComparer.Ordinal);
        var changed = new List<string>();
        foreach (var pair in set.Element.Descendants("VisibilityPair"))
        {
            if (pair.Attribute("Condition")?.Value is { } reference && byReference.TryGetValue(reference, out var condition))
            {
                var visible = pair.Attribute("Visibility")?.Value == "true";
                if (condition.Visible != visible)
                {
                    condition.SetAttribute("Visible", visible ? "true" : "false");
                    changed.Add(reference);
                }
            }
        }
        EnsurePreference().SetAttributeValue("ActiveConditionSet", set.Reference);
        Recompose(changed);
    }

    /// <summary>Deletes a condition set (no condition or text changes); when it was active, no set is.</summary>
    public void DeleteSet(string name)
    {
        var set = RequireSet(name);
        if (Preference is { } preference && preference.Attribute("ActiveConditionSet")?.Value == set.Reference)
        {
            preference.SetAttributeValue("ActiveConditionSet", "n");
        }
        set.Element.Remove();
    }

    // ---- internals ---------------------------------------------------------------------------------------------

    /// <summary>Visibility by condition reference.</summary>
    internal Dictionary<string, bool> Visibility() => All.ToDictionary(condition => condition.Reference, condition => condition.Visible, StringComparer.Ordinal);

    /// <summary>Condition references in designmap order: the order of a run's <c>AppliedConditions</c>.</summary>
    internal List<string> Order() => [.. All.Select(condition => condition.Reference)];

    internal IEnumerable<Story> StoriesUsing(IReadOnlyCollection<string> references) =>
        document.Stories.Where(story => story.Element.Descendants("CharacterStyleRange")
            .Any(run => ConditionalTextEditing.References(run).Any(references.Contains))).ToList();

    private void Recompose(List<string> changed)
    {
        if (changed.Count == 0)
        {
            return;
        }
        var visibility = Visibility();
        foreach (var story in StoriesUsing(changed))
        {
            ConditionalTextEditing.Recompose(story, visibility);
        }
    }

    private XElement? Preference => document.DesignMap.Element("ConditionalTextPreference");

    private XElement EnsurePreference()
    {
        if (Preference is { } existing)
        {
            return existing;
        }
        var preference = new XElement("ConditionalTextPreference", new XAttribute("ShowConditionIndicators", "ShowIndicators"), new XAttribute("ActiveConditionSet", "n"));
        document.DesignMap.Add(preference);
        return preference;
    }

    private void InsertCondition(XElement element)
    {
        var map = document.DesignMap;
        var name = element.Attribute("Name")!.Value;
        var conditions = map.Elements("Condition").ToList();
        if (conditions.FirstOrDefault(condition => string.Compare(condition.Attribute("Name")?.Value, name, StringComparison.OrdinalIgnoreCase) > 0) is { } next)
        {
            next.AddBeforeSelf(element);
        }
        else if (conditions.LastOrDefault() is { } last)
        {
            last.AddAfterSelf(element);
        }
        else if (map.Elements("ConditionSet").FirstOrDefault() is { } firstSet)
        {
            firstSet.AddBeforeSelf(element);
        }
        else
        {
            InsertBeforePreferences(element);
        }
    }

    // The sample: NamedGrid, Condition..., ConditionSet..., idPkg:Preferences.
    private void InsertBeforePreferences(XElement element)
    {
        var map = document.DesignMap;
        var anchor = map.Elements().FirstOrDefault(child => child.Name.LocalName == "Preferences");
        if (anchor is not null)
        {
            anchor.AddBeforeSelf(element);
        }
        else if (map.Elements("NamedGrid").LastOrDefault() is { } grid)
        {
            grid.AddAfterSelf(element);
        }
        else
        {
            map.Add(element);
        }
    }

    private void SortPairs(XElement set)
    {
        var order = Order();
        foreach (var conditions in set.Descendants("SetConditions"))
        {
            var pairs = conditions.Elements("VisibilityPair").ToList();
            pairs.Remove();
            conditions.Add(pairs.OrderBy(pair => order.IndexOf(pair.Attribute("Condition")?.Value ?? string.Empty) is var index and >= 0 ? index : int.MaxValue));
        }
    }

    private string NextColor()
    {
        var used = All.Select(condition => condition.IndicatorColor).ToHashSet(StringComparer.Ordinal);
        return IndicatorColors.FirstOrDefault(color => !used.Contains(color)) ?? IndicatorColors[0];
    }

    internal static string? NormalizeColor(string color) =>
        IndicatorColors.FirstOrDefault(known => string.Equals(known, color.Replace(" ", string.Empty, StringComparison.Ordinal).Replace("_", string.Empty, StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase));

    private static void SetColor(XElement condition, string color)
    {
        var properties = condition.Element(IdmlXml.Properties);
        if (properties is null)
        {
            properties = new XElement(IdmlXml.Properties);
            condition.AddFirst(properties);
        }
        properties.Elements("IndicatorColor").Remove();
        properties.Add(new XElement("IndicatorColor", new XAttribute("type", "enumeration"), color));
    }

    private static string IndicatorValue(ConditionIndicator indicator) => indicator == ConditionIndicator.Underline ? "UseUnderline" : "UseHighlight";

    /// <summary>
    /// A run lists its conditions separated by spaces (<c>AppliedConditions="Condition/Online Condition/Print"</c>), so
    /// a condition name cannot hold one: no sample shows how InDesign writes such a name in that list.
    /// </summary>
    private static void CheckName(string name, string what, bool allowSpaces = false)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new IdmlException($"A {what} needs a name.");
        }
        if (!allowSpaces && name.Any(char.IsWhiteSpace))
        {
            throw new IdmlException($"Condition name '{name}' has a space: a run lists its conditions separated by spaces, so use a name without one (e.g. '{string.Join('_', name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))}').");
        }
    }
}

/// <summary>
/// Which text of a story to change: one content run (<see cref="Story.ContentRuns"/> index), one body paragraph with
/// its paragraph break (<see cref="StoryStyling.Paragraphs"/> index), or every occurrence of a text in what the story
/// shows (as <see cref="Story.ReplaceText"/> finds it). Exactly one is set.
/// </summary>
public sealed record TextTarget
{
    /// <summary>A content run index.</summary>
    public int? RunIndex { get; init; }

    /// <summary>A body paragraph index; the paragraph's break is included.</summary>
    public int? ParagraphIndex { get; init; }

    /// <summary>Text to find (every occurrence; matches may span runs, not paragraphs).</summary>
    public string? Find { get; init; }

    /// <summary>Content run <paramref name="index"/>.</summary>
    public static TextTarget Run(int index) => new() { RunIndex = index };

    /// <summary>Body paragraph <paramref name="index"/>, with its break.</summary>
    public static TextTarget Paragraph(int index) => new() { ParagraphIndex = index };

    /// <summary>Every occurrence of <paramref name="text"/>.</summary>
    public static TextTarget Text(string text) => new() { Find = text };
}

/// <summary>Applying and removing conditions on a story's text.</summary>
public static class StoryConditions
{
    /// <summary>
    /// Adds conditions to the target text, splitting its runs where needed (other conditions stay). Text whose
    /// conditions are then all hidden moves into <c>HiddenText</c>. Returns the number of stretches changed (0 when a
    /// find matches nothing).
    /// </summary>
    public static int ApplyConditions(this Story story, TextTarget target, IEnumerable<string> conditions)
    {
        ArgumentNullException.ThrowIfNull(story);
        var catalog = story.Document.Conditions;
        var references = conditions.Select(name => catalog.Require(name).Reference).ToList();
        if (references.Count == 0)
        {
            throw new IdmlException("Name at least one condition to apply.");
        }
        var order = catalog.Order();
        return ConditionalTextEditing.EditSpans(story, Spans(story, target),
            run => ConditionalTextEditing.SetReferences(run, ConditionalTextEditing.References(run).Concat(references), order), catalog.Visibility());
    }

    /// <summary>
    /// Removes conditions from the target text (all of them when <paramref name="conditions"/> is null); text left with
    /// no condition is unconditional and shown. Returns the number of stretches changed.
    /// </summary>
    public static int RemoveConditions(this Story story, TextTarget target, IEnumerable<string>? conditions = null)
    {
        ArgumentNullException.ThrowIfNull(story);
        var catalog = story.Document.Conditions;
        var references = conditions?.Select(name => catalog.Require(name).Reference).ToHashSet(StringComparer.Ordinal);
        var order = catalog.Order();
        return ConditionalTextEditing.EditSpans(story, Spans(story, target),
            run => ConditionalTextEditing.SetReferences(run, ConditionalTextEditing.References(run).Where(reference => references is not null && !references.Contains(reference)), order),
            catalog.Visibility());
    }

    /// <summary>
    /// Adds conditions to stretches of text given by their first and last element (Content, Br or an anchored item),
    /// all in one pass: the spec's runs and paragraphs.
    /// </summary>
    internal static void ApplyConditions(Story story, IReadOnlyList<(XElement First, XElement Last, IReadOnlyList<string> Conditions)> stretches)
    {
        var catalog = story.Document.Conditions;
        var order = catalog.Order();
        var edits = stretches.Select(stretch =>
        {
            var references = stretch.Conditions.Select(name => catalog.Require(name).Reference).ToList();
            return (new ConditionalTextEditing.TextSpan(stretch.First, null, stretch.Last, null),
                (Action<XElement>)(run => ConditionalTextEditing.SetReferences(run, ConditionalTextEditing.References(run).Concat(references), order)));
        }).ToList();
        ConditionalTextEditing.EditSpans(story, edits, catalog.Visibility());
    }

    private static List<ConditionalTextEditing.TextSpan> Spans(Story story, TextTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var given = (target.RunIndex is null ? 0 : 1) + (target.ParagraphIndex is null ? 0 : 1) + (target.Find is null ? 0 : 1);
        if (given != 1)
        {
            throw new IdmlException("Give exactly one of a run index, a paragraph index or a text to find.");
        }
        return target.RunIndex is { } run ? [ConditionalTextEditing.RunSpan(story, run)]
            : target.ParagraphIndex is { } paragraph ? [ConditionalTextEditing.ParagraphSpan(story, paragraph)]
            : target.Find is { Length: > 0 } find ? ConditionalTextEditing.TextSpans(story, find)
            : throw new IdmlException("The text to find is empty.");
    }
}
