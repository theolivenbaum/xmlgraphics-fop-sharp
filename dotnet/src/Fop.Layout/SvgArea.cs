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

using Fop.Fo;

using System.IO.Compression;
using System.Xml;
using Fop.Svg;

namespace Fop.Layout;

/// <summary>
/// Bridges <c>Fop.Svg</c> to the area tree: parses embedded SVG markup and maps its user-space
/// geometry onto a positioned viewport rectangle (in millipoints), producing area-tree
/// <see cref="VectorPath"/>s and <see cref="TextRun"/>s. The SVG viewBox is scaled (non-uniformly,
/// matching the <c>preserveAspectRatio="none"</c>-style fit the caller already chose by computing the
/// viewport size) onto the target rectangle; stroke widths and font sizes scale by the geometric-mean
/// of the axis scales.
/// </summary>
internal static class SvgArea
{
    private const double MptPerPoint = 1000.0;
    private const long MaxUnzippedBytes = 256L * 1024 * 1024;

    /// <summary>
    /// Parses <paramref name="svgXml"/> and returns its natural size in millipoints (intrinsic
    /// width/height, treating SVG user units/points as points), or <c>null</c> when the markup cannot
    /// be parsed or has no usable size.
    /// </summary>
    public static (double WidthMpt, double HeightMpt)? IntrinsicSizeMpt(string svgXml)
    {
        SvgGraphic? graphic = TryParse(svgXml);
        if (graphic is null || graphic.IntrinsicWidth <= 0 || graphic.IntrinsicHeight <= 0)
        {
            return null;
        }

        return (graphic.IntrinsicWidth * MptPerPoint, graphic.IntrinsicHeight * MptPerPoint);
    }

