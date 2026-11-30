using System.Xml.Linq;
using CoreIdml.Dom;
using CoreIdml.Pdf.Layout;
using CoreIdml.Pdf.Writing;

namespace CoreIdml.Pdf.Rendering;

/// <summary>
/// Transparency and effects, drawn the way InDesign 20 exports them (04-fx-opacity-blend, 04-fx-shadows-glows and
/// 04-fx-feathers-other reference PDFs):
/// <list type="bullet">
/// <item>An item (or its fill, stroke or content alone) with opacity, a blend mode, isolate blending or knockout is a
/// transparency group painted with that opacity and blend mode, so a translucent frame's fill does not show through its
/// own stroke and a translucent group's children do not show through each other (p1, p5).</item>
/// <item>Drop shadows and outer glows are painted under the item, inner shadows and inner glows over it inside the
/// group: each is a rectangle in the effect colour, blend mode and opacity seen through a luminosity soft mask of the
/// effect's alpha. The alpha is computed here from the item's anti-aliased shape (<see cref="AlphaMask"/>), as InDesign
/// rasterizes it (its masks are 200 ppi DeviceGray images): blurred by a Gaussian whose standard deviation is half
/// the effect's size (the profiles of the default shadow and of the 25 pt blur in 04-fx-shadows-glows p1 fit Φ(d / (size
/// / 2)), centred on the shape's edge), after spreading (drop shadow, outer glow) or choking (inner effects) the shape
/// by that fraction of the size, the rest of the size blurring (the 40% spread shadow moves its half-way point 2.4 pt
/// out of a 6 pt size). An inner shadow is the shape's outside moved by its offset; an inner glow is the outside
/// (edge source) or the shape (centre source) blurred, both kept inside the shape.</item>
/// <item>A basic or directional feather is the item's group seen through a soft mask that fades its alpha: a basic
/// feather of width w rises as 1 − (1 − d / w)² with the distance d inside the edge (p1: the 6 pt and 40 pt feathers),
/// following the edge for sharp corners and rounded around the corners otherwise (diffusion is drawn as rounded); a
/// directional feather rises as (d / w)² from each side with a width, the lowest side winning (p3). A gradient
/// feather's mask is a DeviceGray shading from opaque to transparent, placed like a gradient fill (p4).</item>
/// </list>
/// Noise, a precise glow technique and the feather's choke are ignored; bevel and emboss and satin are reported as not
/// drawn. Effect rasters are <see cref="EffectResolution"/> ppi at the page's scale, and at most
/// <see cref="MaxEffectPixels"/> pixels each, so time and size stay bounded.
/// </summary>
internal sealed partial class IdmlRenderer
{
    /// <summary>Pixels per inch of effect masks on the page.</summary>
    private const double EffectResolution = 150;

    /// <summary>The largest effect mask, in pixels (a letter page at 150 ppi is 2.1 million).</summary>
    private const int MaxEffectPixels = 4_000_000;

    private readonly EffectReader effects;

    // Whether the page being drawn uses transparency (it is then a transparency group, like InDesign's pages).
    private bool pageTransparency;

    // The page in its default space (points, y up).
    private Rect pageBox;

    // The space of the content being written to the page's default space: identity for the page, the user space a
    // transparency group's form is painted in while its content is written.
    private CoreIdml.Matrix formMatrix = CoreIdml.Matrix.Identity;

    private void BeginEffects(double width, double height)
    {
        pageTransparency = false;
        pageBox = new Rect(0, 0, width, height);
        formMatrix = CoreIdml.Matrix.Identity;
    }

    /// <summary>The document's blending space (<c>TransparencyPreference@BlendingSpace</c>): CMYK unless set to RGB.</summary>
    private string BlendSpace() =>
        document.Package.TryGetXml("Resources/Preferences.xml")?.Root?.Element("TransparencyPreference")?.Attribute("BlendingSpace")?.Value == "RGB"
            ? "/DeviceRGB"
            : "/DeviceCMYK";

    private EffectSet Effects(XElement element, EffectTarget target) => effects.Read(element, target);

