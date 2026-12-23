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
using Fop.Layout;
using XRay.Pdf;
using XRay.Pdf.Fonts;
using XRay.Pdf.Graphics;
using PathVerb = XRay.Pdf.Graphics.PathVerb;

namespace Fop.Render.Pdf;

/// <summary>The fonts of one document being written; each face is embedded once, as a subset.</summary>
internal sealed class DocumentFonts(PdfDocument document, FontMeasurer measurer)
{
    private readonly Dictionary<FontFace, EmbeddedFace> faces = [];

    /// <summary>The embedded face of a font.</summary>
    /// <exception cref="InvalidOperationException">The font cannot be embedded, for example because its licence bits forbid it.</exception>
    public EmbeddedFace Get(FontKey font)
    {
        FontFace metrics = measurer.GetFace(font);
        if (!faces.TryGetValue(metrics, out EmbeddedFace? face))
        {
            try
            {
                face = new EmbeddedFace(document.EmbedFont(metrics.EmbeddableData, ColorGlyphs.Monochrome), metrics);
            }
            catch (ArgumentException e)
            {
                throw new InvalidOperationException(
                    $"The font '{measurer.ResolveFaceName(font)}' of the family '{font.Family}' cannot be used in a PDF. {e.Message}", e);
            }

            faces.Add(metrics, face);
        }

        return face;
    }
}

/// <summary>A face embedded in a document: the font text is shown with, and the metrics layout measured it with.</summary>
internal sealed class EmbeddedFace(PdfCanvasFont font, FontFace metrics)
{
    private GlyphOutline? missing;
    private Matrix glyphSpace;

    /// <summary>The font to show text with.</summary>
    public PdfCanvasFont Font { get; } = font;

    /// <summary>The metrics of the face.</summary>
    public FontFace Metrics { get; } = metrics;

    /// <summary>
    /// Splits a text into stretches the font has glyphs for and stretches it has none for, and, when it is
    /// <paramref name="spaced"/>, after each surrogate pair: layout counts letter spacing per UTF-16 unit,
    /// a PDF viewer per glyph.
    /// </summary>
    public IEnumerable<(string Text, bool HasGlyphs)> Split(string text, bool spaced)
    {
        bool surrogates = text.Any(char.IsSurrogate);
        if (!(surrogates && spaced) && Font.CanEncode(Metrics.ToFontText(text)) && !(surrogates && HasLoneSurrogate(text)))
        {
            yield return (text, true);
            yield break;
        }

        int start = 0;
        bool current = true;
        for (int i = 0; i < text.Length;)
        {
            bool valid = Rune.TryGetRuneAt(text, i, out Rune rune);
            int length = valid ? rune.Utf16SequenceLength : 1;
            bool has = valid && Font.CanEncode(Metrics.ToFontText(text.Substring(i, length)));
            if (has != current && i > start)
            {
                yield return (text[start..i], current);
                start = i;
            }

            current = has;
            i += length;
            if (spaced && length == 2)
            {
                yield return (text[start..i], current);
                start = i;
            }
        }

        if (start < text.Length)
        {
            yield return (text[start..], current);
        }
    }

    /// <summary>
    /// Adds the outline of the glyph for missing characters to the canvas's path, in an em of size 1 with y
    /// growing upward. Returns <c>false</c>, with no path begun, when that glyph is blank.
    /// </summary>
    public bool TraceMissingGlyph(PdfCanvas canvas)
    {
        if (missing is null)
        {
            missing = new GlyphOutline();
            if (Font.Font is PdfType0Font { DescendantFont.Program: { } program })
            {
                program.GetOutline(0, missing);
                glyphSpace = program.FontMatrix;
            }
        }

        PathView path = missing.Path;
        if (path.IsEmpty)
        {
            return false;
        }

        int point = 0;
        PathPoint current = default;
        foreach (PathVerb verb in path.Verbs)
        {
            switch (verb)
            {
                case PathVerb.MoveTo:
                    current = Next(path);
                    canvas.MoveTo(current.X, current.Y);
                    break;

                case PathVerb.LineTo:
                    current = Next(path);
                    canvas.LineTo(current.X, current.Y);
                    break;

                case PathVerb.QuadTo:
                    PathPoint control = Next(path), end = Next(path);
                    canvas.CurveTo(
                        current.X + (2.0 / 3.0 * (control.X - current.X)), current.Y + (2.0 / 3.0 * (control.Y - current.Y)),
                        end.X + (2.0 / 3.0 * (control.X - end.X)), end.Y + (2.0 / 3.0 * (control.Y - end.Y)),
                        end.X, end.Y);
                    current = end;
                    break;

                case PathVerb.CubicTo:
                    PathPoint first = Next(path), second = Next(path);
                    current = Next(path);
                    canvas.CurveTo(first.X, first.Y, second.X, second.Y, current.X, current.Y);
                    break;

                case PathVerb.Close:
                    canvas.ClosePath();
                    break;
            }
        }

        return true;

        PathPoint Next(PathView view)
        {
            PathPoint p = view.Points[point++];
            return new PathPoint(p.X * glyphSpace.A, p.Y * glyphSpace.D);
        }
    }

    // X-Ray.Pdf shows a lone surrogate as U+FFFD, which the font may well have a glyph for.
    private static bool HasLoneSurrogate(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(text[i]))
            {
                return true;
            }
        }

        return false;
    }
}
