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
using Fop.Svg;
using XRay.Pdf.Fonts;
using XRay.Pdf.Graphics;
using XRay.Pdf.Images;
using XRay.Pdf.Objects;
using PathVerb = Fop.Layout.PathVerb;

namespace Fop.Render.Pdf;

/// <summary>
/// Draws area-tree primitives on a PDF page. Coordinates are the area tree's: millipoints from the
/// top-left corner, with y growing downward. The page's own coordinate system is flipped once at the start,
/// so transforms compose in the area tree's terms, and glyphs and images are flipped back as they are drawn.
/// Colours, opacities and the font are only written when they change.
/// </summary>
internal sealed class PageSurface
{
    /// <summary>Millipoints in a point.</summary>
    public const double MptPerPoint = 1000.0;

    private readonly PdfCanvas canvas;
    private readonly DocumentFonts fonts;
    private static readonly FopColor Black = FopColor.FromRgb(0, 0, 0);

    private readonly Stack<State> saved = new();
    private State state = new(Black, Black, null, 0);

    private readonly record struct State(FopColor Fill, FopColor Stroke, PdfCanvasFont? Font, double FontSize);

    /// <summary>Starts drawing on an empty page.</summary>
    public PageSurface(PdfCanvas canvas, double pageHeightPt, DocumentFonts fonts)
    {
        this.canvas = canvas;
        this.fonts = fonts;
        canvas.Transform(new Matrix(1, 0, 0, -1, 0, pageHeightPt));
    }

    /// <summary>Saves the graphics state.</summary>
    public void Save()
    {
        canvas.SaveState();
        saved.Push(state);
    }

    /// <summary>Restores the graphics state saved last.</summary>
    public void Restore()
    {
        canvas.RestoreState();
        state = saved.Pop();
    }

    /// <summary>Applies a transform, in points, to everything drawn until the state is restored.</summary>
    public void Transform(Matrix matrix) => canvas.Transform(matrix);

    /// <summary>Fills a rectangle.</summary>
    public void FillRectangle(double xMpt, double yMpt, double widthMpt, double heightMpt, FopColor color)
    {
        SetFill(color);
        Rectangle(xMpt, yMpt, widthMpt, heightMpt);
        canvas.Fill();
    }

    /// <summary>Outlines a rectangle with a solid line.</summary>
    public void StrokeRectangle(double xMpt, double yMpt, double widthMpt, double heightMpt, FopColor color, double widthPt)
    {
        Save();
        SetStroke(color);
        canvas.SetLineWidth(widthPt);
        Rectangle(xMpt, yMpt, widthMpt, heightMpt);
        canvas.Stroke();
        Restore();
    }

    /// <summary>Intersects the clip with a rectangle; the caller has saved the graphics state.</summary>
    public void ClipRectangle(double xMpt, double yMpt, double widthMpt, double heightMpt)
    {
        Rectangle(xMpt, yMpt, widthMpt, heightMpt);
        canvas.Clip();
        canvas.EndPath();
    }

    /// <summary>Intersects the clip with each outline; the caller has saved the graphics state.</summary>
    public void Clip(IReadOnlyList<ClipPath> clips)
    {
        foreach (ClipPath clip in clips)
        {
            if (!BuildPath(clip.Segments))
            {
                // An empty outline clips everything away.
                canvas.Rectangle(0, 0, 0, 0);
            }

            canvas.Clip(Rule(clip.EvenOdd));
            canvas.EndPath();
        }
    }

    /// <summary>Fills and strokes a path as its paint says; its clips are the caller's business.</summary>
    public void DrawPath(VectorPath path)
    {
        if (path.FillColor is { } fill)
        {
            SetFill(fill);
            if (BuildPath(path.Segments))
            {
                canvas.Fill(Rule(path.EvenOdd));
            }
        }

        if (path.StrokeColor is not { } stroke || path.StrokeWidthMpt <= 0)
        {
            return;
        }

        Save();
        SetStroke(stroke);
        canvas.SetLineWidth(Math.Max(0.1, path.StrokeWidthMpt / MptPerPoint));
        canvas.SetLineCap(path.Cap switch
        {
            SvgLineCap.Round => LineCap.Round,
            SvgLineCap.Square => LineCap.ProjectingSquare,
            _ => LineCap.Butt,
        });
        canvas.SetLineJoin(path.Join switch
        {
            SvgLineJoin.Round => LineJoin.Round,
            SvgLineJoin.Bevel => LineJoin.Bevel,
            _ => LineJoin.Miter,
        });
        canvas.SetMiterLimit(Math.Max(1, path.MiterLimit));
        SetDashes(path.DashesMpt, path.DashOffsetMpt);
        if (BuildPath(path.Segments))
        {
            canvas.Stroke();
        }

        Restore();
    }