    /// <summary>
    /// Draws through <paramref name="draw"/> with the transparency and effects <paramref name="fx"/>: soft effects under
    /// it, then the drawing itself, as a transparency group when it has blending, feathers or inner effects.
    /// <paramref name="frame"/> places directional and gradient feathers (bounds in their own coordinates and the
    /// matrix to the current user space); <paramref name="shape"/> gives the outline raster effects start from (null or
    /// empty: they are left out) and <paramref name="extent"/> the user-space box the drawing stays in (null: the page).
    /// </summary>
    private void Composite(ContentBuilder content, PageItem item, EffectSet fx, EffectFrame frame, Func<EffectShape?> shape, Func<Rect?> extent, Action<ContentBuilder> draw)
    {
        foreach (var missing in fx.NotDrawn)
        {
            warnings.Add($"The {missing} of {Describe(item)} is not drawn.");
        }
        if (fx.IsNone)
        {
            draw(content);
            return;
        }
        pageTransparency = true;
        var device = content.CurrentMatrix.Then(formMatrix);
        AlphaMask? alpha = null;
        var featherable = false;
        if (fx.NeedsShape)
        {
            var outline = shape();
            if (outline is { LeavesOutText: true })
            {
                warnings.Add($"The effects of {Describe(item)} leave out its text: glyph outlines are not available.");
            }
            if (outline is { IsEmpty: false, Bounds: { } bounds })
            {
                alpha = ShapeAlpha(outline, bounds, fx, device);
                featherable = !outline.LeavesOutText || outline.Fills.Count > 0;
            }
        }
        // A feather fades the item and what its shadows are cast from. A frame whose text is outside the known shape (no
        // fill: only its stroke is known) keeps its feathers out rather than lose the text.
        var feather = alpha is null || !featherable || alpha.IsEmpty ? null : FeatherAlpha(alpha, fx, frame);
        var visible = feather ?? alpha;
        if (visible is not null)
        {
            foreach (var effect in fx.SoftEffects.Where(effect => effect.Under))
            {
                PaintSoftEffect(content, effect, visible, fx.Blending);
            }
        }
        var inner = alpha is null ? [] : fx.SoftEffects.Where(effect => !effect.Under).ToList();
        if (fx.Blending.IsNormal && feather is null && fx.GradientFeather is null && inner.Count == 0)
        {
            draw(content);
            return;
        }

        var group = new ContentBuilder(content.Document);
        var outer = formMatrix;
        formMatrix = device;
        draw(group);
        foreach (var effect in inner)
        {
            PaintSoftEffect(group, effect, alpha!, fx.Blending);
        }
        formMatrix = outer;
        var box = extent() ?? PageArea(device);
        // Soft masks, given the matrix from the current user space to the space they are defined in.
        var masks = new List<Func<CoreIdml.Matrix, int>>();
        if (feather is not null)
        {
            var image = Pdf.MaskImage(feather.ToBytes(), feather.Width, feather.Height);
            masks.Add(toMask => Pdf.ImageSoftMask(image, ImagePlacement(feather.Area).Then(toMask)));
        }
        if (fx.GradientFeather is { } fade)
        {
            var shading = FadeShading(fade);
            var space = FadeSpace(fade, frame);
            masks.Add(toMask => Pdf.ShadingSoftMask(shading, space.Then(toMask), box, toMask));
        }
        var name = Pdf.TransparencyGroup(group, box, fx.Blending.Isolate, fx.Blending.Knockout);
        // A second mask wraps the group in another one.
        for (var i = masks.Count - 1; i >= 1; i--)
        {
            var wrap = new ContentBuilder(content.Document);
            wrap.Save();
            MaskedState(wrap, 1, "Normal", masks[i]);
            wrap.XObject(name).Restore();
            name = Pdf.TransparencyGroup(wrap, box, isolated: false, knockout: false);
        }
        content.Save();
        if (masks.Count > 0)
        {
            MaskedState(content, fx.Blending.Opacity, fx.Blending.Mode, masks[0]);
        }
        else
        {
            content.GraphicsState(Pdf.GraphicsState(fx.Blending.Opacity, fx.Blending.Opacity, fx.Blending.Mode));
        }
        content.XObject(name);
        content.Restore();
    }

