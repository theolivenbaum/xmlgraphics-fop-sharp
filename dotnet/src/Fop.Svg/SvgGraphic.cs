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

namespace Fop.Svg;

/// <summary>The drawing verb of an <see cref="SvgPathSegment"/>.</summary>
public enum SvgVerb
{
    /// <summary>Start a new subpath at (X0,Y0).</summary>
    MoveTo,

    /// <summary>Straight line to (X0,Y0).</summary>
    LineTo,

    /// <summary>Quadratic Bezier: control (X0,Y0), end (X1,Y1).</summary>
    QuadTo,

    /// <summary>Cubic Bezier: controls (X0,Y0),(X1,Y1), end (X2,Y2).</summary>
    CubicTo,

    /// <summary>Close the current subpath.</summary>
    Close,
}

/// <summary>
/// One segment of a parsed SVG path, in the document's user coordinate space (all element transforms
/// already applied). Which point fields matter depends on <see cref="Verb"/>.
/// </summary>
public readonly record struct SvgPathSegment(
    SvgVerb Verb, double X0 = 0, double Y0 = 0, double X1 = 0, double Y1 = 0, double X2 = 0, double Y2 = 0);

/// <summary>
/// One clipping region: whatever it applies to paints only inside <paramref name="Segments"/>.
/// </summary>
/// <param name="Segments">The clip outline, in user coordinates.</param>
/// <param name="EvenOdd">Whether the outline uses the even-odd rule instead of nonzero winding.</param>
public sealed record SvgClip(IReadOnlyList<SvgPathSegment> Segments, bool EvenOdd);

/// <summary>Something an SVG document paints; a document is an ordered list of these.</summary>
public abstract record SvgItem
{
    /// <summary>The clips in force, all of which apply. Items under the same clips share the list.</summary>
    public IReadOnlyList<SvgClip> Clips { get; init; } = [];
}

/// <summary>The SVG <c>stroke-linecap</c> values.</summary>
public enum SvgLineCap
{
    /// <summary>The stroke ends at the end point (the default).</summary>
    Butt,

    /// <summary>The stroke ends in a half circle.</summary>
    Round,

    /// <summary>The stroke extends half its width past the end point.</summary>
    Square,
}

/// <summary>The SVG <c>stroke-linejoin</c> values.</summary>
public enum SvgLineJoin
{
    /// <summary>A sharp corner, up to the miter limit (the default).</summary>
    Miter,

    /// <summary>A rounded corner.</summary>
    Round,

    /// <summary>A cut-off corner.</summary>
    Bevel,
}

/// <summary>
/// A single filled and/or stroked shape from an SVG document, reduced to a flat path in user
/// coordinates. <see cref="Fill"/>/<see cref="Stroke"/> are <c>null</c> when that paint is absent
/// (<c>none</c>). <see cref="StrokeWidth"/> is in user units (with any element-transform scale already
/// folded in).
/// </summary>
/// <param name="Segments">The path segments, in user coordinates.</param>
/// <param name="Fill">The resolved fill colour (alpha-composited with opacity), or <c>null</c>.</param>
/// <param name="Stroke">The resolved stroke colour (alpha-composited with opacity), or <c>null</c>.</param>
/// <param name="StrokeWidth">The stroke width in user units.</param>
public sealed record SvgShape(
    IReadOnlyList<SvgPathSegment> Segments,
    FopColor? Fill,
    FopColor? Stroke,
    double StrokeWidth) : SvgItem
{
    /// <summary>Whether the fill uses the even-odd rule instead of nonzero winding.</summary>
    public bool EvenOdd { get; init; }

    /// <summary>The dash lengths in user units (an even count), or empty for a solid stroke.</summary>
    public IReadOnlyList<double> Dashes { get; init; } = [];

    /// <summary>Where in the dash pattern the stroke starts, in user units.</summary>
    public double DashOffset { get; init; }

    /// <summary>The line cap.</summary>
    public SvgLineCap Cap { get; init; }

    /// <summary>The line join.</summary>
    public SvgLineJoin Join { get; init; }

    /// <summary>The miter limit (the SVG default is 4).</summary>
    public double MiterLimit { get; init; } = 4;
}

