using System.Text.Json.Nodes;
using CoreIdml.Dom;

namespace CoreIdml.Cli.Tools;

/// <summary>
/// Conditional text (InDesign's Conditional Text panel) in one tool: conditions, where they apply, what is shown, and
/// condition sets. The work is <see cref="ConditionCatalog"/> and <see cref="StoryConditions"/>; this maps arguments.
/// </summary>
internal static class ConditionTools
{
    private static readonly string[] Actions = ["define", "rename", "delete", "apply", "remove", "show", "hide", "defineSet", "applySet", "deleteSet"];

    public static ToolDefinition Definition { get; } = new()
    {
        Name = "idml_conditions",
        Title = "Conditional text",
        Description = "Conditional text, as InDesign's Conditional Text panel. define: create a condition or change it (visible, indicator, indicatorColor, underlineStyle). rename (newName). delete: deleteText is required when the condition is on text (false keeps the text without it, true deletes that text). apply/remove: add or remove conditions (remove: all when none named) on storyId with runIndex (idml_get_story) or paragraphIndex (the whole paragraph with its break), or on every occurrence of find (all stories without storyId). show/hide: conditions (all when none named); text whose conditions are all hidden is not shown, laid out or exported, as in InDesign. defineSet (visibleConditions: the conditions it shows; default the current visibility), applySet, deleteSet. Returns every condition (visible, runs it is on) and set.",
        InputSchema = Schema.Edit(
            """ "action":{"type":"string","enum":["define","rename","delete","apply","remove","show","hide","defineSet","applySet","deleteSet"]},""" +
            """ "name":{"type":"string","description":"Condition (define, rename, delete; no spaces) or set (defineSet, applySet, deleteSet)"},"newName":{"type":"string"},""" +
            """ "conditions":{"type":"array","items":{"type":"string"},"description":"apply, remove, show, hide"},""" +
            """ "storyId":{"type":"string"},"runIndex":{"type":"integer","minimum":0},"paragraphIndex":{"type":"integer","minimum":0},"find":{"type":"string"},""" +
            """ "visible":{"type":"boolean","description":"define; default true"},"indicator":{"type":"string","enum":["highlight","underline"],"description":"On screen only; default underline"},""" +
            """ "indicatorColor":{"type":"string","description":"UI colour: LightBlue, Red, Green, Blue, Yellow, Magenta, Cyan, Gray, Orange, ...; default the next unused"},""" +
            """ "underlineStyle":{"type":"string","enum":["solid","wavy","dashed"]},"deleteText":{"type":"boolean"},""" +
            """ "visibleConditions":{"type":"array","items":{"type":"string"},"description":"defineSet: conditions the set shows; it hides the others"}""",
            "action"),
        OutputSchema = """{"type":"object","properties":{"action":{"type":"string"},"changed":{"type":"integer"},"stories":{"type":"array","items":{"type":"string"}},"conditions":{"type":"array","items":{"type":"object"}},"conditionSets":{"type":"array","items":{"type":"object"}}},"required":["action","conditions"]}""",
        Access = ToolAccess.Edit,
        Apply = edit =>
        {
            try
            {
                return Run(edit.Document, edit.Args);
            }
            catch (IdmlException exception) when (exception.Kind != IdmlErrorKind.NotFound)
            {
                throw ToolException.Invalid(exception.Message);
            }
        },
    };

    private static string Run(IdmlDocument document, ToolArguments args)
    {
        var catalog = document.Conditions;
        var action = args.String("action");
        int? changed = null;
        List<string>? stories = null;
        switch (action)
        {
            case "define":
                catalog.Define(Name(args), new ConditionOptions
                {
                    Visible = args.OptionalBool("visible"),
                    Indicator = args.OptionalString("indicator") is { } indicator ? Choice<ConditionIndicator>(indicator, "indicator") : null,
                    IndicatorColor = args.OptionalString("indicatorColor"),
                    Underline = args.OptionalString("underlineStyle") is { } underline ? Choice<ConditionUnderline>(underline, "underlineStyle") : null,
                });
                break;
            case "rename":
                catalog.Rename(Name(args), args.String("newName"));
                break;
            case "delete":
                changed = catalog.Delete(Name(args), args.OptionalBool("deleteText"));
                break;
            case "apply" or "remove":
            {
                var names = args.Has("conditions") ? args.Strings("conditions") : null;
                if (action == "apply" && names is not { Count: > 0 })
                {
                    throw ToolException.Invalid("Name the conditions to apply in 'conditions' (create them with action define).");
                }
                foreach (var name in names ?? [])
                {
                    catalog.Require(name);
                }
                (changed, stories) = Edit(document, args, (story, target) => action == "apply"
                    ? story.ApplyConditions(target, names!)
                    : story.RemoveConditions(target, names));
                break;
            }
            case "show" or "hide":
                catalog.SetVisible(args.Has("conditions") ? args.Strings("conditions") : catalog.All.Select(condition => condition.Name), action == "show");
                break;
            case "defineSet":
                catalog.DefineSet(Name(args), args.Has("visibleConditions") ? args.Strings("visibleConditions") : null);
                break;
            case "applySet":
                catalog.ApplySet(Name(args));
                break;
            case "deleteSet":
                catalog.DeleteSet(Name(args));
                break;
            default:
                throw ToolException.Invalid($"Unknown action '{action}'. Use one of: {string.Join(", ", Actions)}.");
        }
        return JsonText.Write(Result(document, action, changed, stories));
    }