    /// <summary>
    /// Sets an ExtGState with opacity, a blend mode and a soft mask, the mask defined in the content's default space
    /// (the page's, or the form's being written) and the user space then restored. The PDF spec reads a soft mask in
    /// the space current when it is set, as PDFium does; pdf_oxide, the visual tests' rasterizer, reads it in the
    /// default space (our soft masks set under the page's y flip were not drawn at all), which is also where InDesign
    /// sets every soft mask (its CTM is the identity there).
    /// </summary>
    private void MaskedState(ContentBuilder content, double opacity, string blendMode, Func<CoreIdml.Matrix, int> mask)
    {
        var toDefault = content.CurrentMatrix;
        var softMask = mask(toDefault);
        content.Transform(Invert(toDefault));
        content.GraphicsState(Pdf.GraphicsState(opacity, opacity, blendMode, softMask));
        content.Transform(toDefault);
    }

    /// <summary>The matrix that puts an image's unit square on <paramref name="area"/>, first row at the top (y down).</summary>
    private static CoreIdml.Matrix ImagePlacement(Rect area) => new(area.Width, 0, 0, -area.Height, area.X, area.Bottom);

    /// <summary>The page in the current user space (the box of its corners there).</summary>
    private Rect PageArea(CoreIdml.Matrix device) => Transformed(pageBox, Invert(device));

    private static Rect Transformed(Rect rect, CoreIdml.Matrix matrix)
    {
        var corners = new[] { new Point(rect.Left, rect.Top), new Point(rect.Right, rect.Top), new Point(rect.Left, rect.Bottom), new Point(rect.Right, rect.Bottom) }
            .Select(matrix.Apply).ToList();
        return Rect.FromEdges(corners.Min(p => p.X), corners.Min(p => p.Y), corners.Max(p => p.X), corners.Max(p => p.Y));
    }

    /// <summary>
    /// The anti-aliased alpha of <paramref name="outline"/>, over its bounds plus the room the effects that are drawn
    /// outside it need (a Gaussian reaches 3σ, one and a half times the size, past the spread).
    /// </summary>
    private static AlphaMask ShapeAlpha(EffectShape outline, Rect bounds, EffectSet fx, CoreIdml.Matrix device)
    {
        var scale = EffectResolution / 72 * Math.Sqrt(Math.Abs((device.A * device.D) - (device.B * device.C)));
        var margin = fx.SoftEffects.Where(effect => effect.Under).Select(effect => (1.5 * effect.Size) + (effect.Spread * effect.Size)).DefaultIfEmpty(0).Max();
        var mask = AlphaMask.Create(bounds.Inflate(margin + (2 / Math.Max(scale, 1e-6))), scale, MaxEffectPixels);
        mask.Draw(outline);
        return mask;
    }

    /// <summary>
    /// Paints a shadow or glow made from the shape's alpha <paramref name="alpha"/>: the effect's colour through a soft
    /// mask of its alpha, in its blend mode and opacity.
    /// </summary>
    private void PaintSoftEffect(ContentBuilder content, SoftEffect effect, AlphaMask alpha, Blending blending)
    {
        var spread = Math.Clamp(effect.Spread, 0, 1) * effect.Size;
        var sigma = effect.Size * (1 - Math.Clamp(effect.Spread, 0, 1)) / 2;
        AlphaMask mask;
        switch (effect.Kind)
        {
            case SoftEffectKind.InnerShadow:
                mask = alpha.Inverted().Shifted(effect.OffsetX, effect.OffsetY);
                mask.Dilate(spread);
                mask.Blur(sigma);
                mask.Multiply(alpha);
                break;
            case SoftEffectKind.InnerGlow when effect.CenterSourced:
                mask = alpha.Clone();
                mask.Erode(spread);
                mask.Blur(sigma);
                mask.Multiply(alpha);
                break;
            case SoftEffectKind.InnerGlow:
                mask = alpha.Inverted();
                mask.Dilate(spread);
                mask.Blur(sigma);
                mask.Multiply(alpha);
                break;
            default:
                mask = alpha.Clone();
                mask.Dilate(spread);
                mask.Blur(sigma);
                if (effect is { Kind: SoftEffectKind.DropShadow, KnockedOut: true } && blending.Opacity < 1)
                {
                    // "Object knocks out shadow": none of it shows through the translucent object.
                    mask.Multiply(alpha.Shifted(-effect.OffsetX, -effect.OffsetY).Inverted());
                }
                break;
        }
        if (mask.IsEmpty)
        {
            return;
        }
        var image = Pdf.MaskImage(mask.ToBytes(), mask.Width, mask.Height);
        var area = effect.Kind == SoftEffectKind.DropShadow ? mask.Area.Offset(effect.OffsetX, effect.OffsetY) : mask.Area;
        content.Save();
        MaskedState(content, effect.Opacity, effect.BlendMode, toMask => Pdf.ImageSoftMask(image, ImagePlacement(area).Then(toMask)));
        content.FillColor(effect.Color).Rectangle(area.X, area.Y, area.Width, area.Height).Fill();
        content.Restore();
    }

