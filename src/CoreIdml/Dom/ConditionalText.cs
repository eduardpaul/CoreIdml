using System.Xml.Linq;

namespace CoreIdml.Dom;

/// <summary>
/// Conditional text. A <c>Condition</c> in designmap.xml has a <c>Visible</c> flag; a run lists the conditions applied
/// to it in <c>CharacterStyleRange@AppliedConditions</c> (space-separated references such as
/// <c>"Condition/Online Condition/Print"</c>). Text with several conditions is shown when <b>any</b> of them is
/// visible: in <c>11-long-conditional-text</c> p4 a span with Print (visible) and Online (hidden) prints.
/// <para>
/// InDesign writes the text its hidden conditions hide inside a <c>HiddenText</c> element, at the place it would
/// occupy, and leaves it out of layout and PDF export: the sample's hidden span (p1), the middle of three spans (p2)
/// and a whole paragraph with its paragraph break (p3) are each in a <c>HiddenText</c>, absent from
/// <c>reference.pdf</c> and present in <c>reference-allvisible.pdf</c>. The text around it is untouched, so the spaces
/// on either side of a hidden span both stay (p1, p2: a double space). Every run of the sample whose conditions are
/// all hidden is in a <c>HiddenText</c>, and no other run is, so CoreIdml takes the <c>HiddenText</c> element as the
/// statement of what is hidden. Changing <c>Condition@Visible</c> alone does not move text in or out of it;
/// <see cref="ConditionCatalog.SetVisible"/> changes both, as InDesign does (see <see cref="ConditionalTextEditing"/>).
/// </para>
/// </summary>
internal static class ConditionalText
{
    /// <summary>The element is a <c>HiddenText</c>: text hidden by its conditions.</summary>
    public static bool IsHiddenText(XElement element) => element.Name.LocalName == "HiddenText";

    /// <summary>The element lies inside text hidden by its conditions.</summary>
    public static bool IsHidden(XElement element) => element.Ancestors("HiddenText").Any();

    /// <summary>The names of the conditions applied to the run holding <paramref name="element"/> (empty when none).</summary>
    public static IReadOnlyList<string> ConditionsOf(XElement element) =>
        element.AncestorsAndSelf("CharacterStyleRange").FirstOrDefault()?.Attribute("AppliedConditions")?.Value is { Length: > 0 } applied
            ? applied.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(reference => reference.StartsWith("Condition/", StringComparison.Ordinal) ? reference["Condition/".Length..] : reference)
                .ToList()
            : [];
}

/// <summary>
/// Text InDesign keeps in the story but does not show, lay out or export: deleted tracked text
/// (<see cref="TrackedChanges"/>) and text hidden by its conditions (<see cref="ConditionalText"/>). Every reader of
/// the current text (composer, fit checks, story text, word counts, find and replace, paragraph indices, XML export)
/// skips it.
/// </summary>
internal static class TextVisibility
{
    /// <summary>The element wraps text that is not shown: a <c>DeletedText</c> change or a <c>HiddenText</c>.</summary>
    public static bool IsHiddenScope(XElement element) =>
        TrackedChanges.IsDeletion(element) || ConditionalText.IsHiddenText(element);

    /// <summary>The element lies inside text that is not shown.</summary>
    public static bool IsHidden(XElement element) => element.Ancestors().Any(IsHiddenScope);
}