    /// <summary>Parses SVG markup, returning <c>null</c> on any failure (rendering is best-effort).</summary>
    public static SvgGraphic? TryParse(string svgXml)
    {
        if (string.IsNullOrWhiteSpace(svgXml))
        {
            return null;
        }

        try
        {
            return SvgParser.Parse(svgXml);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Loads an SVG image from its bytes or file, or returns <c>null</c> when the source is not an SVG
    /// document. The content decides, not the name: the start must look like XML (or gzip, for .svgz)
    /// before anything is parsed.
    /// </summary>
    public static SvgGraphic? TryLoad(string? path, byte[]? bytes)
    {
        try
        {
            using Stream? source = bytes is not null ? new MemoryStream(bytes, writable: false)
                : !string.IsNullOrEmpty(path) && File.Exists(path) ? File.OpenRead(path)
                : null;
            if (source is null)
            {
                return null;
            }

            Span<byte> head = stackalloc byte[256];
            head = head[..source.ReadAtLeast(head, head.Length, throwOnEndOfStream: false)];
            source.Position = 0;
            if (head.StartsWith((ReadOnlySpan<byte>)[0x1F, 0x8B]))
            {
                using var unzipped = new MemoryStream();
                using (var gzip = new GZipStream(source, CompressionMode.Decompress))
                {
                    CopyAtMost(gzip, unzipped, MaxUnzippedBytes);
                }

                return ParseDocument(unzipped);
            }

            return LooksLikeXml(head) ? ParseDocument(source) : null;
        }
        catch (Exception)
        {
            // Best-effort, like every image: what cannot be read is drawn as a placeholder.
            return null;
        }
    }

    private static SvgGraphic? ParseDocument(Stream source)
    {
        source.Position = 0;
        using (var reader = XmlReader.Create(source, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore }))
        {
            if (reader.MoveToContent() != XmlNodeType.Element || reader.LocalName != "svg")
            {
                return null;
            }
        }

        source.Position = 0;
        return SvgParser.Parse(source);
    }

    /// <summary>Whether the first character after a byte order mark and white space is "&lt;".</summary>
    private static bool LooksLikeXml(ReadOnlySpan<byte> head)
    {
        foreach (byte b in head)
        {
            // The bytes of the UTF-8 and UTF-16 marks, and the zero half of a UTF-16 character.
            if (b is 0xEF or 0xBB or 0xBF or 0xFE or 0xFF or 0 or (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            {
                continue;
            }

            return b == (byte)'<';
        }

        return false;
    }

    private static void CopyAtMost(Stream from, Stream to, long limit)
    {
        byte[] buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = from.Read(buffer)) > 0)
        {
            total += read;
            if (total > limit)
            {
                throw new InvalidDataException("The compressed SVG is too large.");
            }

            to.Write(buffer, 0, read);
        }
    }

    /// <summary>
    /// Maps a parsed <paramref name="graphic"/> onto the viewport rectangle whose top-left is
    /// (<paramref name="leftMpt"/>, <paramref name="topMpt"/>) and whose size is
    /// (<paramref name="widthMpt"/>, <paramref name="heightMpt"/>), all in millipoints.
    /// </summary>
    public static IReadOnlyList<GraphicItem> Place(SvgGraphic graphic, double leftMpt, double topMpt,
        double widthMpt, double heightMpt, IFontMeasurer? measurer = null, IImageResolver? images = null)
    {
        double vbW = graphic.ViewBoxWidth > 0 ? graphic.ViewBoxWidth : 1;
        double vbH = graphic.ViewBoxHeight > 0 ? graphic.ViewBoxHeight : 1;
        double scaleX = widthMpt / vbW;
        double scaleY = heightMpt / vbH;

        // preserveAspectRatio: unless "none" (stretch), scale uniformly (meet = fit, slice = cover)
        // and align the scaled viewBox within the viewport, mirroring the SVG viewport algorithm Batik
        // applies in the original.
        SvgAspectRatio aspect = graphic.AspectRatio;
        if (aspect.Align != SvgAspectAlign.None)
        {
            double s = aspect.Slice ? Math.Max(scaleX, scaleY) : Math.Min(scaleX, scaleY);
            double extraX = widthMpt - vbW * s;
            double extraY = heightMpt - vbH * s;
            leftMpt += AlignFactorX(aspect.Align) * extraX;
            topMpt += AlignFactorY(aspect.Align) * extraY;
            scaleX = s;
            scaleY = s;
        }

        double scaleMean = Math.Sqrt(Math.Abs(scaleX * scaleY));

        double MapX(double ux) => leftMpt + (ux - graphic.ViewBoxX) * scaleX;
        double MapY(double uy) => topMpt + (uy - graphic.ViewBoxY) * scaleY;

        PathSegment Map(SvgPathSegment s) => s.Verb switch
        {
            SvgVerb.MoveTo => PathSegment.Move(MapX(s.X0), MapY(s.Y0)),
            SvgVerb.LineTo => PathSegment.Line(MapX(s.X0), MapY(s.Y0)),
            SvgVerb.QuadTo => PathSegment.Quad(MapX(s.X0), MapY(s.Y0), MapX(s.X1), MapY(s.Y1)),
            SvgVerb.CubicTo => PathSegment.Cubic(
                MapX(s.X0), MapY(s.Y0), MapX(s.X1), MapY(s.Y1), MapX(s.X2), MapY(s.Y2)),
            _ => PathSegment.ClosePath(),
        };

        // Items under one set of clips share the list; keep it shared, so a renderer can tell.
        var clipLists = new Dictionary<IReadOnlyList<SvgClip>, IReadOnlyList<ClipPath>>(
            ReferenceEqualityComparer.Instance);
        IReadOnlyList<ClipPath> MapClips(IReadOnlyList<SvgClip> clips)
        {
            if (clips.Count == 0)
            {
                return [];
            }

            if (!clipLists.TryGetValue(clips, out IReadOnlyList<ClipPath>? mapped))
            {
                mapped = [.. clips.Select(c => new ClipPath([.. c.Segments.Select(Map)], c.EvenOdd))];
                clipLists[clips] = mapped;
            }

            return mapped;
        }

        var decoded = new Dictionary<string, byte[]?>(StringComparer.Ordinal);
        var items = new List<GraphicItem>(graphic.Items.Count);
        foreach (SvgItem item in graphic.Items)
        {
            switch (item)
            {
                case SvgShape shape:
                    items.Add(new GraphicPath(new VectorPath([.. shape.Segments.Select(Map)], shape.Fill, shape.Stroke,
                        shape.StrokeWidth * scaleMean)
                    {
                        EvenOdd = shape.EvenOdd,
                        DashesMpt = [.. shape.Dashes.Select(d => d * scaleMean)],
                        DashOffsetMpt = shape.DashOffset * scaleMean,
                        Cap = shape.Cap,
                        Join = shape.Join,
                        MiterLimit = shape.MiterLimit,
                        Clips = MapClips(shape.Clips),
                    }));
                    break;

                case SvgTextItem text:
                    items.Add(new GraphicText(
                        PlaceText(text, MapX(text.X), MapY(text.Y), scaleX, scaleY, scaleMean, measurer),
                        MapClips(text.Clips)));
                    break;

                case SvgImage image:
                    if (!decoded.TryGetValue(image.Href, out byte[]? bytes))
                    {
                        bytes = decoded[image.Href] = DecodeImage(image.Href);
                    }

                    if (bytes is not null)
                    {
                        (double x, double y, double w, double h) = FitImage(image, bytes, images);
                        SvgMatrix m = image.Matrix;
                        (double ex, double ey) = m.Apply(x, y);
                        items.Add(new GraphicImage(bytes,
                            m.A * w * scaleX, m.B * w * scaleY, m.C * h * scaleX, m.D * h * scaleY,
                            MapX(ex), MapY(ey), MapClips(image.Clips)));
                    }

                    break;
            }
        }

        return items;
    }

    /// <summary>
    /// Places a text run: its transform and the viewport scale, <c>textLength</c> fitting, and the shift
    /// left of the anchor for middle/end alignment (along the baseline, so rotated text aligns too).
    /// </summary>
    private static TextRun PlaceText(SvgTextItem text, double x, double y, double scaleX, double scaleY,
        double scaleMean, IFontMeasurer? measurer)
    {
        var font = new FontKey(text.FontFamily, text.FontSize * scaleMean, text.Bold ? 700 : 400,
            text.Italic ? FontStyle.Italic : FontStyle.Normal);

        SvgMatrix m = text.Transform;
        double fx = scaleX / scaleMean, fy = scaleY / scaleMean;
        double a = m.A * fx, b = m.B * fy, c = m.C * fx, d = m.D * fy;

        double spacing = 0;
        if (measurer is not null && (text.TextLength is not null || text.Anchor != SvgTextAnchor.Start))
        {
            double width = measurer.MeasureWidthMpt(text.Text, font);
            if (text.TextLength is double length && width > 0)
            {
                double target = length * scaleMean;
                if (text.StretchGlyphs)
                {
                    a *= target / width;
                    b *= target / width;
                }
                else if (text.Text.Length > 1)
                {
                    spacing = (target - width) / (text.Text.Length - 1);
                    width = target;
                }
            }

            double shift = text.Anchor switch
            {
                SvgTextAnchor.Middle => width / 2,
                SvgTextAnchor.End => width,
                _ => 0,
            };
            x -= a * shift;
            y -= b * shift;
        }

        // Rounding noise from the transforms must not turn upright text into transformed text.
        bool upright = Math.Abs(a - 1) < 1e-6 && Math.Abs(d - 1) < 1e-6 && Math.Abs(b) < 1e-6 && Math.Abs(c) < 1e-6;
        return new TextRun(x, y, text.Text, font, text.Fill, spacing)
        {
            Transform = upright ? GlyphTransform.Identity : new GlyphTransform(a, b, c, d),
        };
    }

    /// <summary>The bytes of an embedded image, or <c>null</c>: a drawing does not reach outside itself.</summary>
    private static byte[]? DecodeImage(string href)
    {
        if (!href.StartsWith("data:", StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            return new Fop.Util.DataURIResolver().Resolve(href);
        }
        catch (Exception e) when (e is ArgumentException or FormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// Where the picture sits in its rectangle under <c>preserveAspectRatio</c>. <c>slice</c> is fitted
    /// like <c>meet</c>, and an unreadable size fills the rectangle.
    /// </summary>
    private static (double X, double Y, double W, double H) FitImage(SvgImage image, byte[] bytes,
        IImageResolver? images)
    {
        if (image.AspectRatio.Align == SvgAspectAlign.None
            || images?.Resolve(null, bytes) is not { WidthMpt: > 0, HeightMpt: > 0 } size)
        {
            return (0, 0, image.Width, image.Height);
        }

        double s = Math.Min(image.Width / size.WidthMpt, image.Height / size.HeightMpt);
        double w = size.WidthMpt * s, h = size.HeightMpt * s;
        return (AlignFactorX(image.AspectRatio.Align) * (image.Width - w),
            AlignFactorY(image.AspectRatio.Align) * (image.Height - h), w, h);
    }

    /// <summary>The horizontal alignment fraction (0=min, 0.5=mid, 1=max) of an aspect alignment.</summary>
    private static double AlignFactorX(SvgAspectAlign a) => a switch
    {
        SvgAspectAlign.XMinYMin or SvgAspectAlign.XMinYMid or SvgAspectAlign.XMinYMax => 0.0,
        SvgAspectAlign.XMaxYMin or SvgAspectAlign.XMaxYMid or SvgAspectAlign.XMaxYMax => 1.0,
        _ => 0.5,
    };

    /// <summary>The vertical alignment fraction (0=min, 0.5=mid, 1=max) of an aspect alignment.</summary>
    private static double AlignFactorY(SvgAspectAlign a) => a switch
    {
        SvgAspectAlign.XMinYMin or SvgAspectAlign.XMidYMin or SvgAspectAlign.XMaxYMin => 0.0,
        SvgAspectAlign.XMinYMax or SvgAspectAlign.XMidYMax or SvgAspectAlign.XMaxYMax => 1.0,
        _ => 0.5,
    };
}
