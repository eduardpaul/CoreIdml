using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using CoreIdml.Dom;
using CoreIdml.Xml;

namespace CoreIdml;

public enum IssueSeverity
{
    Warning,
    Error,
}

public sealed record ValidationIssue(IssueSeverity Severity, string Code, string Message, string? Part = null);

public sealed class ValidationResult
{
    public List<ValidationIssue> Issues { get; } = [];

    public bool IsValid => Issues.All(issue => issue.Severity != IssueSeverity.Error);

    public override string ToString() =>
        Issues.Count == 0 ? "OK" : string.Join(Environment.NewLine, Issues.Select(issue => $"{issue.Severity} {issue.Code}: {issue.Message}"));
}

/// <summary>
/// Structural checks catching what makes InDesign refuse or silently damage a file: broken part references,
/// duplicate ids, frames pointing at missing stories, styles or swatches that do not exist. Passing does not
/// prove InDesign will open the file, failing means it very likely will not open it correctly.
/// </summary>
public static class IdmlValidator
{
    private static readonly string[] ReferenceAttributes =
        ["AppliedParagraphStyle", "AppliedCharacterStyle", "FillColor", "StrokeColor"];

    public static ValidationResult Validate(IdmlDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var result = new ValidationResult();
        var package = document.Package;

        if (!package.Contains(IdmlNames.MimeTypePath) || Encoding.ASCII.GetString(package.GetBytes(IdmlNames.MimeTypePath).Span) != IdmlNames.MimeType)
        {
            result.Issues.Add(new(IssueSeverity.Error, "mimetype", "The mimetype part is missing or wrong."));
        }

        foreach (var reference in document.DesignMap.Elements().Where(element => element.Name.Namespace == IdmlNames.PackagingNamespace))
        {
            var src = reference.Attribute("src")?.Value;
            if (src is null || !package.Contains(src))
            {
                result.Issues.Add(new(IssueSeverity.Error, "missing-part", $"designmap references '{src}', which is not in the package."));
            }
        }

        var referenced = document.DesignMap.Elements().Select(element => element.Attribute("src")?.Value).OfType<string>().ToHashSet(StringComparer.Ordinal);
        foreach (var path in package.PartPaths.Where(path => path.StartsWith("Stories/", StringComparison.Ordinal) || path.StartsWith("Spreads/", StringComparison.Ordinal)))
        {
            if (!referenced.Contains(path))
            {
                result.Issues.Add(new(IssueSeverity.Warning, "orphan-part", $"'{path}' is not referenced from designmap.xml and will be ignored.", path));
            }
        }

        var parts = new List<(string Path, XElement Root)>();
        foreach (var path in package.PartPaths.Where(path => path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) && !path.StartsWith("META-INF/", StringComparison.Ordinal)))
        {
            try
            {
                if (package.GetXml(path).Root is { } root)
                {
                    parts.Add((path, root));
                }
            }
            catch (IdmlException exception)
            {
                result.Issues.Add(new(IssueSeverity.Error, "xml", exception.Message, path));
            }
        }

        CheckDuplicateIds(parts, result);

        var stories = document.Stories.Select(story => story.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var frame in document.Spreads.Concat(document.MasterSpreads).SelectMany(spread => spread.Element.Descendants("TextFrame")))
        {
            var storyId = frame.Attribute("ParentStory")?.Value;
            if (storyId is null || !stories.Contains(storyId))
            {
                result.Issues.Add(new(IssueSeverity.Error, "missing-story", $"Text frame '{frame.Attribute("Self")?.Value}' shows story '{storyId}', which does not exist."));
            }
        }

        CheckMasters(document, result);

        CheckHyperlinks(document, result);

        CheckReferences(document, parts, result);