/// <summary>
/// An embedded image. <paramref name="Matrix"/> maps the image rectangle, (0,0) to
/// (<paramref name="Width"/>, <paramref name="Height"/>), to user coordinates.
/// </summary>
/// <param name="Href">The image reference; only "data:" references are self-contained.</param>
/// <param name="Matrix">Maps the image rectangle to user coordinates.</param>
/// <param name="Width">The rectangle's width before the transform.</param>
/// <param name="Height">The rectangle's height before the transform.</param>
/// <param name="AspectRatio">How the image fits the rectangle.</param>
public sealed record SvgImage(
    string Href, SvgMatrix Matrix, double Width, double Height, SvgAspectRatio AspectRatio) : SvgItem;

/// <summary>
/// A run of SVG <c>&lt;text&gt;</c> content positioned at its anchor point in user coordinates; the
/// anchor is the text baseline origin.
/// </summary>
/// <param name="X">Baseline-origin x in user coordinates.</param>
/// <param name="Y">Baseline-origin y in user coordinates.</param>
/// <param name="Text">The text content.</param>
/// <param name="FontFamily">The resolved font family.</param>
/// <param name="FontSize">The font size in user units.</param>
/// <param name="Fill">The fill colour (defaulting to black).</param>
/// <param name="Bold">Whether the font weight is bold (>= 700).</param>
/// <param name="Italic">Whether the font style is italic/oblique.</param>
/// <param name="Anchor">The text-anchor (start/middle/end) governing horizontal alignment to (X,Y).</param>
public sealed record SvgTextItem(
    double X,
    double Y,
    string Text,
    string FontFamily,
    double FontSize,
    FopColor Fill,
    bool Bold,
    bool Italic,
    SvgTextAnchor Anchor) : SvgItem
{
    /// <summary>
    /// The rotation, skew or unequal scaling of the glyphs about the anchor, with the uniform scale
    /// (already in <see cref="FontSize"/>) and the translation removed. Identity for upright text.
    /// </summary>
    public SvgMatrix Transform { get; init; } = SvgMatrix.Identity;

    /// <summary>The width the text is fitted to (<c>textLength</c>), in the units of <see cref="FontSize"/>.</summary>
    public double? TextLength { get; init; }

    /// <summary>Whether fitting stretches the glyphs too (<c>spacingAndGlyphs</c>) or only the spacing.</summary>
    public bool StretchGlyphs { get; init; }
}

/// <summary>
/// The alignment part of an SVG <c>preserveAspectRatio</c>: how the (uniformly scaled) viewBox is
/// positioned within the viewport. <see cref="None"/> means non-uniform scaling to fill the viewport.
/// </summary>
public enum SvgAspectAlign
{
    /// <summary>No uniform scaling: stretch each axis to fill the viewport (<c>preserveAspectRatio="none"</c>).</summary>
    None,

    XMinYMin, XMidYMin, XMaxYMin,
    XMinYMid, XMidYMid, XMaxYMid,
    XMinYMax, XMidYMax, XMaxYMax,
}

