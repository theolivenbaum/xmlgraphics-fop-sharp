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

using System.Text;
using Fop.Colors;
using Fop.Layout;
using XRay.Pdf;
using XRay.Pdf.Annotations;
using XRay.Pdf.Graphics;
using XRay.Pdf.Objects;

namespace Fop.Render.Pdf;

/// <summary>
/// Renders a laid-out <see cref="AreaTree"/> to a PDF document using X-Ray.Pdf.
/// </summary>
public sealed class PdfRenderer
{
    private const double MptPerPoint = PageSurface.MptPerPoint;

    private static readonly FopColor PlaceholderFill = FopColor.FromRgb(230, 230, 230);
    private static readonly FopColor PlaceholderBorder = FopColor.FromRgb(160, 160, 160);

    // X-Ray.Pdf gives every link an empty appearance stream, which nothing needs: a link shows nothing.
    private static readonly CosName Appearance = new("AP");

    private static readonly Uri PlaceholderUri = new("about:blank");

    private readonly FontMeasurer measurer;

    /// <summary>Creates a renderer using the given measurer (which owns the font resolution).</summary>
    public PdfRenderer(FontMeasurer measurer)
    {
        this.measurer = measurer ?? throw new ArgumentNullException(nameof(measurer));
    }

    /// <summary>Renders the area tree and writes the resulting PDF to <paramref name="output"/>.</summary>
    public void Render(AreaTree tree, Stream output)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(output);

        using PdfDocument document = new PdfEngine().Create();
        document.Properties.Producer = "FOP.Sharp";
        document.Properties.CreationDate = DateTimeOffset.Now;

        // All pages exist before anything is drawn, so links and bookmarks can point forward.
        var pages = new List<PdfPage>(tree.Pages.Count);
        foreach (PageArea pageArea in tree.Pages)
        {
            pages.Add(document.Pages.Add(
                new PdfRectangle(0, 0, pageArea.WidthMpt / MptPerPoint, pageArea.HeightMpt / MptPerPoint)));
        }

        if (pages.Count > 0)
        {
            // The empty page a new document starts with.
            document.Pages.RemoveAt(0);
        }

        var images = new DocumentImages(document);
        var fonts = new DocumentFonts(document, measurer);
        for (int i = 0; i < pages.Count; i++)
        {
            RenderPage(document, tree.Pages[i], pages, i, images, fonts);
        }

        if (tree.Outline.Count > 0 && pages.Count > 0)
        {
            PdfOutline outline = document.CreateOutline();
            AddOutline(document, outline.Add, tree.Outline, pages);
            document.Catalog[new CosName("PageMode")] = new CosName("UseOutlines");
        }