    /// <summary>The shape's alpha faded by its basic and directional feathers; null when it has neither.</summary>
    private static AlphaMask? FeatherAlpha(AlphaMask alpha, EffectSet fx, EffectFrame frame)
    {
        if (fx.Feather is null && fx.DirectionalFeather is null)
        {
            return null;
        }
        var mask = alpha.Clone();
        if (fx.Feather is { } feather)
        {
            var inside = alpha.Distances(i => alpha.Alpha[i] < 0.5f);
            var deepest = inside.Where(distance => distance < 1e19f).DefaultIfEmpty(0).Max();
            var width = (float)Math.Min(feather.Width * alpha.Scale, deepest);
            if (width > 0)
            {
                // Rounded corners: how far a pixel is from the part deeper than the width, not from the edge.
                var core = feather.CornerType == "Sharp" ? null : alpha.Distances(i => inside[i] >= width);
                for (var i = 0; i < mask.Alpha.Length; i++)
                {
                    var t = Math.Clamp(core is null ? inside[i] / width : 1 - (core[i] / width), 0, 1);
                    mask.Alpha[i] *= 1 - ((1 - t) * (1 - t));
                }
            }
        }
        if (fx.DirectionalFeather is { } directional)
        {
            var toFrame = Invert(frame.ToUser);
            var bounds = frame.Bounds;
            static float Rise(double distance, double width)
            {
                var t = width <= 0 ? 1 : Math.Clamp(distance / width, 0, 1);
                return (float)(t * t);
            }
            for (var y = 0; y < mask.Height; y++)
            {
                for (var x = 0; x < mask.Width; x++)
                {
                    var point = toFrame.Apply(new Point(mask.X + ((x + 0.5) / mask.Scale), mask.Y + ((y + 0.5) / mask.Scale)));
                    var factor = Math.Min(
                        Math.Min(Rise(point.X - bounds.Left, directional.Left), Rise(bounds.Right - point.X, directional.Right)),
                        Math.Min(Rise(point.Y - bounds.Top, directional.Top), Rise(bounds.Bottom - point.Y, directional.Bottom)));
                    mask.Alpha[(y * mask.Width) + x] *= factor;
                }
            }
        }
        return mask;
    }

    /// <summary>A gradient feather's opacity stops as a DeviceGray shading (white is opaque).</summary>
    private static GradientShading FadeShading(GradientFeather fade) =>
        GradientShading.From(new ResolvedGradient(fade.Type, fade.Stops
            .Select(stop => new ResolvedGradientStop(new ResolvedColor(ColorSpaceKind.Gray, [Math.Clamp(stop.Opacity, 0, 1)]), stop.Location, stop.Midpoint, null))
            .ToList()));

