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

using Fop.Colors;
using Fop.Layout;
using Fop.Svg;
using PdfSharp.Drawing;
using PdfSharp.Drawing.Layout;
using PdfSharp.Pdf;

namespace Fop.Render.Pdf;

/// <summary>
/// Renders a laid-out <see cref="AreaTree"/> to a PDF document using PdfSharp.
/// </summary>
public sealed class PdfRenderer
{
    private const double MptPerPoint = 1000.0;
    private const double DefaultDpi = 72.0;

    private readonly PdfSharpFontMeasurer measurer;

    /// <summary>Creates a renderer using the given measurer (which owns the font resolution).</summary>
    public PdfRenderer(PdfSharpFontMeasurer measurer)
    {
        this.measurer = measurer ?? throw new ArgumentNullException(nameof(measurer));
    }

    /// <summary>Renders the area tree and writes the resulting PDF to <paramref name="output"/>.</summary>
    public void Render(AreaTree tree, Stream output)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(output);

        using var document = new PdfDocument();
        var baseline = new XStringFormat { Alignment = XStringAlignment.Near, LineAlignment = XLineAlignment.BaseLine };

        // The PdfPage of each area-tree page, by 0-based index, so outline entries can target pages.
        var pdfPages = new List<PdfPage>(tree.Pages.Count);

        foreach (PageArea pageArea in tree.Pages)
        {
            PdfPage page = document.AddPage();
            pdfPages.Add(page);
            page.Width = XUnit.FromPoint(pageArea.WidthMpt / MptPerPoint);
            page.Height = XUnit.FromPoint(pageArea.HeightMpt / MptPerPoint);

            using XGraphics gfx = XGraphics.FromPdfPage(page);

            DrawRects(gfx, pageArea.RectFills);

            foreach (BackgroundImageArea background in pageArea.BackgroundImages)
            {
                DrawBackgroundImage(gfx, background);
            }

            foreach (ImageRun image in pageArea.Images)
            {
                DrawImage(gfx, image, baseline);
            }

            DrawVectors(gfx, pageArea.Vectors);

            DrawRuns(gfx, pageArea.TextRuns, baseline);

            double pageHeightPt = pageArea.HeightMpt / MptPerPoint;

            // Transformed groups (e.g. rotated block-containers) paint after the page's flat content,
            // each under its own translate+rotate transform applied around the group's local origin.
            // The page and its height are passed through so group-local links become annotations whose
            // clickable rect is the axis-aligned bounding box of the transformed link region.
            foreach (AreaGroup group in pageArea.Groups)
            {
                DrawGroup(gfx, group, baseline, page, pageHeightPt);
            }

            // Link annotations are emitted after the visible content so the clickable region overlays
            // the text/rule it wraps. They do not paint anything themselves.
            foreach (LinkArea link in pageArea.Links)
            {
                AddLink(page, link, pageHeightPt);
            }
        }

        // Emit the document outline (PDF bookmarks) after the pages exist, so each entry can point at
        // its target PdfPage. Guarded so we never touch document.Outlines when there is nothing to add:
        // the getter materializes an /Outlines catalog entry, which we avoid for bookmark-free documents.
        if (tree.Outline.Count > 0 && pdfPages.Count > 0)
        {
            AddOutline(document.Outlines, tree.Outline, pdfPages);
        }