        document.Save(output, new PdfSaveOptions
        {
            MaximumVersion = new PdfVersion(1, 7),
            CrossReferenceLayout = PdfCrossReferenceLayout.StreamWithObjectStreams,
            RemoveUnreachableObjects = true,
        });
    }

    private void RenderPage(PdfDocument document, PageArea pageArea, IReadOnlyList<PdfPage> pages, int index,
        DocumentImages images, DocumentFonts fonts)
    {
        PdfPage page = pages[index];

        // Opacity and soft masks blend in RGB, the space of everything FOP paints.
        page.CreateTransparencyGroup().ColorSpace = PdfDeviceRgbColorSpace.Instance;

        double pageHeightPt = pageArea.HeightMpt / MptPerPoint;
        using (PdfCanvas canvas = page.CreateCanvas())
        {
            var surface = new PageSurface(canvas, pageHeightPt, fonts);
            DrawRects(surface, pageArea.RectFills);
            DrawBackgroundImages(surface, pageArea.BackgroundImages, images);
            DrawImages(surface, pageArea.Images, images);
            DrawVectors(surface, pageArea.Vectors);
            DrawRuns(surface, pageArea.TextRuns);

            // Transformed groups (e.g. rotated block-containers) paint after the page's flat content,
            // each under its own translate+rotate transform applied around the group's local origin.
            foreach (AreaGroup group in pageArea.Groups)
            {
                DrawGroup(surface, group, images);
            }
        }

        // Link annotations are page-space, axis-aligned boxes. Those of a group become the bounding box of
        // the transformed link region.
        foreach (LinkArea link in pageArea.Groups.SelectMany(g => g.Links, MapGroupLink).Concat(pageArea.Links))
        {
            AddLink(document, page, link, pageHeightPt, pages);
        }
    }

    /// <summary>
    /// Adds <paramref name="entries"/> under a parent -- <paramref name="add"/> is the <c>Add</c> of the
    /// document outline or of an item -- and recurses into each entry's children. Each entry targets the
    /// page at its <see cref="OutlineEntry.TargetPageIndex"/>; an entry whose target is missing falls back
    /// to the first page so it stays clickable.
    /// </summary>
    private static void AddOutline(PdfDocument document, Func<string, PdfOutlineItem> add,
        IReadOnlyList<OutlineEntry> entries, IReadOnlyList<PdfPage> pages)
    {
        foreach (OutlineEntry entry in entries)
        {
            // TODO: a bookmark with an external-destination navigates to the first page rather than opening the URI.
            int index = entry.TargetPageIndex is int i && i >= 0 && i < pages.Count ? i : 0;
            PdfOutlineItem item = add(entry.Title);
            item.Destination = document.CreateDestination(pages[index], PdfDestinationView.Xyz);
            AddOutline(document, item.Add, entry.Children, pages);
            item.IsOpen = entry.Open;
        }
    }

    private static void DrawRects(PageSurface surface, IReadOnlyList<RectFill> rects)
    {
        foreach (RectFill rect in rects)
        {
            surface.FillRectangle(rect.XMpt, rect.YMpt, rect.WidthMpt, rect.HeightMpt, rect.Color);
        }
    }

    private void DrawRuns(PageSurface surface, IReadOnlyList<TextRun> runs)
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
                surface.Save();
                surface.Transform(new Matrix(
                    t.A, t.B, t.C, t.D, run.XMpt / MptPerPoint, run.BaselineYMpt / MptPerPoint));
                DrawRuns(surface, [run with { XMpt = 0, BaselineYMpt = 0, Transform = GlyphTransform.Identity }]);
                surface.Restore();
                continue;
            }

            surface.DrawText(run);

            // Text-decoration is painted after the glyphs so a line-through overlays them.
            if (!run.Decoration.IsNone)
            {
                DrawTextDecoration(surface, run);
            }
        }
    }

    /// <summary>
    /// Paints the run's <c>text-decoration</c> lines over its glyphs. The line positions and thickness
    /// follow FOP's <c>AbstractPathOrientedRenderer.renderTextDecoration</c>: the underline sits at
    /// <c>baseline + descender/2</c>, the overline at <c>baseline - 1.1*capHeight</c>, the line-through
    /// at <c>baseline - 0.45*capHeight</c>, and each line is <c>descender/8</c> thick.
    /// </summary>
    private void DrawTextDecoration(PageSurface surface, TextRun run)
    {
        double widthMpt = RunAdvanceMpt(run);
        if (widthMpt <= 0)
        {
            return;
        }

        double descenderMpt = measurer.DescenderMpt(run.Font);
        double capHeightMpt = measurer.CapHeightMpt(run.Font);
        DrawRects(surface, [.. BuildDecorationLines(
            run.Decoration, run.XMpt, widthMpt, run.BaselineYMpt, descenderMpt, capHeightMpt)]);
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

    private static void DrawVectors(PageSurface surface, IReadOnlyList<VectorPath> vectors)
    {
        foreach (VectorPath vector in vectors)
        {
            if (vector.Clips.Count == 0)
            {
                surface.DrawPath(vector);
                continue;
            }

            surface.Save();
            surface.Clip(vector.Clips);
            surface.DrawPath(vector);
            surface.Restore();
        }
    }

    /// <summary>
    /// Paints a vector image: its items in document order, positioned from the image's corner. Runs of
    /// items under the same clips share one saved graphics state.
    /// </summary>
    private void DrawGraphic(PageSurface surface, ImageRun image, VectorGraphic graphic, DocumentImages images)
    {
        surface.Save();
        surface.Transform(Matrix.CreateTranslation(image.XMpt / MptPerPoint, image.YMpt / MptPerPoint));

        IReadOnlyList<ClipPath> clips = [];
        bool clipped = false;
        foreach (GraphicItem item in graphic.Items)
        {
            if (!ReferenceEquals(item.Clips, clips) && (item.Clips.Count > 0 || clips.Count > 0))
            {
                if (clipped)
                {
                    surface.Restore();
                }

                clipped = item.Clips.Count > 0;
                if (clipped)
                {
                    surface.Save();
                    surface.Clip(item.Clips);
                }

                clips = item.Clips;
            }

            switch (item)
            {
                case GraphicPath path:
                    surface.DrawPath(path.Path);
                    break;

                case GraphicText text:
                    DrawRuns(surface, [text.Run]);
                    break;

                case GraphicImage picture when images.Load(null, picture.Bytes) is { } loaded:
                    surface.DrawImage(loaded.Image, new Matrix(
                        picture.A / MptPerPoint, picture.B / MptPerPoint,
                        picture.C / MptPerPoint, picture.D / MptPerPoint,
                        picture.E / MptPerPoint, picture.F / MptPerPoint));
                    break;
            }
        }

        if (clipped)
        {
            surface.Restore();
        }

        surface.Restore();
    }

    /// <summary>
    /// Renders an <see cref="AreaGroup"/> under its affine transform. The transforms are applied as
    /// translate-then-rotate (so the rotation, clockwise for a positive angle, pivots about the group's
    /// local origin), the group's primitives are drawn in their local coordinates, then the graphics state
    /// is restored. The group's links are annotations and not drawn here.
    /// </summary>
    private void DrawGroup(PageSurface surface, AreaGroup group, DocumentImages images)
    {
        surface.Save();
        surface.Transform(Matrix.CreateTranslation(group.TranslateXMpt / MptPerPoint, group.TranslateYMpt / MptPerPoint));
        if (group.RotationDegrees != 0)
        {
            (double sin, double cos) = Math.SinCos(group.RotationDegrees * Math.PI / 180.0);
            surface.Transform(new Matrix(cos, sin, -sin, cos, 0, 0));
        }

        DrawRects(surface, group.RectFills);
        DrawBackgroundImages(surface, group.BackgroundImages, images);
        DrawImages(surface, group.Images, images);
        DrawVectors(surface, group.Vectors);
        DrawRuns(surface, group.TextRuns);
        surface.Restore();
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

    private void DrawImages(PageSurface surface, IReadOnlyList<ImageRun> runs, DocumentImages images)
    {
        foreach (ImageRun image in runs)
        {
            if (image.Graphic is { } graphic)
            {
                DrawGraphic(surface, image, graphic, images);
            }
            else if (images.Load(image.SourcePath, image.SourceBytes) is { } loaded)
            {
                surface.DrawImage(loaded.Image, image.XMpt, image.YMpt, image.WidthMpt, image.HeightMpt);
            }
            else
            {
                // The image is missing or cannot be read: a light-grey box with a thin border keeps its
                // reserved area visible.
                surface.FillRectangle(image.XMpt, image.YMpt, image.WidthMpt, image.HeightMpt, PlaceholderFill);
                surface.StrokeRectangle(
                    image.XMpt, image.YMpt, image.WidthMpt, image.HeightMpt, PlaceholderBorder, widthPt: 0.5);
            }
        }
    }

    /// <summary>
    /// Paints tiled background images: each image, at its intrinsic size, is tiled across the padding
    /// rectangle (clipped to it) according to the repeat mode. A non-tiling axis is offset by the resolved
    /// background-position. Mirrors FOP's <c>AbstractPathOrientedRenderer.drawBackground</c>. An undecodable
    /// image is skipped (the background colour, if any, already painted underneath).
    /// </summary>
    private static void DrawBackgroundImages(PageSurface surface, IReadOnlyList<BackgroundImageArea> backgrounds,
        DocumentImages images)
    {
        foreach (BackgroundImageArea background in backgrounds)
        {
            if (background.WidthMpt <= 0 || background.HeightMpt <= 0
                || images.Load(background.SourcePath, background.SourceBytes) is not { Size: { } tile } loaded)
            {
                continue;
            }

            BackgroundTiling tiling = BackgroundTiling.Compute(
                background.WidthMpt, background.HeightMpt, tile.WidthMpt, tile.HeightMpt, background.Repeat,
                background.PositionHorizontal, background.PositionVertical);
            double startX = background.XMpt + tiling.OffsetXMpt;
            double startY = background.YMpt + tiling.OffsetYMpt;

            surface.Save();
            surface.ClipRectangle(background.XMpt, background.YMpt, background.WidthMpt, background.HeightMpt);
            for (int ix = 0; ix < tiling.HorizontalCount; ix++)
            {
                for (int iy = 0; iy < tiling.VerticalCount; iy++)
                {
                    surface.DrawImage(loaded.Image, startX + (ix * tile.WidthMpt), startY + (iy * tile.HeightMpt),
                        tile.WidthMpt, tile.HeightMpt);
                }
            }

            surface.Restore();
        }
    }

    /// <summary>
    /// Adds one link annotation for <paramref name="link"/> on <paramref name="page"/>. Our link rectangle
    /// is top-left origin in millipoints; an annotation's is PDF user space (points, bottom-left origin). An
    /// internal link targets a 0-based page index and keeps the reader's zoom; an external link opens its URI.
    /// </summary>
    private static void AddLink(PdfDocument document, PdfPage page, LinkArea link, double pageHeightPt,
        IReadOnlyList<PdfPage> pages)
    {
        double x = link.XMpt / MptPerPoint;
        double w = link.WidthMpt / MptPerPoint;
        double yTop = link.YMpt / MptPerPoint;
        double h = link.HeightMpt / MptPerPoint;
        if (w <= 0 || h <= 0)
        {
            return;
        }

        var rect = new PdfRectangle(x, pageHeightPt - (yTop + h), x + w, pageHeightPt - yTop);
        if (link.TargetPageIndex is int target)
        {
            PdfPage targetPage = pages[Math.Clamp(target, 0, pages.Count - 1)];
            PdfLinkAnnotation annotation = page.AddLinkAnnotation(rect, targetPage);
            annotation.Dictionary.Remove(Appearance);
            annotation.Dictionary[new CosName("Dest")] =
                document.CreateDestination(targetPage, PdfDestinationView.Xyz).Value;
        }
        else if (!string.IsNullOrEmpty(link.Uri))
        {
            // AddLinkAnnotation takes absolute URIs and rewrites them in their normal form. A document may
            // hold a relative one, and what it says is written as it stands.
            PdfLinkAnnotation annotation = page.AddLinkAnnotation(rect, PlaceholderUri);
            annotation.Dictionary.Remove(Appearance);
            annotation.Dictionary[new CosName("A")] = new CosDictionary
            {
                [new CosName("S")] = new CosName("URI"),
                [new CosName("URI")] = new CosString(Encoding.UTF8.GetBytes(link.Uri)),
            };
        }
    }
}
