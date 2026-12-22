// Licensed to the Apache Software Foundation (ASF) under one or more
// contributor license agreements.  See the NOTICE file distributed with
// this work for additional information regarding copyright ownership.
// The ASF licenses this file to You under the Apache License, Version 2.0
// (the "License"); you may not use this file except in compliance with
// the License.  You may obtain a copy of the License at
//
//      http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Fop.Colors;

namespace Fop.Svg;

/// <summary>
/// A pragmatic SVG parser that flattens a (static) SVG document into renderer-neutral
/// <see cref="SvgGraphic"/> primitives. It supports the common static-graphics subset: the basic
/// shapes (<c>rect</c>, <c>circle</c>, <c>ellipse</c>, <c>line</c>, <c>polyline</c>, <c>polygon</c>),
/// <c>path</c> (all commands, arcs converted to Beziers), grouping (<c>g</c>/<c>svg</c>/<c>a</c>) with
/// <c>transform</c>, presentation attributes (and the <c>style</c> attribute) for fill/stroke/opacity,
/// <c>clip-path</c>, <c>pattern</c> fills (repeated as shapes), embedded <c>image</c>s and <c>text</c>
/// with its transform and <c>textLength</c>. A gradient paints as the mean colour of its stops.
/// Animation, scripting, filters, masks and <c>&lt;use&gt;</c> references are not modelled (their
/// elements are skipped).
/// </summary>
public static class SvgParser
{
    /// <summary>The SVG namespace URI.</summary>
    public const string SvgNamespace = "http://www.w3.org/2000/svg";

    private const string XLinkNamespace = "http://www.w3.org/1999/xlink";

    /// <summary>How deep elements may nest; anything deeper is not painted.</summary>
    private const int MaxDepth = 200;

    /// <summary>How many path segments one pattern fill may expand to before it paints as a solid colour.</summary>
    private const int MaxPatternSegments = 100_000;

    /// <summary>How many images one pattern fill may expand to.</summary>
    private const int MaxPatternImages = 2_000;

    /// <summary>Parses an SVG document from its XML text.</summary>
    public static SvgGraphic Parse(string svgXml)
    {
        ArgumentNullException.ThrowIfNull(svgXml);
        using var text = new StringReader(svgXml);
        return Parse(settings => XmlReader.Create(text, settings));
    }

    /// <summary>Parses an SVG document from its encoded bytes, honouring the declared encoding.</summary>
    public static SvgGraphic Parse(Stream svg)
    {
        ArgumentNullException.ThrowIfNull(svg);
        return Parse(settings => XmlReader.Create(svg, settings));
    }