    /// <summary>Draws an image into a rectangle.</summary>
    public void DrawImage(PdfImage image, double xMpt, double yMpt, double widthMpt, double heightMpt)
        => DrawImage(image, new Matrix(
            widthMpt / MptPerPoint, 0, 0, heightMpt / MptPerPoint, xMpt / MptPerPoint, yMpt / MptPerPoint));

    /// <summary>
    /// Draws an image into the area <paramref name="matrix"/> maps the unit square to, with the image's
    /// top-left corner at (0,0).
    /// </summary>
    public void DrawImage(PdfImage image, Matrix matrix)
    {
        // Opacity is the image's own; the alpha of the colour used last must not carry over.
        SetFill(FopColor.FromRgb(state.Fill.Red, state.Fill.Green, state.Fill.Blue));
        canvas.SaveState();

        // PDF's unit square has the image's bottom-left corner at (0,0).
        canvas.Transform(new Matrix(
            matrix.A, matrix.B, -matrix.C, -matrix.D, matrix.E + matrix.C, matrix.F + matrix.D));
        canvas.DrawImage(image);
        canvas.RestoreState();
    }

    /// <summary>Draws the glyphs of a run, upright at its baseline origin.</summary>
    public void DrawText(TextRun run)
    {
        EmbeddedFace face = fonts.Get(run.Font);
        double size = run.Font.SizePoints;
        double y = run.BaselineYMpt / MptPerPoint;
        SetFill(run.Color);
        if (state.Font != face.Font || state.FontSize != size)
        {
            canvas.SetFont(face.Font, size);
            state = state with { Font = face.Font, FontSize = size };
        }

        // Tracking goes between the glyphs, as the layout engine measures it.
        double spacing = run.LetterSpacingMpt / MptPerPoint;
        if (spacing != 0)
        {
            canvas.SetCharacterSpacing(spacing);
        }

        double x = run.XMpt / MptPerPoint;
        foreach ((string text, bool hasGlyphs) in face.Split(run.Text, spacing != 0))
        {
            if (hasGlyphs)
            {
                canvas.BeginText();
                canvas.SetTextMatrix(new Matrix(1, 0, 0, -1, x, y));
                canvas.ShowText(face.Metrics.ToFontText(text));
                canvas.EndText();
            }
            else
            {
                DrawMissingGlyphs(face, text, x, y, size, spacing);
            }

            x += (face.Metrics.MeasureWidth(text) * size / face.Metrics.UnitsPerEm) + (spacing * text.Length);
        }

        if (spacing != 0)
        {
            canvas.SetCharacterSpacing(0);
        }
    }

    // The canvas refuses a character the font has no glyph for, so the glyph that stands for a missing one
    // (usually a box) is drawn as an outline. An invisible space under it carries the characters
    // themselves, so they can still be searched for and copied.
    private void DrawMissingGlyphs(EmbeddedFace face, string text, double x, double y, double size, double spacing)
    {
        double advance = (face.Metrics.MissingGlyphWidth * size / face.Metrics.UnitsPerEm) + spacing;
        if (face.Font.CanEncode(" "))
        {
            canvas.BeginMarkedContent("Span", new CosDictionary
            {
                [new CosName("ActualText")] =
                    new CosString([0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes(text)]),
            });
            canvas.BeginText();
            canvas.SetTextRenderingMode(TextRenderingMode.Invisible);
            canvas.SetTextMatrix(new Matrix(1, 0, 0, -1, x, y));
            canvas.ShowText(" ");
            canvas.SetTextRenderingMode(TextRenderingMode.Fill);
            canvas.EndText();
            canvas.EndMarkedContent();
        }

        for (int i = 0; i < text.Length; i += char.IsSurrogatePair(text, i) ? 2 : 1)
        {
            canvas.SaveState();
            canvas.Transform(new Matrix(size, 0, 0, -size, x, y));
            if (face.TraceMissingGlyph(canvas))
            {
                canvas.Fill();
            }

            canvas.RestoreState();
            x += advance;
        }
    }