        document.Save(output);
    }

    /// <summary>
    /// Adds <paramref name="entries"/> to <paramref name="collection"/> (the document's top-level
    /// outline collection, or a parent entry's child collection) as PdfSharp outline nodes, recursing
    /// into each entry's children. Each entry targets the <see cref="PdfPage"/> at its
    /// <see cref="OutlineEntry.TargetPageIndex"/>; an entry whose target is missing falls back to the
    /// first page so it stays clickable. <see cref="PdfOutline.Outlines"/> holds an entry's children.
    /// </summary>
    private static void AddOutline(PdfOutlineCollection collection, IReadOnlyList<OutlineEntry> entries,
        IReadOnlyList<PdfPage> pdfPages)
    {
        if (entries.Count == 0 || pdfPages.Count == 0)
        {
            return;
        }

        foreach (OutlineEntry entry in entries)
        {
            // Map the 0-based target page index to its PdfPage. PdfSharp outlines are page-targeted and
            // require a destination page, so we clamp to a valid page and default to the first page when
            // the entry has no resolved target (e.g. an unresolved ref-id or a URI-only bookmark).
            // TODO: external-destination bookmarks cannot be expressed as a web link in a PdfSharp
            // outline node (outlines are page destinations), so a URI-only bookmark navigates to a page
            // rather than opening the URI.
            int index = entry.TargetPageIndex is int i && i >= 0 && i < pdfPages.Count ? i : 0;
            PdfPage destination = pdfPages[index];

            PdfOutline node = collection.Add(entry.Title, destination, entry.Open);
            AddOutline(node.Outlines, entry.Children, pdfPages);
        }
    }

    private static void DrawRects(XGraphics gfx, IReadOnlyList<RectFill> rects)
    {
        foreach (RectFill rect in rects)
        {
            gfx.DrawRectangle(
                new XSolidBrush(ToXColor(rect.Color)),
                rect.XMpt / MptPerPoint,
                rect.YMpt / MptPerPoint,
                rect.WidthMpt / MptPerPoint,
                rect.HeightMpt / MptPerPoint);
        }
    }

    private void DrawRuns(XGraphics gfx, IReadOnlyList<TextRun> runs, XStringFormat baseline)
    {
        foreach (TextRun run in runs)
        {
            if (run.Text.Length == 0)
            {
                continue;
            }

            if (run.Transform != GlyphTransform.Identity)
            {
                // Draw the run upright at the origin of a coordinate system that carries its transform.
                GlyphTransform t = run.Transform;
                XGraphicsState state = gfx.Save();
                gfx.MultiplyTransform(
                    new XMatrix(t.A, t.B, t.C, t.D, run.XMpt / MptPerPoint, run.BaselineYMpt / MptPerPoint));
                DrawRuns(gfx, [run with { XMpt = 0, BaselineYMpt = 0, Transform = GlyphTransform.Identity }], baseline);
                gfx.Restore(state);
                continue;
            }

            XFont font = measurer.GetXFont(run.Font);
            var brush = new XSolidBrush(ToXColor(run.Color));
            double y = run.BaselineYMpt / MptPerPoint;

            if (run.LetterSpacingMpt != 0)
            {
                // Letter-spacing: draw each glyph at its own x, advancing by the glyph width plus the
                // tracking between glyphs (no trailing space after the last glyph), matching the layout
                // engine's MeasuredAdvance and FOP's per-glyph positioning.
                double x = run.XMpt;
                for (int i = 0; i < run.Text.Length; i++)
                {
                    string s = run.Text[i].ToString();
                    gfx.DrawString(s, font, brush, x / MptPerPoint, y, baseline);
                    x += measurer.MeasureWidthMpt(s, run.Font);
                    if (i < run.Text.Length - 1)
                    {
                        x += run.LetterSpacingMpt;
                    }
                }
            }
            else
            {
                gfx.DrawString(run.Text, font, brush, run.XMpt / MptPerPoint, y, baseline);
            }

            // Text-decoration is painted after the glyphs so a line-through overlays them.
            if (!run.Decoration.IsNone)
            {
                DrawTextDecoration(gfx, run);
            }
        }
    }

    /// <summary>
    /// Paints the run's <c>text-decoration</c> lines over its glyphs. The line positions and thickness
    /// follow FOP's <c>AbstractPathOrientedRenderer.renderTextDecoration</c>: the underline sits at
    /// <c>baseline + descender/2</c>, the overline at <c>baseline - 1.1*capHeight</c>, the line-through
    /// at <c>baseline - 0.45*capHeight</c>, and each line is <c>descender/8</c> thick.
    /// </summary>
    private void DrawTextDecoration(XGraphics gfx, TextRun run)
    {
        double widthMpt = RunAdvanceMpt(run);
        if (widthMpt <= 0)
        {
            return;
        }

        double descenderMpt = measurer.DescenderMpt(run.Font);
        double capHeightMpt = measurer.CapHeightMpt(run.Font);

        foreach (RectFill line in BuildDecorationLines(
            run.Decoration, run.XMpt, widthMpt, run.BaselineYMpt, descenderMpt, capHeightMpt))
        {
            gfx.DrawRectangle(new XSolidBrush(ToXColor(line.Color)),
                line.XMpt / MptPerPoint, line.YMpt / MptPerPoint,
                line.WidthMpt / MptPerPoint, line.HeightMpt / MptPerPoint);
        }
    }

    /// <summary>The inline advance of a run in millipoints (matching the layout engine's measurement).</summary>
    private double RunAdvanceMpt(TextRun run)
    {
        if (run.LetterSpacingMpt == 0)
        {
            return measurer.MeasureWidthMpt(run.Text, run.Font);
        }

        double width = 0;
        foreach (char c in run.Text)
        {
            width += measurer.MeasureWidthMpt(c.ToString(), run.Font);
        }

        return width + run.LetterSpacingMpt * Math.Max(0, run.Text.Length - 1);
    }

    /// <summary>
    /// Builds the decoration line rectangles (in millipoints) for <paramref name="decoration"/> over a
    /// run that starts at <paramref name="runXMpt"/>, is <paramref name="widthMpt"/> wide and sits on
    /// <paramref name="baselineMpt"/>, given the font's positive <paramref name="descenderMpt"/> and
    /// <paramref name="capHeightMpt"/>. Each line is a thin rectangle centred on its target y and uses
    /// the colour the decoration carries (the colour of the FO that turned the line on). The formulas
    /// mirror FOP's <c>renderTextDecoration</c> (with FOP's negative descender folded into the positive
    /// value used here). Exposed internally so the geometry can be unit-tested.
    /// </summary>
    internal static IEnumerable<RectFill> BuildDecorationLines(Fop.Fo.TextDecorationTraits decoration,
        double runXMpt, double widthMpt, double baselineMpt, double descenderMpt, double capHeightMpt)
    {
        // FOP: halfLineWidth = (descender / -8) / 2 with a negative descender, so the full line
        // thickness is |descender|/8.
        double thickness = descenderMpt / 8.0;
        var lines = new List<RectFill>(3);

        void Add(double centreYMpt, FopColor color) =>
            lines.Add(new RectFill(runXMpt, centreYMpt - thickness / 2, widthMpt, thickness, color));

        // Order matches FOP: underline, overline, line-through. Each line uses its own recorded colour.
        if (decoration.UnderlineColor is { } underline)
        {
            Add(baselineMpt + descenderMpt / 2.0, underline);
        }

        if (decoration.OverlineColor is { } overline)
        {
            Add(baselineMpt - 1.1 * capHeightMpt, overline);
        }

        if (decoration.LineThroughColor is { } lineThrough)
        {
            Add(baselineMpt - 0.45 * capHeightMpt, lineThrough);
        }

        return lines;
    }

    /// <summary>
    /// Draws the page's vector paths. Each <see cref="VectorPath"/> is rebuilt as an
    /// <see cref="XGraphicsPath"/> (quadratics promoted to cubics) and filled (nonzero winding) and/or
    /// stroked. Coordinates are converted from millipoints to points.
    /// </summary>
    private static void DrawVectors(XGraphics gfx, IReadOnlyList<VectorPath> vectors)
    {
        foreach (VectorPath vector in vectors)
        {
            if (vector.Clips.Count == 0)
            {
                DrawVector(gfx, vector);
                continue;
            }

            XGraphicsState state = gfx.Save();
            Clip(gfx, vector.Clips);
            DrawVector(gfx, vector);
            gfx.Restore(state);
        }
    }

    /// <summary>Intersects the clip with each outline; the caller has saved the graphics state.</summary>
    private static void Clip(XGraphics gfx, IReadOnlyList<ClipPath> clips)
    {
        foreach (ClipPath clip in clips)
        {
            if (BuildPath(clip.Segments, clip.EvenOdd) is { } outline)
            {
                gfx.IntersectClip(outline);
            }
            else
            {
                // An empty outline clips everything away.
                gfx.IntersectClip(new XRect(0, 0, 0, 0));
            }
        }
    }

    /// <summary>
    /// Paints a vector image: its items in document order, positioned from the image's corner. Runs of
    /// items under the same clips share one saved graphics state.
    /// </summary>
    private void DrawGraphic(XGraphics gfx, ImageRun image, VectorGraphic graphic, XStringFormat baseline)
    {
        XGraphicsState outer = gfx.Save();
        gfx.TranslateTransform(image.XMpt / MptPerPoint, image.YMpt / MptPerPoint);

        IReadOnlyList<ClipPath> clips = [];
        XGraphicsState? clipped = null;
        foreach (GraphicItem item in graphic.Items)
        {
            if (!ReferenceEquals(item.Clips, clips) && (item.Clips.Count > 0 || clips.Count > 0))
            {
                if (clipped is not null)
                {
                    gfx.Restore(clipped);
                    clipped = null;
                }

                if (item.Clips.Count > 0)
                {
                    clipped = gfx.Save();
                    Clip(gfx, item.Clips);
                }

                clips = item.Clips;
            }

            switch (item)
            {
                case GraphicPath path:
                    DrawVector(gfx, path.Path);
                    break;

                case GraphicText text:
                    DrawRuns(gfx, [text.Run], baseline);
                    break;

                case GraphicImage picture when TryLoadImageSource(null, picture.Bytes) is { } loaded:
                    using (loaded)
                    {
                        XGraphicsState state = gfx.Save();
                        gfx.MultiplyTransform(new XMatrix(
                            picture.A / MptPerPoint, picture.B / MptPerPoint,
                            picture.C / MptPerPoint, picture.D / MptPerPoint,
                            picture.E / MptPerPoint, picture.F / MptPerPoint));
                        gfx.DrawImage(loaded, 0, 0, 1, 1);
                        gfx.Restore(state);
                    }

                    break;
            }
        }

        if (clipped is not null)
        {
            gfx.Restore(clipped);
        }

        gfx.Restore(outer);
    }

    private static void DrawVector(XGraphics gfx, VectorPath vector)
    {
        XBrush? brush = vector.FillColor is { } fill ? new XSolidBrush(ToXColor(fill)) : null;
        XPen? pen = vector.StrokeColor is { } stroke && vector.StrokeWidthMpt > 0 ? ToPen(vector, stroke) : null;

        if (brush is not null && BuildPath(vector.Segments, vector.EvenOdd) is { } area)
        {
            gfx.DrawPath(brush, area);
        }

        if (pen is null)
        {
            return;
        }

        // PdfSharp joins an open figure to the next one with a line, so each figure is stroked on its own.
        foreach (IReadOnlyList<PathSegment> figure in Figures(vector.Segments))
        {
            if (BuildPath(figure, vector.EvenOdd, closeFigures: false) is { } outline)
            {
                gfx.DrawPath(pen, outline);
            }
        }
    }

    /// <summary>Splits a path before every move-to.</summary>
    private static IEnumerable<IReadOnlyList<PathSegment>> Figures(IReadOnlyList<PathSegment> segments)
    {
        var figure = new List<PathSegment>();
        foreach (PathSegment segment in segments)
        {
            if (segment.Verb == PathVerb.MoveTo && figure.Count > 0)
            {
                yield return figure;
                figure = [];
            }

            figure.Add(segment);
        }

        if (figure.Count > 0)
        {
            yield return figure;
        }
    }

    private static XPen ToPen(VectorPath vector, FopColor color)
    {
        double width = Math.Max(0.1, vector.StrokeWidthMpt / MptPerPoint);
        var pen = new XPen(ToXColor(color), width)
        {
            LineCap = vector.Cap switch
            {
                SvgLineCap.Round => XLineCap.Round,
                SvgLineCap.Square => XLineCap.Square,
                _ => XLineCap.Flat,
            },
            LineJoin = vector.Join switch
            {
                SvgLineJoin.Round => XLineJoin.Round,
                SvgLineJoin.Bevel => XLineJoin.Bevel,
                _ => XLineJoin.Miter,
            },
            MiterLimit = vector.MiterLimit,
        };
        if (vector.DashesMpt.Count > 0)
        {
            // PdfSharp counts dashes in pen widths and refuses zero, which is how a dot is written.
            pen.DashPattern = [.. vector.DashesMpt.Select(d => Math.Max(0.001, d / MptPerPoint / width))];
            pen.DashOffset = vector.DashOffsetMpt / MptPerPoint / width;
        }

        return pen;
    }

    /// <summary>
    /// Builds an <see cref="XGraphicsPath"/> from area-tree path segments, tracking the current point
    /// to feed PdfSharp's start-point-based segment API and converting quadratic Beziers to cubics.
    /// Returns <c>null</c> when the path has no drawable segments. Filling and clipping treat every figure
    /// as closed, and closing it is what keeps PdfSharp from joining it to the next.
    /// </summary>
    private static XGraphicsPath? BuildPath(IReadOnlyList<PathSegment> segments, bool evenOdd,
        bool closeFigures = true)
    {
        var path = new XGraphicsPath { FillMode = evenOdd ? XFillMode.Alternate : XFillMode.Winding };
        double curX = 0, curY = 0, startX = 0, startY = 0;
        bool any = false, open = false;

        foreach (PathSegment seg in segments)
        {
            open |= seg.Verb is PathVerb.LineTo or PathVerb.QuadTo or PathVerb.CubicTo;
            switch (seg.Verb)
            {
                case PathVerb.MoveTo:
                    if (closeFigures && open)
                    {
                        path.CloseFigure();
                    }

                    open = false;
                    path.StartFigure();
                    curX = startX = seg.X0 / MptPerPoint;
                    curY = startY = seg.Y0 / MptPerPoint;
                    break;

                case PathVerb.LineTo:
                {
                    double x = seg.X0 / MptPerPoint, y = seg.Y0 / MptPerPoint;
                    path.AddLine(curX, curY, x, y);
                    curX = x; curY = y;
                    any = true;
                    break;
                }

                case PathVerb.CubicTo:
                {
                    double c1x = seg.X0 / MptPerPoint, c1y = seg.Y0 / MptPerPoint;
                    double c2x = seg.X1 / MptPerPoint, c2y = seg.Y1 / MptPerPoint;
                    double x = seg.X2 / MptPerPoint, y = seg.Y2 / MptPerPoint;
                    path.AddBezier(curX, curY, c1x, c1y, c2x, c2y, x, y);
                    curX = x; curY = y;
                    any = true;
                    break;
                }

                case PathVerb.QuadTo:
                {
                    double cx = seg.X0 / MptPerPoint, cy = seg.Y0 / MptPerPoint;
                    double x = seg.X1 / MptPerPoint, y = seg.Y1 / MptPerPoint;
                    // Promote the quadratic to a cubic about the current point.
                    double c1x = curX + 2.0 / 3.0 * (cx - curX);
                    double c1y = curY + 2.0 / 3.0 * (cy - curY);
                    double c2x = x + 2.0 / 3.0 * (cx - x);
                    double c2y = y + 2.0 / 3.0 * (cy - y);
                    path.AddBezier(curX, curY, c1x, c1y, c2x, c2y, x, y);
                    curX = x; curY = y;
                    any = true;
                    break;
                }

                case PathVerb.Close:
                    open = false;
                    path.CloseFigure();
                    curX = startX; curY = startY;
                    break;
            }
        }

        return any ? path : null;
    }

    /// <summary>
    /// Renders an <see cref="AreaGroup"/> under its affine transform. PdfSharp's <see cref="XGraphics"/>
    /// (from <c>FromPdfPage</c>) uses a top-left origin with y growing downward -- the same convention as
    /// our area tree -- so the group's translate (page-space mpt converted to points) maps directly and a
    /// positive <c>RotateTransform</c> angle rotates clockwise about the current origin. The transforms
    /// are applied as translate-then-rotate (so the rotation pivots about the group's local origin), the
    /// group's primitives are drawn in their local coordinates, then the graphics state is restored.
    /// A link inside a group is emitted as the axis-aligned bounding box of its transformed corners
    /// (PDF link rectangles cannot themselves rotate), so the clickable region still covers a rotated
    /// link -- approximately, for a non-right-angle rotation.
    /// </summary>
    private void DrawGroup(XGraphics gfx, AreaGroup group, XStringFormat baseline, PdfPage page,
        double pageHeightPt)
    {
        XGraphicsState state = gfx.Save();
        try
        {
            gfx.TranslateTransform(group.TranslateXMpt / MptPerPoint, group.TranslateYMpt / MptPerPoint);
            if (group.RotationDegrees != 0)
            {
                gfx.RotateTransform(group.RotationDegrees);
            }

            DrawRects(gfx, group.RectFills);
            foreach (BackgroundImageArea background in group.BackgroundImages)
            {
                DrawBackgroundImage(gfx, background);
            }

            foreach (ImageRun image in group.Images)
            {
                DrawImage(gfx, image, baseline);
            }

            DrawVectors(gfx, group.Vectors);

            DrawRuns(gfx, group.TextRuns, baseline);
        }
        finally
        {
            gfx.Restore(state);
        }

        // Link annotations are page-space, axis-aligned boxes, so they are added outside the transform:
        // each group-local link rect is mapped through the group's translate+rotation and its bounding
        // box becomes the clickable region.
        foreach (LinkArea link in group.Links)
        {
            AddLink(page, MapGroupLink(group, link), pageHeightPt);
        }
    }

    /// <summary>
    /// Maps a group-local link rectangle into page coordinates by transforming its four corners through
    /// the group's translate-then-(clockwise)-rotate transform and taking their axis-aligned bounding
    /// box. The result is a page-space <see cref="LinkArea"/> carrying the same target.
    /// </summary>
    private static LinkArea MapGroupLink(AreaGroup group, LinkArea link)
    {
        double rad = group.RotationDegrees * Math.PI / 180.0;
        double cos = Math.Cos(rad);
        double sin = Math.Sin(rad);

        (double X, double Y) Map(double lx, double ly) =>
            (group.TranslateXMpt + lx * cos - ly * sin, group.TranslateYMpt + lx * sin + ly * cos);

        (double X, double Y)[] corners =
        [
            Map(link.XMpt, link.YMpt),
            Map(link.XMpt + link.WidthMpt, link.YMpt),
            Map(link.XMpt, link.YMpt + link.HeightMpt),
            Map(link.XMpt + link.WidthMpt, link.YMpt + link.HeightMpt),
        ];

        double minX = corners.Min(c => c.X);
        double minY = corners.Min(c => c.Y);
        double maxX = corners.Max(c => c.X);
        double maxY = corners.Max(c => c.Y);
        return new LinkArea(minX, minY, maxX - minX, maxY - minY, link.TargetPageIndex, link.Uri);
    }

    private void DrawImage(XGraphics gfx, ImageRun image, XStringFormat baseline)
    {
        if (image.Graphic is { } graphic)
        {
            DrawGraphic(gfx, image, graphic, baseline);
            return;
        }

        double x = image.XMpt / MptPerPoint;
        double y = image.YMpt / MptPerPoint;
        double w = image.WidthMpt / MptPerPoint;
        double h = image.HeightMpt / MptPerPoint;

        XImage? loaded = TryLoadImage(image);
        if (loaded is not null)
        {
            using (loaded)
            {
                gfx.DrawImage(loaded, x, y, w, h);
            }

            return;
        }

        // TODO: PdfSharp image decoding can fail (missing file, unsupported codec, or PdfSharp's
        // platform image support being unavailable on this OS). As a graceful fallback we paint a
        // light-grey placeholder box with a thin border so the image's reserved area is still visible.
        gfx.DrawRectangle(new XSolidBrush(XColor.FromArgb(255, 230, 230, 230)), x, y, w, h);
        gfx.DrawRectangle(new XPen(XColor.FromArgb(255, 160, 160, 160), 0.5), x, y, w, h);
    }

    private static XImage? TryLoadImage(ImageRun image)
    {
        try
        {
            return PdfSharpImages.Load(image.SourcePath, image.SourceBytes);
        }
        catch (Exception)
        {
            // Fall through to the placeholder. Image loading is best-effort.
            return null;
        }
    }

    /// <summary>
    /// Paints a tiled <see cref="BackgroundImageArea"/>: the image is loaded, its intrinsic size derived
    /// from its pixel dimensions and resolution, and it is tiled across the padding rectangle (clipped to
    /// it) according to the repeat mode. A non-tiling axis is offset by the resolved background-position.
    /// Mirrors FOP's <c>AbstractPathOrientedRenderer.drawBackground</c>. An undecodable image is skipped
    /// (the background colour, if any, already painted underneath).
    /// </summary>
    private static void DrawBackgroundImage(XGraphics gfx, BackgroundImageArea background)
    {
        if (background.WidthMpt <= 0 || background.HeightMpt <= 0)
        {
            return;
        }

        XImage? loaded = TryLoadImageSource(background.SourcePath, background.SourceBytes);
        if (loaded is null)
        {
            return;
        }

        using (loaded)
        {
            double dpiX = loaded.HorizontalResolution > 0 ? loaded.HorizontalResolution : DefaultDpi;
            double dpiY = loaded.VerticalResolution > 0 ? loaded.VerticalResolution : DefaultDpi;
            double tileWMpt = loaded.PixelWidth * 72.0 / dpiX * MptPerPoint;
            double tileHMpt = loaded.PixelHeight * 72.0 / dpiY * MptPerPoint;
            if (tileWMpt <= 0 || tileHMpt <= 0)
            {
                return;
            }

            BackgroundTiling tiling = BackgroundTiling.Compute(
                background.WidthMpt, background.HeightMpt, tileWMpt, tileHMpt, background.Repeat,
                background.PositionHorizontal, background.PositionVertical);

            double clipX = background.XMpt / MptPerPoint;
            double clipY = background.YMpt / MptPerPoint;
            double clipW = background.WidthMpt / MptPerPoint;
            double clipH = background.HeightMpt / MptPerPoint;
            double tileW = tileWMpt / MptPerPoint;
            double tileH = tileHMpt / MptPerPoint;
            double startX = clipX + tiling.OffsetXMpt / MptPerPoint;
            double startY = clipY + tiling.OffsetYMpt / MptPerPoint;

            XGraphicsState state = gfx.Save();
            try
            {
                gfx.IntersectClip(new XRect(clipX, clipY, clipW, clipH));
                for (int ix = 0; ix < tiling.HorizontalCount; ix++)
                {
                    for (int iy = 0; iy < tiling.VerticalCount; iy++)
                    {
                        gfx.DrawImage(loaded, startX + ix * tileW, startY + iy * tileH, tileW, tileH);
                    }
                }
            }
            finally
            {
                gfx.Restore(state);
            }
        }
    }

    private static XImage? TryLoadImageSource(string? path, byte[]? bytes)
    {
        try
        {
            return PdfSharpImages.Load(path, bytes);
        }
        catch (Exception)
        {
            // Best-effort: an undecodable background image is silently skipped.
            return null;
        }
    }

    /// <summary>
    /// Adds one PdfSharp link annotation for <paramref name="link"/> on <paramref name="page"/>. Our
    /// link rectangle is top-left origin in millipoints; PdfSharp's <see cref="PdfRectangle"/> is PDF
    /// user space (points, bottom-left origin), so the lower-left corner is
    /// (x, pageHeight - (yTop + h)) and the upper-right is (x + w, pageHeight - yTop). An internal link
    /// targets a 0-based page index via <c>AddDocumentLink</c>; an external link uses <c>AddWebLink</c>.
    /// </summary>
    private static void AddLink(PdfPage page, LinkArea link, double pageHeightPt)
    {
        double x = link.XMpt / MptPerPoint;
        double w = link.WidthMpt / MptPerPoint;
        double yTop = link.YMpt / MptPerPoint;
        double h = link.HeightMpt / MptPerPoint;
        if (w <= 0 || h <= 0)
        {
            return;
        }

        double lowerLeftY = pageHeightPt - (yTop + h);
        double upperRightY = pageHeightPt - yTop;
        var rect = new PdfRectangle(new XPoint(x, lowerLeftY), new XPoint(x + w, upperRightY));

        if (link.TargetPageIndex is int targetPage)
        {
            // Internal link: jump to the target page (no explicit destination point -> page-level link).
            page.AddDocumentLink(rect, targetPage, point: null);
        }
        else if (!string.IsNullOrEmpty(link.Uri))
        {
            page.AddWebLink(rect, link.Uri);
        }
    }

    private static XColor ToXColor(FopColor color)
        => XColor.FromArgb(color.Alpha, color.Red, color.Green, color.Blue);
}