    private static SvgGraphic Parse(Func<XmlReaderSettings, XmlReader> open)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            MaxCharactersFromEntities = 1024,
        };
        using XmlReader reader = open(settings);
        XDocument doc = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        return Parse(doc.Root ?? throw new InvalidOperationException("SVG document has no root element."));
    }

    /// <summary>Parses an SVG document from its already-parsed root <c>&lt;svg&gt;</c> element.</summary>
    public static SvgGraphic Parse(XElement svg)
    {
        ArgumentNullException.ThrowIfNull(svg);

        // viewBox: "min-x min-y width height".
        double vbX = 0, vbY = 0, vbW = 0, vbH = 0;
        bool hasViewBox = false;
        string? vb = Attr(svg, "viewBox");
        if (vb is not null)
        {
            double[] nums = ParseNumberList(vb);
            if (nums.Length == 4)
            {
                vbX = nums[0]; vbY = nums[1]; vbW = nums[2]; vbH = nums[3];
                hasViewBox = true;
            }
        }

        // Intrinsic size from width/height (points), falling back to the viewBox extent.
        double? wAttr = ParseRootLength(Attr(svg, "width"));
        double? hAttr = ParseRootLength(Attr(svg, "height"));
        double intrinsicW = wAttr ?? (hasViewBox ? vbW : 0);
        double intrinsicH = hAttr ?? (hasViewBox ? vbH : 0);

        if (!hasViewBox)
        {
            // No viewBox: the user space IS the intrinsic pixel/point space.
            vbX = 0; vbY = 0;
            vbW = intrinsicW > 0 ? intrinsicW : 100;
            vbH = intrinsicH > 0 ? intrinsicH : 100;
        }

        if (intrinsicW <= 0) { intrinsicW = vbW; }
        if (intrinsicH <= 0) { intrinsicH = vbH; }

        SvgAspectRatio aspect = SvgAspectRatio.Parse(Attr(svg, "preserveAspectRatio"));

        var scene = new Scene(svg);
        Walk(svg, SvgMatrix.Identity, Style.Initial, scene, depth: 0);

        return new SvgGraphic(intrinsicW, intrinsicH, vbX, vbY, vbW, vbH, aspect, scene.Items);
    }

    /// <summary>What a walk collects, and the elements that "#id" references resolve against.</summary>
    private sealed class Scene
    {
        private readonly Dictionary<string, XElement> byId = new(StringComparer.Ordinal);

        public Scene(XElement root)
        {
            foreach (XElement el in root.DescendantsAndSelf())
            {
                if (el.Attribute("id") is { } id)
                {
                    byId.TryAdd(id.Value, el);
                }
            }
        }

        private Scene(Scene parent, bool inPattern, bool inClip)
        {
            byId = parent.byId;
            InPattern = parent.InPattern || inPattern;
            InClip = parent.InClip || inClip;
        }

        public List<SvgItem> Items { get; } = [];

        /// <summary>Inside a pattern, fills may not be patterns; that also ends a reference cycle.</summary>
        public bool InPattern { get; }

        /// <summary>Inside a clip outline, clips are not followed; that also ends a reference cycle.</summary>
        public bool InClip { get; }

        public Scene ForPattern() => new(this, inPattern: true, inClip: false);

        public Scene ForClip() => new(this, inPattern: false, inClip: true);

        public XElement? Find(string? id) => id is not null && byId.TryGetValue(id, out XElement? el) ? el : null;
    }

    private static void Walk(XElement el, SvgMatrix ctm, Style style, Scene scene, int depth)
    {
        if (depth > MaxDepth || Attr(el, "display")?.Trim() == "none")
        {
            return;
        }

        SvgMatrix local = ctm;
        string? transform = Attr(el, "transform");
        if (transform is not null)
        {
            local = ctm.Multiply(SvgTransform.Parse(transform));
        }

        Style s = style.With(el);
        if (!scene.InClip && ReferenceId(Attr(el, "clip-path")) is { } clipId && scene.Find(clipId) is { } clipPath)
        {
            s = s with { Clips = [.. s.Clips, ClipOf(clipPath, local, scene)] };
        }

        switch (el.Name.LocalName)
        {
            case "g":
            case "svg":
            case "a":
            case "switch":
                foreach (XElement child in el.Elements())
                {
                    Walk(child, local, s, scene, depth + 1);
                }

                break;

            case "rect":
                EmitRect(el, local, s, scene);
                break;

            case "circle":
                EmitEllipse(Num(el, "cx"), Num(el, "cy"), Num(el, "r"), Num(el, "r"), local, s, scene);
                break;

            case "ellipse":
                EmitEllipse(Num(el, "cx"), Num(el, "cy"), Num(el, "rx"), Num(el, "ry"), local, s, scene);
                break;

            case "line":
                EmitLine(el, local, s, scene);
                break;

            case "polyline":
                EmitPoly(el, local, s, scene, close: false);
                break;

            case "polygon":
                EmitPoly(el, local, s, scene, close: true);
                break;

            case "path":
                EmitPath(el, local, s, scene);
                break;

            case "text":
                EmitText(el, local, s, scene);
                break;

            case "image":
                EmitImage(el, local, s, scene);
                break;

            // defs/symbol/clipPath/pattern/mask/title/desc/metadata/style/use and unknown: not rendered here.
            default:
                break;
        }
    }

    private static void EmitRect(XElement el, SvgMatrix ctm, Style s, Scene scene)
    {
        double x = Num(el, "x"), y = Num(el, "y");
        double w = Num(el, "width"), h = Num(el, "height");
        if (w <= 0 || h <= 0)
        {
            return;
        }

        double rx = NumOpt(el, "rx") ?? NumOpt(el, "ry") ?? 0;
        double ry = NumOpt(el, "ry") ?? NumOpt(el, "rx") ?? 0;
        rx = Math.Min(rx, w / 2);
        ry = Math.Min(ry, h / 2);

        var local = new List<SvgPathSegment>();
        if (rx > 0 && ry > 0)
        {
            // Rounded rectangle: corners as quarter-ellipse cubic Beziers (k = 0.5523).
            double kx = rx * 0.5522847498, ky = ry * 0.5522847498;
            local.Add(new SvgPathSegment(SvgVerb.MoveTo, x + rx, y));
            local.Add(new SvgPathSegment(SvgVerb.LineTo, x + w - rx, y));
            local.Add(new SvgPathSegment(SvgVerb.CubicTo, x + w - rx + kx, y, x + w, y + ry - ky, x + w, y + ry));
            local.Add(new SvgPathSegment(SvgVerb.LineTo, x + w, y + h - ry));
            local.Add(new SvgPathSegment(SvgVerb.CubicTo, x + w, y + h - ry + ky, x + w - rx + kx, y + h, x + w - rx, y + h));
            local.Add(new SvgPathSegment(SvgVerb.LineTo, x + rx, y + h));
            local.Add(new SvgPathSegment(SvgVerb.CubicTo, x + rx - kx, y + h, x, y + h - ry + ky, x, y + h - ry));
            local.Add(new SvgPathSegment(SvgVerb.LineTo, x, y + ry));
            local.Add(new SvgPathSegment(SvgVerb.CubicTo, x, y + ry - ky, x + rx - kx, y, x + rx, y));
            local.Add(new SvgPathSegment(SvgVerb.Close));
        }
        else
        {
            local.Add(new SvgPathSegment(SvgVerb.MoveTo, x, y));
            local.Add(new SvgPathSegment(SvgVerb.LineTo, x + w, y));
            local.Add(new SvgPathSegment(SvgVerb.LineTo, x + w, y + h));
            local.Add(new SvgPathSegment(SvgVerb.LineTo, x, y + h));
            local.Add(new SvgPathSegment(SvgVerb.Close));
        }

        AddShape(scene, local, ctm, s, fillable: true);
    }

    private static void EmitEllipse(double cx, double cy, double rx, double ry,
        SvgMatrix ctm, Style s, Scene scene)
    {
        if (rx <= 0 || ry <= 0)
        {
            return;
        }

        double kx = rx * 0.5522847498, ky = ry * 0.5522847498;
        var local = new List<SvgPathSegment>
        {
            new(SvgVerb.MoveTo, cx + rx, cy),
            new(SvgVerb.CubicTo, cx + rx, cy + ky, cx + kx, cy + ry, cx, cy + ry),
            new(SvgVerb.CubicTo, cx - kx, cy + ry, cx - rx, cy + ky, cx - rx, cy),
            new(SvgVerb.CubicTo, cx - rx, cy - ky, cx - kx, cy - ry, cx, cy - ry),
            new(SvgVerb.CubicTo, cx + kx, cy - ry, cx + rx, cy - ky, cx + rx, cy),
            new(SvgVerb.Close),
        };
        AddShape(scene, local, ctm, s, fillable: true);
    }

    private static void EmitLine(XElement el, SvgMatrix ctm, Style s, Scene scene)
    {
        var local = new List<SvgPathSegment>
        {
            new(SvgVerb.MoveTo, Num(el, "x1"), Num(el, "y1")),
            new(SvgVerb.LineTo, Num(el, "x2"), Num(el, "y2")),
        };
        AddShape(scene, local, ctm, s, fillable: false);
    }

    private static void EmitPoly(XElement el, SvgMatrix ctm, Style s, Scene scene, bool close)
    {
        double[] pts = ParseNumberList(Attr(el, "points") ?? string.Empty);
        if (pts.Length < 4)
        {
            return;
        }

        var local = new List<SvgPathSegment> { new(SvgVerb.MoveTo, pts[0], pts[1]) };
        for (int i = 2; i + 1 < pts.Length; i += 2)
        {
            local.Add(new SvgPathSegment(SvgVerb.LineTo, pts[i], pts[i + 1]));
        }

        if (close)
        {
            local.Add(new SvgPathSegment(SvgVerb.Close));
        }

        AddShape(scene, local, ctm, s, fillable: true);
    }

    private static void EmitPath(XElement el, SvgMatrix ctm, Style s, Scene scene)
    {
        string? d = Attr(el, "d");
        if (string.IsNullOrWhiteSpace(d))
        {
            return;
        }

        List<SvgPathSegment> local = SvgPathData.Parse(d);
        if (local.Count > 0)
        {
            AddShape(scene, local, ctm, s, fillable: true);
        }
    }

    private static void EmitImage(XElement el, SvgMatrix ctm, Style s, Scene scene)
    {
        double width = Num(el, "width"), height = Num(el, "height");
        string? href = el.Attribute("href")?.Value ?? el.Attribute(XName.Get("href", XLinkNamespace))?.Value;
        if (width <= 0 || height <= 0 || string.IsNullOrWhiteSpace(href))
        {
            return;
        }

        SvgMatrix matrix = ctm.Multiply(SvgMatrix.Translate(Num(el, "x"), Num(el, "y")));
        scene.Items.Add(new SvgImage(href.Trim(), matrix, width, height,
            SvgAspectRatio.Parse(Attr(el, "preserveAspectRatio"))) { Clips = s.Clips });
    }

    /// <summary>
    /// The outline of a <c>clipPath</c> element, the union of its shapes, in the user space of the
    /// element that references it. <c>objectBoundingBox</c> units are not modelled.
    /// </summary>
    private static SvgClip ClipOf(XElement clipPath, SvgMatrix ctm, Scene scene)
    {
        Scene content = scene.ForClip();
        SvgMatrix local = Attr(clipPath, "transform") is { } t ? ctm.Multiply(SvgTransform.Parse(t)) : ctm;
        bool evenOdd = false;
        foreach (XElement child in clipPath.Elements())
        {
            // Every shape counts whatever its paint, so each is walked as if filled.
            Walk(child, local, Style.Initial with { ForceFill = true }, content, depth: MaxDepth);
            evenOdd |= Attr(child, "clip-rule")?.Trim() == "evenodd";
        }

        return new SvgClip([.. content.Items.OfType<SvgShape>().SelectMany(shape => shape.Segments)], evenOdd);
    }

    /// <summary>The id of a <c>url(#id)</c> reference, or <c>null</c> when the value is not one.</summary>
    private static string? ReferenceId(string? value)
    {
        if (value is null || !value.AsSpan().TrimStart().StartsWith("url(", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        int open = value.IndexOf('(');
        int close = value.IndexOf(')', open);
        string target = value[(open + 1)..(close < 0 ? value.Length : close)].Trim().Trim('\'', '"');
        return target.StartsWith('#') ? target[1..] : null;
    }

    /// <summary>
    /// Paints <paramref name="outline"/> with a <c>pattern</c>: the pattern's shapes are repeated over the
    /// outline's bounds and clipped to it. Tile overflow is not clipped, so a pattern whose content leaves
    /// its tile overlaps its neighbours. Returns <c>false</c> when the pattern cannot be repeated (no
    /// size, or too many tiles).
    /// </summary>
    private static bool EmitPattern(XElement pattern, List<SvgPathSegment> outline, SvgMatrix ctm, Style s,
        Scene scene)
    {
        double w = Num(pattern, "width"), h = Num(pattern, "height");
        if (w <= 0 || h <= 0)
        {
            return false;
        }

        // Bounds of the shape, by its control points.
        var points = outline.SelectMany(Points).ToList();
        if (points.Count == 0)
        {
            return false;
        }

        double minX = points.Min(p => p.X), maxX = points.Max(p => p.X);
        double minY = points.Min(p => p.Y), maxY = points.Max(p => p.Y);

        double x = Num(pattern, "x"), y = Num(pattern, "y");
        if (Attr(pattern, "patternUnits")?.Trim() != "userSpaceOnUse")
        {
            // The default units are fractions of the shape's bounding box.
            x = minX + x * (maxX - minX);
            y = minY + y * (maxY - minY);
            w *= maxX - minX;
            h *= maxY - minY;
        }

        SvgMatrix toUser = Attr(pattern, "patternTransform") is { } t ? SvgTransform.Parse(t) : SvgMatrix.Identity;
        double det = toUser.A * toUser.D - toUser.B * toUser.C;
        if (Math.Abs(det) < 1e-12 || w <= 0 || h <= 0)
        {
            return false;
        }

        // The tiles that reach the shape: its corners in pattern space, in units of a tile.
        double i0 = double.MaxValue, i1 = double.MinValue, j0 = double.MaxValue, j1 = double.MinValue;
        foreach ((double ux, double uy) in new[] { (minX, minY), (maxX, minY), (minX, maxY), (maxX, maxY) })
        {
            double dx = ux - toUser.E, dy = uy - toUser.F;
            double px = ((toUser.D * dx - toUser.C * dy) / det - x) / w;
            double py = ((toUser.A * dy - toUser.B * dx) / det - y) / h;
            i0 = Math.Min(i0, px);
            i1 = Math.Max(i1, px);
            j0 = Math.Min(j0, py);
            j1 = Math.Max(j1, py);
        }

        (i0, i1, j0, j1) = (Math.Floor(i0), Math.Floor(i1), Math.Floor(j0), Math.Floor(j1));
        double tiles = (i1 - i0 + 1) * (j1 - j0 + 1);

        Scene tile = scene.ForPattern();
        SvgMatrix content = ctm.Multiply(toUser);
        foreach (XElement child in pattern.Elements())
        {
            Walk(child, content, Style.Initial.With(pattern), tile, depth: 0);
        }

        int segments = tile.Items.OfType<SvgShape>().Sum(shape => shape.Segments.Count);
        int images = tile.Items.OfType<SvgImage>().Count();
        if (!(tiles * segments <= MaxPatternSegments && tiles * images <= MaxPatternImages))
        {
            return false;
        }

        IReadOnlyList<SvgClip> clips =
            [.. s.Clips, new SvgClip([.. outline.Select(seg => TransformSegment(seg, ctm))], s.EvenOdd)];

        foreach (SvgItem item in tile.Items)
        {
            // One path holds every repeat of a shape, so a hatch stays one object however many lines it has.
            var repeated = new List<SvgPathSegment>();
            for (double j = j0; j <= j1; j++)
            {
                for (double i = i0; i <= i1; i++)
                {
                    var (ox, oy) = content.ApplyVector(i * w, j * h);
                    SvgMatrix shift = SvgMatrix.Translate(ox, oy);
                    if (item is SvgShape shape)
                    {
                        repeated.AddRange(shape.Segments.Select(seg => TransformSegment(seg, shift)));
                    }
                    else if (item is SvgImage image)
                    {
                        scene.Items.Add(image with { Matrix = shift.Multiply(image.Matrix), Clips = clips });
                    }
                }
            }

            if (item is SvgShape source)
            {
                scene.Items.Add(source with { Segments = repeated, Clips = clips });
            }
        }

        return true;
    }

    private static IEnumerable<(double X, double Y)> Points(SvgPathSegment s)
    {
        if (s.Verb != SvgVerb.Close)
        {
            yield return (s.X0, s.Y0);
        }

        if (s.Verb is SvgVerb.QuadTo or SvgVerb.CubicTo)
        {
            yield return (s.X1, s.Y1);
        }

        if (s.Verb == SvgVerb.CubicTo)
        {
            yield return (s.X2, s.Y2);
        }
    }

    /// <summary>
    /// The one colour that stands in for a paint server: the mean of a gradient's stops, or of the colours a
    /// pattern paints with. <c>null</c> when it has none.
    /// </summary>
    private static FopColor? MeanColor(XElement server, Scene scene)
    {
        var colors = new List<FopColor>();
        if (server.Name.LocalName == "pattern")
        {
            if (scene.InPattern)
            {
                return null;
            }

            Scene tile = scene.ForPattern();
            foreach (XElement child in server.Elements())
            {
                Walk(child, SvgMatrix.Identity, Style.Initial.With(server), tile, depth: 0);
            }

            colors.AddRange(tile.Items.OfType<SvgShape>().Select(shape => shape.Fill ?? shape.Stroke).OfType<FopColor>());
        }
        else
        {
            // A gradient may take its stops from another one; the bound stops a reference cycle.
            XElement? gradient = server;
            for (int hop = 0; gradient is not null && hop < 8 && colors.Count == 0; hop++)
            {
                foreach (XElement stop in gradient.Elements().Where(e => e.Name.LocalName == "stop"))
                {
                    if (Style.ParsePaint(Attr(stop, "stop-color") ?? "black", FopColor.FromRgb(0, 0, 0)) is { } color)
                    {
                        colors.Add(color);
                    }
                }

                string? href = gradient.Attribute("href")?.Value
                    ?? gradient.Attribute(XName.Get("href", XLinkNamespace))?.Value;
                gradient = scene.Find(href?.TrimStart('#'));
            }
        }

        return colors.Count == 0
            ? null
            : FopColor.FromRgb(
                (int)colors.Average(c => c.Red), (int)colors.Average(c => c.Green), (int)colors.Average(c => c.Blue));
    }

    private static void EmitText(XElement el, SvgMatrix ctm, Style s, Scene scene)
    {
        // Concatenate the element's text and any tspan text (positions on tspan are not modelled).
        string text = string.Concat(el.DescendantNodes().OfType<XText>().Select(t => t.Value));
        bool preserve = el.AncestorsAndSelf()
            .Select(e => e.Attribute(XNamespace.Xml + "space")?.Value)
            .FirstOrDefault(v => v is not null) == "preserve";
        text = preserve
            ? text.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ').Replace('\t', ' ')
            : CollapseWhitespace(text);
        double scale = ctm.MeanScale;
        if (text.Length == 0 || scale <= 0 || s.ForceFill)
        {
            return;
        }

        var (x, y) = ctm.Apply(Num(el, "x"), Num(el, "y"));
        FopColor fill = s.Fill ?? FopColor.FromRgb(0, 0, 0);
        double fontSize = s.FontSize * scale;
        scene.Items.Add(new SvgTextItem(x, y, text, s.FontFamily, fontSize, fill, s.Bold, s.Italic, s.TextAnchor)
        {
            Clips = s.Clips,
            Transform = new SvgMatrix(ctm.A / scale, ctm.B / scale, ctm.C / scale, ctm.D / scale, 0, 0),
            TextLength = NumOpt(el, "textLength") is double length and > 0 ? length * scale : null,
            StretchGlyphs = Attr(el, "lengthAdjust")?.Trim() == "spacingAndGlyphs",
        });
    }

    private static void AddShape(Scene scene, List<SvgPathSegment> local, SvgMatrix ctm,
        Style s, bool fillable)
    {
        var transformed = new List<SvgPathSegment>(local.Count);
        foreach (SvgPathSegment seg in local)
        {
            transformed.Add(TransformSegment(seg, ctm));
        }

        FopColor? fill = fillable ? s.Fill : null;
        FopColor? stroke = s.Stroke;
        if (s.ForceFill)
        {
            fill = FopColor.FromRgb(0, 0, 0);
        }
        else if (fillable && scene.Find(s.FillServer) is { } server)
        {
            bool painted = server.Name.LocalName == "pattern" && !scene.InPattern
                && EmitPattern(server, local, ctm, s, scene);
            fill = painted ? null : MeanColor(server, scene);
        }

        if (stroke is null && !s.ForceFill && scene.Find(s.StrokeServer) is { } strokeServer)
        {
            stroke = MeanColor(strokeServer, scene);
        }

        if (fill is null && stroke is null)
        {
            return; // invisible
        }

        double scale = ctm.MeanScale;
        double strokeWidth = stroke is not null ? s.StrokeWidth * scale : 0;
        scene.Items.Add(new SvgShape(transformed, fill, stroke, strokeWidth)
        {
            Clips = s.Clips,
            EvenOdd = s.EvenOdd,
            Dashes = s.Dashes.Count == 0 ? s.Dashes : [.. s.Dashes.Select(d => d * scale)],
            DashOffset = s.DashOffset * scale,
            Cap = s.Cap,
            Join = s.Join,
            MiterLimit = s.MiterLimit,
        });
    }

    private static SvgPathSegment TransformSegment(SvgPathSegment seg, SvgMatrix m)
    {
        switch (seg.Verb)
        {
            case SvgVerb.MoveTo:
            case SvgVerb.LineTo:
            {
                var (x, y) = m.Apply(seg.X0, seg.Y0);
                return seg with { X0 = x, Y0 = y };
            }

            case SvgVerb.QuadTo:
            {
                var (cx, cy) = m.Apply(seg.X0, seg.Y0);
                var (x, y) = m.Apply(seg.X1, seg.Y1);
                return seg with { X0 = cx, Y0 = cy, X1 = x, Y1 = y };
            }

            case SvgVerb.CubicTo:
            {
                var (c1x, c1y) = m.Apply(seg.X0, seg.Y0);
                var (c2x, c2y) = m.Apply(seg.X1, seg.Y1);
                var (x, y) = m.Apply(seg.X2, seg.Y2);
                return seg with { X0 = c1x, Y0 = c1y, X1 = c2x, Y1 = c2y, X2 = x, Y2 = y };
            }

            default:
                return seg;
        }
    }

    // ---- Attribute / value helpers -----------------------------------------------------------

    /// <summary>
    /// Returns the value of a presentation attribute, preferring an inline <c>style</c> declaration
    /// (which has higher priority in SVG) over a like-named XML attribute.
    /// </summary>
    internal static string? Attr(XElement el, string name)
    {
        string? styleVal = StyleLookup(el, name);
        if (styleVal is not null)
        {
            return styleVal;
        }

        return el.Attribute(name)?.Value;
    }

    private static string? StyleLookup(XElement el, string name)
    {
        string? style = el.Attribute("style")?.Value;
        if (string.IsNullOrEmpty(style))
        {
            return null;
        }

        foreach (string decl in style.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int colon = decl.IndexOf(':');
            if (colon > 0)
            {
                string prop = decl[..colon].Trim();
                if (prop.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    return decl[(colon + 1)..].Trim();
                }
            }
        }

        return null;
    }

    private static double Num(XElement el, string name) => NumOpt(el, name) ?? 0;

    private static double? NumOpt(XElement el, string name) => ParseLength(Attr(el, name));

    /// <summary>Parses a coordinate/length value, ignoring any unit suffix (treated as user units).</summary>
    internal static double? ParseLength(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        string t = value.Trim();
        int i = 0;
        if (i < t.Length && (t[i] == '+' || t[i] == '-'))
        {
            i++;
        }

        bool dot = false;
        while (i < t.Length && (char.IsDigit(t[i]) || (t[i] == '.' && !dot)))
        {
            if (t[i] == '.')
            {
                dot = true;
            }

            i++;
        }

        if (i < t.Length && (t[i] == 'e' || t[i] == 'E'))
        {
            i++;
            if (i < t.Length && (t[i] == '+' || t[i] == '-'))
            {
                i++;
            }

            while (i < t.Length && char.IsDigit(t[i]))
            {
                i++;
            }
        }

        return double.TryParse(t.AsSpan(0, i), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : null;
    }

    /// <summary>Parses a root <c>width</c>/<c>height</c> value with units into points.</summary>
    private static double? ParseRootLength(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Contains('%'))
        {
            return null;
        }

        double? n = ParseLength(value);
        if (n is null)
        {
            return null;
        }

        string unit = new string(value.Trim().Where(char.IsLetter).ToArray()).ToLowerInvariant();
        return unit switch
        {
            "in" => n * 72,
            "cm" => n * 72 / 2.54,
            "mm" => n * 72 / 25.4,
            "pc" => n * 12,
            "pt" => n,
            _ => n, // px / unitless: treat as points (1px == 1pt at 72dpi, matching FoLength)
        };
    }

    internal static double[] ParseNumberList(string s)
    {
        var list = new List<double>();
        int i = 0;
        while (i < s.Length)
        {
            while (i < s.Length && (char.IsWhiteSpace(s[i]) || s[i] == ','))
            {
                i++;
            }

            int start = i;
            if (i < s.Length && (s[i] == '+' || s[i] == '-'))
            {
                i++;
            }

            bool dot = false;
            while (i < s.Length && (char.IsDigit(s[i]) || (s[i] == '.' && !dot)))
            {
                if (s[i] == '.')
                {
                    dot = true;
                }

                i++;
            }

            if (i < s.Length && (s[i] == 'e' || s[i] == 'E'))
            {
                i++;
                if (i < s.Length && (s[i] == '+' || s[i] == '-'))
                {
                    i++;
                }

                while (i < s.Length && char.IsDigit(s[i]))
                {
                    i++;
                }
            }

            if (i > start && double.TryParse(s.AsSpan(start, i - start), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out double v))
            {
                list.Add(v);
            }
            else
            {
                i++; // skip a stray character
            }
        }

        return list.ToArray();
    }

    private static string CollapseWhitespace(string text)
    {
        var sb = new System.Text.StringBuilder(text.Length);
        bool lastSpace = false;
        foreach (char c in text)
        {
            bool space = c is ' ' or '\t' or '\r' or '\n';
            if (space)
            {
                if (!lastSpace && sb.Length > 0)
                {
                    sb.Append(' ');
                }

                lastSpace = true;
            }
            else
            {
                sb.Append(c);
                lastSpace = false;
            }
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// The resolved, inheritable presentation state for an element: fill/stroke paint, stroke width,
    /// opacities and font attributes. <see cref="With"/> returns a copy overridden by an element's own
    /// presentation attributes/style.
    /// </summary>
    private sealed record Style
    {
        public FopColor? Fill { get; init; }
        public FopColor? Stroke { get; init; }
        public double StrokeWidth { get; init; }
        public double FillOpacity { get; init; }
        public double StrokeOpacity { get; init; }
        public double Opacity { get; init; }
        public FopColor CurrentColor { get; init; } = FopColor.FromRgb(0, 0, 0);
        public string FontFamily { get; init; } = "sans-serif";
        public double FontSize { get; init; }
        public bool Bold { get; init; }
        public bool Italic { get; init; }
        public SvgTextAnchor TextAnchor { get; init; }
        public bool EvenOdd { get; init; }
        public IReadOnlyList<double> Dashes { get; init; } = [];
        public double DashOffset { get; init; }
        public SvgLineCap Cap { get; init; }
        public SvgLineJoin Join { get; init; }
        public double MiterLimit { get; init; } = 4;

        /// <summary>The clips in force: not a property in SVG, but it reaches every descendant like one.</summary>
        public IReadOnlyList<SvgClip> Clips { get; init; } = [];

        /// <summary>Emit every shape as filled: a clip outline counts whatever its paint.</summary>
        public bool ForceFill { get; init; }

        /// <summary>The id of the paint server the fill names, or <c>null</c>.</summary>
        public string? FillServer => ReferenceId(FillPaint);

        /// <summary>The id of the paint server the stroke names, or <c>null</c>.</summary>
        public string? StrokeServer => ReferenceId(StrokePaint);

        // The raw paint keywords are tracked so opacity changes on a descendant recompose the colour.
        private string FillPaint { get; init; } = "black";
        private string StrokePaint { get; init; } = "none";

        public static readonly Style Initial = new()
        {
            Fill = FopColor.FromRgb(0, 0, 0),
            Stroke = null,
            StrokeWidth = 1,
            FillOpacity = 1,
            StrokeOpacity = 1,
            Opacity = 1,
            CurrentColor = FopColor.FromRgb(0, 0, 0),
            FontFamily = "sans-serif",
            FontSize = 16,
            Bold = false,
            Italic = false,
            TextAnchor = SvgTextAnchor.Start,
            FillPaint = "black",
            StrokePaint = "none",
        };

        public Style With(XElement el)
        {
            Style s = this;

            string? color = Attr(el, "color");
            if (color is not null)
            {
                FopColor? c = ParsePaint(color, s.CurrentColor);
                if (c is not null)
                {
                    s = s with { CurrentColor = c };
                }
            }

            string? fillOpacity = Attr(el, "fill-opacity");
            if (fillOpacity is not null && ParseLength(fillOpacity) is double fo)
            {
                s = s with { FillOpacity = Math.Clamp(fo, 0, 1) };
            }

            string? strokeOpacity = Attr(el, "stroke-opacity");
            if (strokeOpacity is not null && ParseLength(strokeOpacity) is double so)
            {
                s = s with { StrokeOpacity = Math.Clamp(so, 0, 1) };
            }

            string? opacity = Attr(el, "opacity");
            if (opacity is not null && ParseLength(opacity) is double op)
            {
                s = s with { Opacity = Math.Clamp(op, 0, 1) };
            }

            string? fillPaint = Attr(el, "fill");
            if (fillPaint is not null)
            {
                s = s with { FillPaint = fillPaint };
            }

            string? strokePaint = Attr(el, "stroke");
            if (strokePaint is not null)
            {
                s = s with { StrokePaint = strokePaint };
            }

            string? sw = Attr(el, "stroke-width");
            if (sw is not null && ParseLength(sw) is double w)
            {
                s = s with { StrokeWidth = w };
            }

            if (Attr(el, "fill-rule") is { } rule)
            {
                s = s with { EvenOdd = rule.Trim() == "evenodd" };
            }

            if (Attr(el, "stroke-dasharray") is { } dashArray)
            {
                double[] dashes = ParseNumberList(dashArray);

                // An odd list repeats to an even one; no positive length at all means a solid line.
                bool solid = dashes.Any(d => d < 0) || !dashes.Any(d => d > 0);
                s = s with { Dashes = solid ? [] : dashes.Length % 2 == 0 ? dashes : [.. dashes, .. dashes] };
            }

            if (ParseLength(Attr(el, "stroke-dashoffset")) is double dashOffset)
            {
                s = s with { DashOffset = dashOffset };
            }

            if (Attr(el, "stroke-linecap") is { } cap)
            {
                s = s with
                {
                    Cap = cap.Trim() switch
                    {
                        "round" => SvgLineCap.Round,
                        "square" => SvgLineCap.Square,
                        _ => SvgLineCap.Butt,
                    },
                };
            }

            if (Attr(el, "stroke-linejoin") is { } join)
            {
                s = s with
                {
                    Join = join.Trim() switch
                    {
                        "round" => SvgLineJoin.Round,
                        "bevel" => SvgLineJoin.Bevel,
                        _ => SvgLineJoin.Miter,
                    },
                };
            }

            if (ParseLength(Attr(el, "stroke-miterlimit")) is double miter and >= 1)
            {
                s = s with { MiterLimit = miter };
            }

            string? ff = Attr(el, "font-family");
            if (ff is not null)
            {
                s = s with { FontFamily = ff.Split(',')[0].Trim().Trim('\'', '"') };
            }

            string? fs = Attr(el, "font-size");
            if (fs is not null && ParseLength(fs) is double size)
            {
                s = s with { FontSize = size };
            }

            string? fw = Attr(el, "font-weight");
            if (fw is not null)
            {
                s = s with { Bold = fw.Trim() is "bold" or "bolder" or "700" or "800" or "900" };
            }

            string? fst = Attr(el, "font-style");
            if (fst is not null)
            {
                s = s with { Italic = fst.Trim() is "italic" or "oblique" };
            }

            string? anchor = Attr(el, "text-anchor");
            if (anchor is not null)
            {
                s = s with
                {
                    TextAnchor = anchor.Trim().ToLowerInvariant() switch
                    {
                        "middle" => SvgTextAnchor.Middle,
                        "end" => SvgTextAnchor.End,
                        _ => SvgTextAnchor.Start,
                    },
                };
            }

            // Recompose the effective fill/stroke colours from paint keywords + opacities each time.
            s = s with
            {
                Fill = Compose(s.FillPaint, s.CurrentColor, s.FillOpacity * s.Opacity),
                Stroke = Compose(s.StrokePaint, s.CurrentColor, s.StrokeOpacity * s.Opacity),
            };

            return s;
        }

        private static FopColor? Compose(string paint, FopColor currentColor, double opacity)
        {
            FopColor? c = ParsePaint(paint, currentColor);
            if (c is null)
            {
                return null;
            }

            int alpha = (int)Math.Round(Math.Clamp(opacity, 0, 1) * c.Alpha);
            return FopColor.FromArgb(c.Red, c.Green, c.Blue, alpha);
        }

        public static FopColor? ParsePaint(string paint, FopColor currentColor)
        {
            string p = paint.Trim();
            if (p.Length == 0 || p.Equals("none", StringComparison.OrdinalIgnoreCase)
                || p.Equals("transparent", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (p.Equals("currentColor", StringComparison.OrdinalIgnoreCase))
            {
                return currentColor;
            }

            // A url(#...) paint server is resolved where the shape is known (see AddShape).
            if (p.StartsWith("url(", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            try
            {
                return ColorUtil.ParseColorString(null, p);
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