    /// <summary>
    /// Where a gradient feather lies: like a gradient fill (<see cref="GradientSpace"/>). A radial one without a length
    /// is an ellipse of the item's proportions whose horizontal radius is half the larger side (InDesign's mask for the
    /// 93 × 130 pt rectangles of 04-fx-feathers-other p4 has radii in the ratio 93 : 130).
    /// </summary>
    private static CoreIdml.Matrix FadeSpace(GradientFeather fade, EffectFrame frame)
    {
        var bounds = frame.Bounds;
        var space = GradientSpace(fade.Type, fade.Start, fade.Length, fade.Angle, bounds);
        if (fade is { Type: GradientType.Radial, Length: <= 0 } && bounds.Width > 0)
        {
            var aspect = bounds.Height / bounds.Width;
            space = space with { C = space.C * aspect, D = space.D * aspect };
        }
        return space.Then(frame.ToUser);
    }

    /// <summary>Where an item's own feathers are measured: its path's bounds through its transform (a group: its box).</summary>
    private EffectFrame ObjectFrame(PageItem item, string pageName, MasterSpread? master) => item is Group
        ? new EffectFrame(item.SpreadBounds, CoreIdml.Matrix.Identity)
        : new EffectFrame(FrameBounds(item, SizeKey(item, pageName, master)), item.SpreadTransform);

    /// <summary>The outline of an item for its object-level effects, in the space it is drawn in (a group: its children).</summary>
    private EffectShape ObjectShape(PageItem item, string pageName, MasterSpread? master)
    {
        if (item is Group group)
        {
            var shape = new EffectShape();
            foreach (var child in group.Items.Where(child => !IsHidden(child)))
            {
                shape.Add(ObjectShape(child, pageName, master));
            }
            return shape;
        }
        return PartShape(item, SizeKey(item, pageName, master), EffectTarget.Object, item.SpreadTransform);
    }

    /// <summary>
    /// The outline of an item's fill, content, stroke or all of them (<see cref="EffectTarget.Object"/>), through
    /// <paramref name="toUser"/>: the filled path for a fill or a placed graphic, the stroke band for a stroke. Text is
    /// left out (<see cref="EffectShape.LeavesOutText"/>).
    /// </summary>
    private EffectShape PartShape(PageItem item, string sizeKey, EffectTarget target, CoreIdml.Matrix toUser)
    {
        var shape = new EffectShape();
        var element = item.Element;
        var contours = FrameContours(item, sizeKey);
        var bounds = FrameBounds(item, sizeKey);
        if (contours.Count == 0)
        {
            return shape;
        }
        var drawn = DrawnContours(item, contours, bounds);
        var closed = contours.All(contour => !contour.IsOpen);
        var area = closed ? new FilledArea(Outlines(drawn, toUser, close: false), contours.Count > 1) : null;
        var any = target == EffectTarget.Object;
        if (area is not null && (any || target == EffectTarget.Fill) && resolver.Item(element, "FillColor") is { } fill && fill != "Swatch/None")
        {
            shape.Fills.Add(area);
        }
        if (any || target == EffectTarget.Content)
        {
            var hasGraphic = item is GraphicFrame { Graphic: not null } || element.Elements().Any(child => NestedItem(item, child) is not null);
            if (area is not null && hasGraphic)
            {
                shape.Fills.Add(area);
            }
            shape.LeavesOutText = item is TextFrame;
        }
        var weight = Values.Number(resolver.Item(element, "StrokeWeight"), 0);
        if ((any || target == EffectTarget.Stroke) && weight > 0 && resolver.Item(element, "StrokeColor") is { } stroke && stroke != "Swatch/None")
        {
            var alignment = closed ? resolver.Item(element, "StrokeAlignment") ?? "CenterAlignment" : "CenterAlignment";
            var (half, side) = alignment switch
            {
                "InsideAlignment" => (weight, 1),
                "OutsideAlignment" => (weight, -1),
                _ => (weight / 2, 0),
            };
            shape.Strokes.Add(new StrokeBand(Outlines(drawn, toUser, close: closed), half * MatrixScale(toUser), side, area));
        }
        return shape;
    }