    private void SetFill(FopColor color)
    {
        if (color.Alpha != state.Fill.Alpha)
        {
            canvas.SetFillAlpha(color.Alpha / 255.0);
        }

        if ((color.Red, color.Green, color.Blue) != (state.Fill.Red, state.Fill.Green, state.Fill.Blue))
        {
            canvas.SetFillColor(ToPdfColor(color));
        }

        state = state with { Fill = color };
    }

    private void SetStroke(FopColor color)
    {
        if (color.Alpha != state.Stroke.Alpha)
        {
            canvas.SetStrokeAlpha(color.Alpha / 255.0);
        }

        if ((color.Red, color.Green, color.Blue) != (state.Stroke.Red, state.Stroke.Green, state.Stroke.Blue))
        {
            canvas.SetStrokeColor(ToPdfColor(color));
        }

        state = state with { Stroke = color };
    }

    private void SetDashes(IReadOnlyList<double> dashesMpt, double offsetMpt)
    {
        double[] dashes = [.. dashesMpt.Select(d => Math.Max(0, d / MptPerPoint))];
        double length = dashes.Sum() * (dashes.Length % 2 == 0 ? 1 : 2);
        if (length <= 0)
        {
            return;
        }

        // The phase cannot be negative, so it is brought into the pattern.
        double phase = offsetMpt / MptPerPoint % length;
        canvas.SetDashPattern(dashes, phase < 0 ? phase + length : phase);
    }

    private void Rectangle(double xMpt, double yMpt, double widthMpt, double heightMpt)
        => canvas.Rectangle(xMpt / MptPerPoint, yMpt / MptPerPoint, widthMpt / MptPerPoint, heightMpt / MptPerPoint);

    /// <summary>
    /// Builds a path from area-tree segments, converting quadratic Beziers to cubics. Returns
    /// <c>false</c>, with no path begun, when it has no drawable segments.
    /// </summary>
    private bool BuildPath(IReadOnlyList<PathSegment> segments)
    {
        if (!segments.Any(s => s.Verb is PathVerb.LineTo or PathVerb.QuadTo or PathVerb.CubicTo))
        {
            return false;
        }

        double curX = 0, curY = 0, startX = 0, startY = 0;
        bool begun = false;
        foreach (PathSegment segment in segments)
        {
            double x0 = segment.X0 / MptPerPoint, y0 = segment.Y0 / MptPerPoint;
            double x1 = segment.X1 / MptPerPoint, y1 = segment.Y1 / MptPerPoint;
            double x2 = segment.X2 / MptPerPoint, y2 = segment.Y2 / MptPerPoint;
            if (!begun && segment.Verb is not PathVerb.MoveTo)
            {
                canvas.MoveTo(0, 0);
            }

            begun = true;
            switch (segment.Verb)
            {
                case PathVerb.MoveTo:
                    canvas.MoveTo(x0, y0);
                    (curX, curY) = (startX, startY) = (x0, y0);
                    break;

                case PathVerb.LineTo:
                    canvas.LineTo(x0, y0);
                    (curX, curY) = (x0, y0);
                    break;

                case PathVerb.CubicTo:
                    canvas.CurveTo(x0, y0, x1, y1, x2, y2);
                    (curX, curY) = (x2, y2);
                    break;

                case PathVerb.QuadTo:
                    // Promote the quadratic to a cubic about the current point.
                    canvas.CurveTo(
                        curX + (2.0 / 3.0 * (x0 - curX)), curY + (2.0 / 3.0 * (y0 - curY)),
                        x1 + (2.0 / 3.0 * (x0 - x1)), y1 + (2.0 / 3.0 * (y0 - y1)),
                        x1, y1);
                    (curX, curY) = (x1, y1);
                    break;

                case PathVerb.Close:
                    canvas.ClosePath();
                    (curX, curY) = (startX, startY);
                    break;
            }
        }

        return true;
    }

    private static FillRule Rule(bool evenOdd) => evenOdd ? FillRule.EvenOdd : FillRule.NonZero;

    private static PdfColor ToPdfColor(FopColor color)
        => PdfColor.FromRgb(color.Red / 255f, color.Green / 255f, color.Blue / 255f);
}
