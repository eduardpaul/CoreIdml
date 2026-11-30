using CoreIdml.Dom;

namespace CoreIdml.Json;

public static partial class IdmlJson
{
    /// <summary>
    /// What a spec master becomes: the document master it fills (<see cref="Existing"/>, renamed to <see cref="Name"/>)
    /// or a new master, and the master it is based on. Planned before anything is built, so that the checks and the
    /// build agree.
    /// </summary>
    private sealed class MasterPlan(MasterSpec spec, int index)
    {
        public MasterSpec Spec { get; } = spec;

        public int Index { get; } = index;

        public MasterSpread? Existing { get; set; }

        /// <summary>The filled master's name before the build renames it (pages and basedOn may still use it).</summary>
        public string? PreviousName { get; set; }

        public string Prefix { get; set; } = string.Empty;

        public string BaseName { get; set; } = string.Empty;

        public string Name => Prefix + "-" + BaseName;

        public int PageCount { get; set; }

        /// <summary>Set by the build: the master this plan made or filled.</summary>
        public MasterSpread? Built { get; set; }
    }

    /// <summary>A master reference resolved against the spec's masters and the document's: a plan, a document master, or [None].</summary>
    private readonly record struct MasterTarget(bool Found, MasterPlan? Plan, MasterSpread? Existing, bool None)
    {
        public MasterSpread? Resolve() => None ? null : Plan?.Built ?? Plan?.Existing ?? Existing;
    }

    /// <summary>Names that mean no master, as InDesign's Pages panel shows it.</summary>
    private static bool IsNoMaster(string name) =>
        name.Trim().ToLowerInvariant() is "none" or "[none]" or "n";

    internal static bool IsPageNumberMarker(string marker) =>
        marker.Replace(" ", string.Empty, StringComparison.Ordinal).Equals("pageNumber", StringComparison.OrdinalIgnoreCase)
        || marker.Equals("currentPageNumber", StringComparison.OrdinalIgnoreCase);

    private static string MarkerError(string marker) => $"marker '{marker}' is not known. Use pageNumber.";