/// <summary>
/// A parsed SVG <c>preserveAspectRatio</c>: the alignment plus whether the meet (fit inside, may
/// letterbox) or slice (cover, may clip) scaling rule applies. The SVG default is
/// <c>xMidYMid meet</c>.
/// </summary>
/// <param name="Align">The alignment, or <see cref="SvgAspectAlign.None"/> for non-uniform fill.</param>
/// <param name="Slice"><c>true</c> for the <c>slice</c> rule (cover), <c>false</c> for <c>meet</c>.</param>
public readonly record struct SvgAspectRatio(SvgAspectAlign Align, bool Slice)
{
    /// <summary>The SVG default: <c>xMidYMid meet</c> (uniform scale, centred, letterboxed).</summary>
    public static readonly SvgAspectRatio Default = new(SvgAspectAlign.XMidYMid, Slice: false);

    /// <summary>
    /// Parses a <c>preserveAspectRatio</c> value (e.g. <c>"xMidYMid meet"</c>, <c>"none"</c>,
    /// <c>"xMinYMax slice"</c>), ignoring a leading <c>defer</c> keyword. Falls back to
    /// <see cref="Default"/> for an unset or unrecognised value.
    /// </summary>
    public static SvgAspectRatio Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return Default;
        }

        string[] tokens = value.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        int i = 0;
        if (i < tokens.Length && tokens[i].Equals("defer", StringComparison.OrdinalIgnoreCase))
        {
            i++;
        }

        if (i >= tokens.Length)
        {
            return Default;
        }

        SvgAspectAlign align = tokens[i].ToLowerInvariant() switch
        {
            "none" => SvgAspectAlign.None,
            "xminymin" => SvgAspectAlign.XMinYMin,
            "xmidymin" => SvgAspectAlign.XMidYMin,
            "xmaxymin" => SvgAspectAlign.XMaxYMin,
            "xminymid" => SvgAspectAlign.XMinYMid,
            "xmidymid" => SvgAspectAlign.XMidYMid,
            "xmaxymid" => SvgAspectAlign.XMaxYMid,
            "xminymax" => SvgAspectAlign.XMinYMax,
            "xmidymax" => SvgAspectAlign.XMidYMax,
            "xmaxymax" => SvgAspectAlign.XMaxYMax,
            _ => SvgAspectAlign.XMidYMid,
        };

        bool slice = i + 1 < tokens.Length && tokens[i + 1].Equals("slice", StringComparison.OrdinalIgnoreCase);
        return new SvgAspectRatio(align, slice);
    }
}

/// <summary>The SVG <c>text-anchor</c> values: where the anchor point sits relative to the text.</summary>
public enum SvgTextAnchor
{
    /// <summary>The anchor is the start of the text (the default).</summary>
    Start,

    /// <summary>The anchor is the horizontal centre of the text.</summary>
    Middle,

    /// <summary>The anchor is the end of the text.</summary>
    End,
}

/// <summary>
/// A parsed SVG document flattened into renderer-neutral primitives. Geometry is expressed in the
/// document's user (viewBox) coordinate space; a consumer scales the view-box rectangle
/// onto its target viewport. <see cref="IntrinsicWidth"/>/<see cref="IntrinsicHeight"/> are the
/// document's natural size (from the <c>width</c>/<c>height</c> attributes, falling back to the
/// view-box extent) used when the embedding context does not specify a size.
/// </summary>
/// <param name="IntrinsicWidth">Natural width in points (user units treated as points).</param>
/// <param name="IntrinsicHeight">Natural height in points.</param>
/// <param name="ViewBoxX">viewBox min-x.</param>
/// <param name="ViewBoxY">viewBox min-y.</param>
/// <param name="ViewBoxWidth">viewBox width.</param>
/// <param name="ViewBoxHeight">viewBox height.</param>
/// <param name="AspectRatio">The <c>preserveAspectRatio</c> governing how the viewBox fits the viewport.</param>
/// <param name="Items">Everything the document paints, in paint order.</param>
public sealed record SvgGraphic(
    double IntrinsicWidth,
    double IntrinsicHeight,
    double ViewBoxX,
    double ViewBoxY,
    double ViewBoxWidth,
    double ViewBoxHeight,
    SvgAspectRatio AspectRatio,
    IReadOnlyList<SvgItem> Items)
{
    /// <summary>The filled/stroked shapes, in document order.</summary>
    public IReadOnlyList<SvgShape> Shapes => [.. Items.OfType<SvgShape>()];

    /// <summary>The text runs, in document order.</summary>
    public IReadOnlyList<SvgTextItem> Texts => [.. Items.OfType<SvgTextItem>()];
}