        var known = parts
            .Where(part => part.Path.StartsWith("Resources/", StringComparison.Ordinal))
            .SelectMany(part => part.Root.Descendants())
            .Select(element => element.Attribute("Self")?.Value)
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
        var reported = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (path, root) in parts.Where(part => part.Path.StartsWith("Stories/", StringComparison.Ordinal) || part.Path.StartsWith("Spreads/", StringComparison.Ordinal) || part.Path.StartsWith("MasterSpreads/", StringComparison.Ordinal)))
        {
            foreach (var element in root.DescendantsAndSelf())
            {
                foreach (var name in ReferenceAttributes)
                {
                    var value = element.Attribute(name)?.Value;
                    if (value is null || value == IdmlNames.NoReference || !value.Contains('/', StringComparison.Ordinal) || known.Contains(value))
                    {
                        continue;
                    }
                    if (reported.Add(value))
                    {
                        result.Issues.Add(new(IssueSeverity.Error, "missing-resource", $"{name}=\"{value}\" does not exist in Resources.", path));
                    }
                }
            }
        }

        return result;
    }

    /// <summary>Checks the zip layout of saved bytes: <c>mimetype</c> first and stored uncompressed.</summary>
    public static ValidationResult ValidatePackageBytes(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var result = new ValidationResult();
        // Local file header: signature(4) version(2) flags(2) method(2) ... name length at 26, name at 30.
        if (data.Length < 38 || BitConverter.ToUInt32(data, 0) != 0x04034b50)
        {
            result.Issues.Add(new(IssueSeverity.Error, "zip", "Not a zip file."));
            return result;
        }
        var method = BitConverter.ToUInt16(data, 8);
        var nameLength = BitConverter.ToUInt16(data, 26);
        var firstName = Encoding.ASCII.GetString(data, 30, Math.Min(nameLength, data.Length - 30));
        if (firstName != IdmlNames.MimeTypePath)
        {
            result.Issues.Add(new(IssueSeverity.Error, "mimetype-order", $"First zip entry is '{firstName}', expected 'mimetype'."));
        }
        if (method != 0)
        {
            result.Issues.Add(new(IssueSeverity.Error, "mimetype-compressed", "The mimetype entry must be stored without compression."));
        }
        try
        {
            using var archive = new ZipArchive(new MemoryStream(data, writable: false), ZipArchiveMode.Read);
            if (archive.GetEntry(IdmlNames.DesignMapPath) is null)
            {
                result.Issues.Add(new(IssueSeverity.Error, "missing-part", "designmap.xml is missing."));
            }
        }
        catch (InvalidDataException exception)
        {
            result.Issues.Add(new(IssueSeverity.Error, "zip", exception.Message));
        }
        return result;
    }

    /// <summary>XML bindings, layers and text threads must point at things that exist.</summary>
    private static void CheckReferences(IdmlDocument document, List<(string Path, XElement Root)> parts, ValidationResult result)
    {
        var layoutParts = parts.Where(part => part.Path.StartsWith("Stories/", StringComparison.Ordinal)
            || part.Path.StartsWith("Spreads/", StringComparison.Ordinal)
            || part.Path.StartsWith("MasterSpreads/", StringComparison.Ordinal)).ToList();
        var ids = layoutParts.SelectMany(part => part.Root.Descendants())
            .Select(element => element.Attribute("Self")?.Value).OfType<string>().ToHashSet(StringComparer.Ordinal);

        var xmlParts = layoutParts.Concat(parts.Where(part => part.Path.StartsWith("XML/", StringComparison.Ordinal)));
        foreach (var (path, root) in xmlParts)
        {
            foreach (var element in root.Descendants("XMLElement"))
            {
                if (element.Attribute("XMLContent")?.Value is { } target && !ids.Contains(target))
                {
                    result.Issues.Add(new(IssueSeverity.Error, "dangling-xml-binding",
                        $"XML element '{element.Attribute("Self")?.Value}' is bound to '{target}', which does not exist.", path));
                }
            }
        }

        var layers = document.Layers.All.Select(layer => layer.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var (path, root) in layoutParts.Where(part => !part.Path.StartsWith("Stories/", StringComparison.Ordinal)))
        {
            foreach (var element in root.Descendants())
            {
                if (element.Attribute("ItemLayer")?.Value is { } layer && !layers.Contains(layer))
                {
                    result.Issues.Add(new(IssueSeverity.Error, "missing-layer",
                        $"'{element.Attribute("Self")?.Value}' is on layer '{layer}', which does not exist.", path));
                }
            }
        }
        // Threads may join frames anchored in stories as well as frames on spreads.
        var frames = layoutParts.SelectMany(part => part.Root.Descendants("TextFrame"))
            .Select(element => element.Attribute("Self")?.Value).OfType<string>().ToHashSet(StringComparer.Ordinal);
        foreach (var (path, root) in layoutParts)
        {
            foreach (var frame in root.Descendants("TextFrame"))
            {
                foreach (var name in (string[])["NextTextFrame", "PreviousTextFrame"])
                {
                    if (frame.Attribute(name)?.Value is { } target && target != IdmlNames.NoReference && !frames.Contains(target))
                    {
                        result.Issues.Add(new(IssueSeverity.Error, "broken-thread",
                            $"Text frame '{frame.Attribute("Self")?.Value}' has {name}=\"{target}\", which does not exist.", path));
                    }
                }
            }
        }
    }

    /// <summary>
    /// Masters: every page (and every master page, which names the master its master is based on) applies a master
    /// that exists (<c>missing-master</c>); no master is based on itself through others (<c>master-cycle</c>: InDesign
    /// refuses such a loop in the UI); and each <c>OverrideList</c> pair names an item of the page's masters and an
    /// item on the page's spread, or <c>n</c> (<c>master-override-missing</c>; the pairs of 01-doc-masters all do).
    /// A one-page master in a facing document is not reported: 01-doc-masters' C-Master is one.
    /// </summary>
    private static void CheckMasters(IdmlDocument document, ValidationResult result)
    {
        var masters = document.MasterSpreads;
        var byId = new Dictionary<string, MasterSpread>(StringComparer.Ordinal);
        foreach (var master in masters)
        {
            byId.TryAdd(master.Id, master);
        }
        string? Applied(Page page) => page.GetAttribute("AppliedMaster") is { } id && id != IdmlNames.NoReference && id.Length > 0 ? id : null;

        foreach (var page in document.Pages)
        {
            if (Applied(page) is { } id && !byId.ContainsKey(id))
            {
                result.Issues.Add(new(IssueSeverity.Error, "missing-master", $"Page '{page.Name}' applies master '{id}', which does not exist."));
            }
        }
        foreach (var master in masters)
        {
            foreach (var id in master.Pages.Select(Applied).OfType<string>().Distinct(StringComparer.Ordinal).Where(id => !byId.ContainsKey(id)))
            {
                result.Issues.Add(new(IssueSeverity.Error, "missing-master", $"Master '{master.Name}' is based on master '{id}', which does not exist.", master.PartPath));
            }
            // Follow the based-on masters (by their first page that names one) until the chain ends or comes back.
            var path = new List<string> { master.Name };
            var seen = new HashSet<string>(StringComparer.Ordinal) { master.Id };
            for (var next = master.Pages.Select(Applied).FirstOrDefault(id => id is not null); next is not null && byId.TryGetValue(next, out var parent);)
            {
                path.Add(parent.Name);
                if (parent.Id == master.Id)
                {
                    result.Issues.Add(new(IssueSeverity.Error, "master-cycle", $"Master '{master.Name}' is based on itself ({string.Join(" → ", path)}).", master.PartPath));
                    break;
                }
                if (!seen.Add(parent.Id))
                {
                    break; // a loop further on, reported for the masters in it
                }
                next = parent.Pages.Select(Applied).FirstOrDefault(id => id is not null);
            }
        }

        foreach (var page in document.Pages.Concat(masters.SelectMany(master => master.Pages)))
        {
            var overrides = page.MasterOverrides;
            if (overrides.Count == 0)
            {
                continue;
            }
            var masterItems = new HashSet<string>(StringComparer.Ordinal);
            var visited = new HashSet<string>(StringComparer.Ordinal);
            for (var master = page.AppliedMaster; master is not null && visited.Add(master.Id); master = master.BasedOn)
            {
                masterItems.UnionWith(master.AllPageItems.Select(item => item.Id));
            }
            var spreadItems = page.Spread.AllPageItems.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
            var where = page.Spread is MasterSpread own ? $"Master '{own.Name}' page" : $"Page '{page.Name}'";
            foreach (var (masterId, copyId) in overrides)
            {
                if (!masterItems.Contains(masterId))
                {
                    result.Issues.Add(new(IssueSeverity.Warning, "master-override-missing",
                        $"{where} overrides '{masterId}', which is not an item of its master{(page.AppliedMaster is { } applied ? $" ({applied.Name}) or the masters it is based on" : " (it applies none)")}; InDesign ignores the override.",
                        page.Spread.PartPath));
                }
                else if (copyId is not null && !spreadItems.Contains(copyId))
                {
                    result.Issues.Add(new(IssueSeverity.Warning, "master-override-missing",
                        $"{where} overrides '{masterId}' with '{copyId}', which is not on its spread.", page.Spread.PartPath));
                }
            }
        }
    }

    private static void CheckDuplicateIds(List<(string Path, XElement Root)> parts, ValidationResult result)
    {
        // A tagged story legitimately repeats its XMLElement Self in the backing story; skip XMLElement ids.
        var seen = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (path, root) in parts)
        {
            foreach (var element in root.Descendants())
            {
                if (element.Name.LocalName == "XMLElement" || element.Attribute("Self")?.Value is not { } self)
                {
                    continue;
                }
                if (seen.TryGetValue(self, out var firstPath))
                {
                    result.Issues.Add(new(IssueSeverity.Error, "duplicate-id", $"Self=\"{self}\" appears in '{firstPath}' and '{path}'.", path));
                }
                else
                {
                    seen.Add(self, path);
                }
            }
        }
    }

    /// <summary>
    /// Hyperlinks and bookmarks must point at things that exist (warnings: InDesign's own documents have none, and a
    /// page item deleted after it was made a hyperlink source leaves its <c>HyperlinkPageItemSource</c> behind):
    /// a hyperlink's source (<c>hyperlink-source-missing</c>), a page item source's item, and the destination of a
    /// hyperlink or bookmark (<c>hyperlink-destination-missing</c>).
    /// </summary>
    private static void CheckHyperlinks(IdmlDocument document, ValidationResult result)
    {
        var map = document.DesignMap;
        var hyperlinks = map.Elements("Hyperlink").ToList();
        var bookmarks = map.Descendants("Bookmark").ToList();
        if (hyperlinks.Count == 0 && bookmarks.Count == 0 && !map.Elements("HyperlinkPageItemSource").Any())
        {
            return;
        }
        var items = document.AllPageItemsWithMasters.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        var sources = map.Elements("HyperlinkPageItemSource").Select(element => element.Attribute("Self")?.Value).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var destinations = map.Elements().Where(element => element.Name.LocalName.Contains("Destination", StringComparison.Ordinal))
            .Select(element => element.Attribute("Self")?.Value).OfType<string>().ToHashSet(StringComparer.Ordinal);
        foreach (var element in document.Stories.SelectMany(story => story.Element.Descendants()))
        {
            switch (element.Name.LocalName)
            {
                case "HyperlinkTextSource" or "CrossReferenceSource" when element.Attribute("Self")?.Value is { } self:
                    sources.Add(self);
                    break;
                case "HyperlinkTextDestination" or "ParagraphDestination" when element.Attribute("Self")?.Value is { } self:
                    destinations.Add(self);
                    break;
            }
        }
        foreach (var source in map.Elements("HyperlinkPageItemSource"))
        {
            if (source.Attribute("SourcePageItem")?.Value is { } item && !items.Contains(item))
            {
                result.Issues.Add(new(IssueSeverity.Warning, "hyperlink-source-missing",
                    $"Hyperlink source '{source.Attribute("Name")?.Value}' links page item '{item}', which does not exist."));
            }
        }
        foreach (var hyperlink in hyperlinks)
        {
            var name = hyperlink.Attribute("Name")?.Value;
            if (hyperlink.Attribute("Source")?.Value is { } source && !sources.Contains(source))
            {
                result.Issues.Add(new(IssueSeverity.Warning, "hyperlink-source-missing", $"Hyperlink '{name}' has source '{source}', which does not exist."));
            }
            var target = hyperlink.Element(IdmlXml.Properties)?.Element("Destination")?.Value ?? hyperlink.Attribute("Destination")?.Value;
            if (target is not null && !destinations.Contains(target))
            {
                result.Issues.Add(new(IssueSeverity.Warning, "hyperlink-destination-missing", $"Hyperlink '{name}' goes to '{target}', which does not exist."));
            }
        }
        foreach (var bookmark in bookmarks)
        {
            if (bookmark.Attribute("Destination")?.Value is { } target && !destinations.Contains(target) && !items.Contains(target))
            {
                result.Issues.Add(new(IssueSeverity.Warning, "hyperlink-destination-missing", $"Bookmark '{bookmark.Attribute("Name")?.Value}' goes to '{target}', which does not exist."));
            }
        }
    }
}