    private static string Name(ToolArguments args) =>
        args.OptionalString("name") ?? throw ToolException.Invalid($"Action '{args.String("action")}' needs 'name'.");

    /// <summary>The target text as the other text tools name it: a run or paragraph of storyId, or find (every story without storyId).</summary>
    private static (int Changed, List<string> Stories) Edit(IdmlDocument document, ToolArguments args, Func<Story, TextTarget, int> change)
    {
        var find = args.OptionalString("find");
        var runIndex = args.OptionalInt("runIndex");
        var paragraphIndex = args.OptionalInt("paragraphIndex");
        if ((find is null ? 0 : 1) + (runIndex is null ? 0 : 1) + (paragraphIndex is null ? 0 : 1) != 1)
        {
            throw ToolException.Invalid("Say which text: storyId with runIndex or paragraphIndex (idml_get_story, includeParagraphs), or find.");
        }
        if (find is { Length: 0 })
        {
            throw ToolException.Invalid("Argument 'find' is empty.");
        }
        var target = new TextTarget { Find = find, RunIndex = runIndex, ParagraphIndex = paragraphIndex };
        var storyId = args.OptionalString("storyId");
        if (storyId is null && find is null)
        {
            throw ToolException.Invalid("runIndex and paragraphIndex need storyId.");
        }
        var targets = storyId is null ? document.Stories : [DocumentTools.RequireStory(document, storyId)];
        var changed = 0;
        var stories = new List<string>();
        foreach (var story in targets)
        {
            var count = change(story, target);
            if (count > 0)
            {
                changed += count;
                stories.Add(story.Id);
            }
        }
        return (changed, stories);
    }

    private static T Choice<T>(string value, string argument)
        where T : struct, Enum =>
        Enum.TryParse<T>(value, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)
            ? parsed
            : throw ToolException.Invalid($"Argument '{argument}' must be one of: {string.Join(", ", Enum.GetNames<T>().Select(name => name.ToLowerInvariant()))}.");

    /// <summary>The document's conditions and sets after the change, with what it changed.</summary>
    private static JsonObject Result(IdmlDocument document, string action, int? changed, List<string>? stories)
    {
        var catalog = document.Conditions;
        var usage = catalog.Usage();
        var active = catalog.ActiveSet?.Name;
        var result = new JsonObject { ["action"] = action };
        if (changed is { } count)
        {
            // apply/remove: stretches of text changed; delete: runs that had the condition.
            result["changed"] = count;
        }
        if (stories is not null)
        {
            result["stories"] = JsonText.Array(stories);
        }
        result["conditions"] = new JsonArray([.. catalog.All.Select(condition => (JsonNode)new JsonObject
        {
            ["name"] = condition.Name,
            ["visible"] = condition.Visible,
            ["indicator"] = condition.Indicator.ToString().ToLowerInvariant(),
            ["indicatorColor"] = condition.IndicatorColor,
            ["underlineStyle"] = condition.Underline.ToString().ToLowerInvariant(),
            ["runs"] = usage.GetValueOrDefault(condition.Name),
        })]);
        result["conditionSets"] = new JsonArray([.. catalog.Sets.Select(set =>
        {
            var entry = new JsonObject { ["name"] = set.Name };
            if (set.Name == active)
            {
                entry["active"] = true;
            }
            entry["visible"] = JsonText.Array(set.Visibility.Where(pair => pair.Value).Select(pair => pair.Key));
            return (JsonNode)entry;
        })]);
        return result;
    }
}