    /// <summary>
    /// Plans the spec's masters in order. A master fills the document master of the same name, or of the same prefix
    /// (and takes the spec's name); a name without a prefix gets the next free letter, except that when a document is
    /// being created the first one takes over its empty default A-Master (unless a spec master asks for prefix A).
    /// Errors go to <paramref name="error"/>: empty or duplicate names, unknown or looping basedOn.
    /// </summary>
    private static List<MasterPlan> PlanMasters(IdmlDocument document, DocumentSpec spec, bool creating, Action<string, string, IdmlErrorKind> error)
    {
        var specs = spec.Masters ?? [];
        var plans = new List<MasterPlan>(specs.Count);
        if (specs.Count == 0)
        {
            return plans;
        }
        var masters = document.MasterSpreads;
        var prefixes = masters.Select(master => master.Prefix).ToHashSet(StringComparer.Ordinal);
        var claimed = new HashSet<string>(StringComparer.Ordinal);
        var defaultMaster = creating && masters.Count == 1 && masters[0].Prefix == "A" && masters[0].PageItems.Count == 0
            && !specs.Any(master => IdmlDocument.SplitMasterName(master.Name).Prefix == "A") ? masters[0] : null;
        // The based-on graph as the spec leaves it: a document master by id, a new spec master by "spec:<index>".
        var basedOn = masters.ToDictionary(master => master.Id, master => master.BasedOn?.Id, StringComparer.Ordinal);

        for (var i = 0; i < specs.Count; i++)
        {
            var masterSpec = specs[i];
            var path = $"masters[{i}]";
            var plan = new MasterPlan(masterSpec, i);
            var name = masterSpec.Name?.Trim() ?? string.Empty;
            if (name.Length == 0 || IsNoMaster(name))
            {
                error(path, name.Length == 0 ? "A master needs a name." : $"'{name}' is not a master name.", IdmlErrorKind.InvalidOperation);
                continue;
            }
            var (prefix, baseName) = IdmlDocument.SplitMasterName(name);
            plan.BaseName = baseName;
            plan.Existing = masters.FirstOrDefault(master => string.Equals(master.Name, name, StringComparison.OrdinalIgnoreCase))
                ?? (prefix is null ? null : masters.FirstOrDefault(master => master.Prefix == prefix));
            if (plan.Existing is null && prefix is null && defaultMaster is not null && !claimed.Contains(defaultMaster.Id))
            {
                plan.Existing = defaultMaster;
            }
            if (plan.Existing is { } existing)
            {
                if (!claimed.Add(existing.Id))
                {
                    error(path, $"'{name}' names master {existing.Name} again; give each master once.", IdmlErrorKind.InvalidOperation);
                    continue;
                }
                plan.Prefix = existing.Prefix;
                plan.PreviousName = existing.Name;
                if (string.Equals(existing.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    plan.BaseName = existing.BaseName;
                }
                plan.PageCount = existing.Pages.Count;
            }
            else
            {
                if (prefix is not null && prefixes.Contains(prefix))
                {
                    error(path, $"Two masters have the prefix '{prefix}'.", IdmlErrorKind.InvalidOperation);
                    continue;
                }
                if (prefix is not null && prefix.Length > MasterSpread.MaxPrefixLength)
                {
                    error(path, $"A master prefix has at most {MasterSpread.MaxPrefixLength} characters.", IdmlErrorKind.InvalidOperation);
                    continue;
                }
                plan.Prefix = prefix ?? NextPrefix(prefixes);
                plan.PageCount = document.FacingPages ? 2 : 1;
            }
            prefixes.Add(plan.Prefix);

            var key = plan.Existing?.Id ?? $"spec:{i}";
            if (masterSpec.BasedOn is { } parentName)
            {
                var target = ResolveSpecMaster(document, plans, parentName);
                if (!target.Found)
                {
                    error(path, "basedOn: " + MasterMissing(document, plans, parentName), IdmlErrorKind.NotFound);
                }
                else
                {
                    var parentKey = target.None ? null : target.Plan is { } parentPlan ? parentPlan.Existing?.Id ?? $"spec:{parentPlan.Index}" : target.Existing!.Id;
                    basedOn[key] = parentKey;
                    if (Loops(basedOn, key))
                    {
                        error(path, $"basedOn '{parentName}' would make a loop: that master is, or is based on, '{plan.Name}'.", IdmlErrorKind.InvalidOperation);
                        basedOn[key] = null;
                    }
                }
            }
            plans.Add(plan);
        }
        return plans;

        static string NextPrefix(HashSet<string> used)
        {
            for (var n = 0; ; n++)
            {
                var candidate = n < 26 ? ((char)('A' + n)).ToString() : $"{(char)('A' + (n / 26) - 1)}{(char)('A' + (n % 26))}";
                if (!used.Contains(candidate))
                {
                    return candidate;
                }
            }
        }

        static bool Loops(Dictionary<string, string?> graph, string start)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var current = (string?)start; current is not null; current = graph.GetValueOrDefault(current))
            {
                if (!seen.Add(current))
                {
                    return true;
                }
            }
            return false;
        }
    }

    /// <summary>
    /// A master named in the spec (a page's master or a basedOn): "none", a spec master by its name, its final name or
    /// prefix, then a document master by name or prefix.
    /// </summary>
    private static MasterTarget ResolveSpecMaster(IdmlDocument document, List<MasterPlan> plans, string name)
    {
        if (IsNoMaster(name))
        {
            return new MasterTarget(true, null, null, true);
        }
        var plan = plans.Find(plan => string.Equals(plan.Spec.Name?.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? plans.Find(plan => string.Equals(plan.Name, name.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? plans.Find(plan => plan.Prefix == name.Trim())
            ?? plans.Find(plan => string.Equals(plan.PreviousName, name.Trim(), StringComparison.OrdinalIgnoreCase));
        if (plan is not null)
        {
            return new MasterTarget(true, plan, null, false);
        }
        var existing = document.FindMasterSpread(name.Trim());
        // A document master a spec master fills is that plan (it may be renamed).
        return existing is null ? default : new MasterTarget(true, plans.Find(candidate => candidate.Existing?.Id == existing.Id), existing, false);
    }

    private static string MasterMissing(IdmlDocument document, List<MasterPlan> plans, string name)
    {
        var known = plans.Select(plan => plan.Name).Concat(document.MasterSpreads.Select(master => master.Name)).Distinct(StringComparer.Ordinal).ToList();
        return $"No master '{name}' (masters: {(known.Count == 0 ? "none" : string.Join(", ", known))}; \"none\" applies no master).";
    }

    /// <summary>Builds the planned masters: fills or adds each, sets basedOn and margins, then draws its items.</summary>
    private static List<MasterPlan> RenderMasters(IdmlDocument document, DocumentSpec spec, bool creating, string? unit)
    {
        var plans = PlanMasters(document, spec, creating, (_, message, kind) => throw new IdmlException(kind, message));
        foreach (var plan in plans)
        {
            var master = plan.Existing ?? document.AddMasterSpread(plan.Name);
            if (plan.Existing is not null && master.BaseName != plan.BaseName)
            {
                master.BaseName = plan.BaseName;
            }
            plan.Built = master;
            if (plan.Spec.BasedOn is { } parentName)
            {
                master.BasedOn = ResolveSpecMaster(document, plans, parentName).Resolve();
            }
            var pages = master.Pages;
            if (ToSpacing(plan.Spec.Margins, unit) is { } margins)
            {
                foreach (var page in pages)
                {
                    page.Margins = margins;
                }
            }
            // Threads stay within the master: continueFrom finds the master's latest frame of that name.
            TextFrame? FindFrame(string name) =>
                master.AllPageItems.OfType<TextFrame>().LastOrDefault(frame => frame.Name == name) ?? master.AllPageItems.OfType<TextFrame>().LastOrDefault(frame => frame.Label == name);
            for (var p = 0; p < pages.Count; p++)
            {
                var side = pages.Count < 2 ? null : p == 0 ? plan.Spec.Left : p == pages.Count - 1 ? plan.Spec.Right : null;
                foreach (var item in (plan.Spec.Items ?? []).Concat(side ?? []))
                {
                    RenderItem(document, pages[p], item, unit, FindFrame);
                }
            }
        }
        return plans;
    }
}
