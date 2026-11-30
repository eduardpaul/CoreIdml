using CoreIdml.Dom;

namespace CoreIdml;

/// <summary>
/// Data for <see cref="IdmlDocument.Fill"/>. Keys are matched, in order, against: frame names (Layers panel),
/// script labels, XML tags, and finally <c>{{key}}</c> placeholders typed in the text.
/// </summary>
public sealed class TemplateData
{
    public Dictionary<string, string> Text { get; init; } = new(StringComparer.Ordinal);

    /// <summary>Image keys to local image file paths (JPEG, PNG, TIFF or PSD; a PDF or PDF-compatible .ai places its first page).</summary>
    public Dictionary<string, string> Images { get; init; } = new(StringComparer.Ordinal);

    public ImageFit ImageFit { get; init; } = ImageFit.Fill;

    /// <summary>Placeholder pattern; <c>{0}</c> is the key.</summary>
    public string PlaceholderFormat { get; init; } = "{{{{{0}}}}}";
}

/// <summary>What <see cref="IdmlDocument.Fill"/> did.</summary>
public sealed class FillResult
{
    /// <summary>Number of places filled per key.</summary>
    public Dictionary<string, int> Filled { get; } = new(StringComparer.Ordinal);

    /// <summary>Keys that matched nothing in the document.</summary>
    public List<string> Missing { get; } = [];
}

public sealed partial class IdmlDocument
{
    /// <summary>Fills a template made in InDesign with data. See <see cref="TemplateData"/> for how keys match.</summary>
    public FillResult Fill(TemplateData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var result = new FillResult();

        // Text written for one key is not filled again by a later key: a placeholder inside a value is written as a
        // private-use token and restored once every key is done (only when some value holds a placeholder).
        string Placeholder(string key) => string.Format(System.Globalization.CultureInfo.InvariantCulture, data.PlaceholderFormat, key);
        var escapes = data.Text.Keys.Select(Placeholder).Where(placeholder => placeholder.Length > 0).Distinct(StringComparer.Ordinal)
            .Where(placeholder => data.Text.Values.Any(value => value.Contains(placeholder, StringComparison.Ordinal)))
            .Select((placeholder, index) => (Placeholder: placeholder, Token: "" + index.ToString(System.Globalization.CultureInfo.InvariantCulture) + ""))
            .ToList();
        string Escape(string value)
        {
            foreach (var (placeholder, token) in escapes)
            {
                value = value.Replace(placeholder, token, StringComparison.Ordinal);
            }
            return value;
        }

        foreach (var (key, raw) in data.Text)
        {
            var value = Escape(raw);
            var count = 0;
            var filledStories = new HashSet<string>(StringComparer.Ordinal);

            foreach (var frame in FindPageItems(key).OfType<TextFrame>())
            {
                if (filledStories.Add(frame.StoryId))
                {
                    frame.Story.SetText(value);
                    count++;
                }
            }
            foreach (var node in Tags.FindElements(key))
            {
                if (node.BoundStory is { } story)
                {
                    if (filledStories.Add(story.Id))
                    {
                        story.SetText(value);
                        count++;
                    }
                }
                else if (node.IsInStory && node.ContentId is null)
                {
                    node.SetText(value);
                    count++;
                }
            }
            count += ReplaceText(Placeholder(key), value);
            Record(result, key, count);
        }
        foreach (var (placeholder, token) in escapes)
        {
            ReplaceText(token, placeholder);
        }

        foreach (var (key, path) in data.Images)
        {
            var frames = FindPageItems(key).OfType<GraphicFrame>()
                .Concat(Tags.FindElements(key).Select(node => node.BoundPageItem).OfType<GraphicFrame>())
                .DistinctBy(frame => frame.Id)
                .ToList();
            if (frames.Count > 0)
            {
                // A PDF or .ai is placed as its first page; an image is measured once.
                var image = PdfInfo.IsPdf(path) ? null : ImageSource.FromFile(path);
                foreach (var frame in frames)
                {
                    if (image is null)
                    {
                        frame.PlaceFile(path, data.ImageFit);
                    }
                    else
                    {
                        frame.PlaceImage(image, data.ImageFit);
                    }
                }
            }
            Record(result, key, frames.Count);
        }
        return result;
    }

    private static void Record(FillResult result, string key, int count)
    {
        result.Filled[key] = count;
        if (count == 0)
        {
            result.Missing.Add(key);
        }
    }
}