    /// <summary>
    /// The box an item's drawing stays in, in the space it is drawn in, or null when it is not known (text, which can
    /// hang out of its frame, and open paths, which can carry arrowheads): its path's box through its transform, plus
    /// the stroke's reach.
    /// </summary>
    private Rect? ObjectExtent(PageItem item, string pageName, MasterSpread? master)
    {
        if (item is Group group)
        {
            Rect? union = null;
            foreach (var child in group.Items.Where(child => !IsHidden(child)))
            {
                if (ObjectExtent(child, pageName, master) is not { } box)
                {
                    return null;
                }
                union = union is { } known ? Rect.FromEdges(Math.Min(known.Left, box.Left), Math.Min(known.Top, box.Top), Math.Max(known.Right, box.Right), Math.Max(known.Bottom, box.Bottom)) : box;
            }
            return union;
        }
        var sizeKey = SizeKey(item, pageName, master);
        var contours = FrameContours(item, sizeKey);
        if (item is TextFrame || contours.Count == 0 || contours.Any(contour => contour.IsOpen))
        {
            return null;
        }
        var transform = item.SpreadTransform;
        return Transformed(FrameBounds(item, sizeKey), transform).Inflate((StrokeReach(item.Element) * MatrixScale(transform)) + 1);
    }

    /// <summary>How far a stroke can reach outside its path: the weight, times half the miter limit for miter joins.</summary>
    private double StrokeReach(XElement element)
    {
        var weight = Values.Number(resolver.Item(element, "StrokeWeight"), 0);
        return weight * Math.Max(1, Values.Number(resolver.Item(element, "MiterLimit"), 4) / 2);
    }

    private static double MatrixScale(CoreIdml.Matrix m) => Math.Sqrt(Math.Abs((m.A * m.D) - (m.B * m.C)));

    /// <summary>
    /// Contours flattened into polygons through <paramref name="matrix"/>; with <paramref name="close"/> a closed
    /// contour repeats its first point (a polyline for a stroke).
    /// </summary>
    private static List<Point[]> Outlines(IReadOnlyList<PathContour> contours, CoreIdml.Matrix matrix, bool close)
    {
        var outlines = new List<Point[]>(contours.Count);
        foreach (var contour in contours)
        {
            var points = contour.Points;
            if (points.Count == 0)
            {
                continue;
            }
            var outline = new List<Point> { matrix.Apply(points[0].Anchor) };
            var count = contour.IsOpen ? points.Count - 1 : points.Count;
            for (var i = 0; i < count; i++)
            {
                var from = points[i];
                var to = points[(i + 1) % points.Count];
                if (from.RightDirection == from.Anchor && to.LeftDirection == to.Anchor)
                {
                    outline.Add(matrix.Apply(to.Anchor));
                    continue;
                }
                var (p0, p1, p2, p3) = (from.Anchor, from.RightDirection, to.LeftDirection, to.Anchor);
                var length = Distance(p0, p1) + Distance(p1, p2) + Distance(p2, p3);
                var steps = Math.Clamp((int)Math.Ceiling(Math.Sqrt(length) * 2), 2, 64);
                for (var step = 1; step <= steps; step++)
                {
                    var t = (double)step / steps;
                    var u = 1 - t;
                    var a = u * u * u;
                    var b = 3 * u * u * t;
                    var c = 3 * u * t * t;
                    var d = t * t * t;
                    outline.Add(matrix.Apply(new Point((a * p0.X) + (b * p1.X) + (c * p2.X) + (d * p3.X), (a * p0.Y) + (b * p1.Y) + (c * p2.Y) + (d * p3.Y))));
                }
            }
            if (!contour.IsOpen && outline.Count > 1 && outline[^1] == outline[0])
            {
                outline.RemoveAt(outline.Count - 1);
            }
            if (close && !contour.IsOpen)
            {
                outline.Add(outline[0]);
            }
            outlines.Add([.. outline]);
        }
        return outlines;

        static double Distance(Point a, Point b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Y - b.Y) * (a.Y - b.Y)));
    }
}

/// <summary>Where an item's directional and gradient feathers are measured: bounds in its coordinates and the matrix to the user space.</summary>
internal readonly record struct EffectFrame(Rect Bounds, CoreIdml.Matrix ToUser);
