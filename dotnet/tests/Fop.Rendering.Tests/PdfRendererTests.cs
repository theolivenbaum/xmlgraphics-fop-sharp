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

using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using Fop.Colors;
using Fop.Fo;
using Fop.Layout;
using Fop.Render.Pdf;
using Fop.Svg;
using XRay.Pdf;
using XRay.Pdf.Annotations;
using XRay.Pdf.Images;
using XRay.Pdf.Objects;
using XRay.Pdf.Rendering;
using XRay.Pdf.Text;
using Xunit;
using PathVerb = Fop.Layout.PathVerb;

namespace Fop.Rendering.Tests;

/// <summary>Tests of what the default renderer writes, read back and drawn with X-Ray.Pdf.</summary>
public class PdfRendererTests
{
    private static readonly FopColor Black = FopColor.FromRgb(0, 0, 0);
    private static readonly FontKey Sans = new("Helvetica", 20_000, 400, FontStyle.Normal);

    [Fact]
    public void PageSizeVersionAndMetadata()
    {
        using PdfDocument document = Render(new PageArea(595_275.6, 841_889.8));

        PdfPage page = Assert.Single(document.Pages);
        Assert.Equal(595.2756, page.MediaBox.Width, 4);
        Assert.Equal(841.8898, page.MediaBox.Height, 4);
        Assert.Equal(new PdfVersion(1, 7), document.Version);
        Assert.Equal("FOP.Sharp", document.Properties.Producer);
        Assert.NotNull(document.Properties.CreationDate);
    }

    [Fact]
    public void ARunEndsWhereLayoutMeasuredIt()
    {
        const string Text = "Illegal, immaterial — Wrocław αβγ";
        var page = new PageArea(500_000, 100_000);
        page.Add(new TextRun(10_000, 50_000, Text, Sans, Black));

        using PdfDocument document = Render(page);
        TextPage text = document.Pages[0].ExtractText();
        Assert.Equal(Text, text.Text.TrimEnd());
        TextGlyph last = text.Glyphs[^1];
        double end = 10 + (new FontMeasurer().MeasureWidthMpt(Text, Sans) / 1000);
        Assert.Equal(end, last.Quad.Bounds.Right, 2);
    }

    [Fact]
    public void FontsAreEmbeddedOnceAsSubsets()
    {
        var page = new PageArea(200_000, 100_000);
        page.Add(new TextRun(10_000, 30_000, "one", Sans, Black));
        page.Add(new TextRun(10_000, 60_000, "two", Sans with { SizeMpt = 9_000 }, Black));

        string pdf = Encoding.Latin1.GetString(RenderBytes(page));
        Assert.True(pdf.Length < 30_000, $"The font is not a subset: {pdf.Length} bytes.");
        using PdfDocument document = Render(page);
        var fonts = (CosDictionary)document.Resolve(document.Pages[0].Resources![new CosName("Font")]);
        Assert.Single(fonts);
    }

    [Fact]
    public void PartialOpacityBlendsAndEndsWithItsPath()
    {
        var page = new PageArea(100_000, 100_000);
        page.Add(Square(10, FopColor.FromArgb(0, 0, 0, 128)));
        page.Add(Square(50, Black));

        using PdfDocument document = Render(page);
        Assert.InRange(Pixel(document, 20, 20)[1], 126, 129);
        Assert.Equal(0, Pixel(document, 60, 60)[1]);
        Assert.Equal(255, Pixel(document, 95, 95)[1]);
    }

    [Fact]
    public void ACharacterWithoutAGlyphIsDrawnAndStaysInTheText()
    {
        // LiberationSans has no CJK; its glyph for a missing character is a box.
        const string Text = "a漢b";
        var page = new PageArea(200_000, 100_000);
        page.Add(new TextRun(10_000, 50_000, Text, Sans, Black));

        using PdfDocument document = Render(page);
        TextPage text = document.Pages[0].ExtractText();
        Assert.Contains("漢", text.Text);

        // The b stands where layout put it, and the box between the two leaves ink.
        var measurer = new FontMeasurer();
        double box = 10 + (measurer.MeasureWidthMpt("a", Sans) / 1000);
        double b = 10 + (measurer.MeasureWidthMpt("a漢", Sans) / 1000);
        Assert.Contains(text.Glyphs, g => Math.Abs(g.Origin.X - b) < 0.01);
        Assert.Contains(Enumerable.Range((int)box, (int)(b - box)), x => Pixel(document, x, 43)[1] < 128);
    }

    [Fact]
    public void InternalLinksGoToTheirPageAndUrisAreKeptAsWritten()
    {
        var tree = new AreaTree();
        for (int i = 0; i < 3; i++)
        {
            tree.AddPage(new PageArea(100_000, 100_000));
        }

        tree.Pages[1].Add(new LinkArea(0, 10_000, 50_000, 20_000, Uri: null, TargetPageIndex: 0));
        tree.Pages[1].Add(new LinkArea(0, 40_000, 50_000, 20_000, Uri: null, TargetPageIndex: 2));
        tree.Pages[1].Add(new LinkArea(0, 70_000, 50_000, 20_000, Uri: "../other file.pdf", TargetPageIndex: null));

        using PdfDocument document = new PdfEngine().Open(RenderBytes(tree));
        Assert.Empty(document.Pages[0].Annotations);
        PdfLinkAnnotation[] links = [.. document.Pages[1].Annotations.Cast<PdfLinkAnnotation>()];
        Assert.Equal(3, links.Length);
        Assert.Equal(new PdfRectangle(0, 70, 50, 90), links[0].Rect);
        Assert.Equal(0, Assert.IsType<PdfExplicitDestination>(links[0].Destination).PageIndex);
        Assert.Equal(2, Assert.IsType<PdfExplicitDestination>(links[1].Destination).PageIndex);
        Assert.Equal(PdfDestinationView.Xyz, ((PdfExplicitDestination)links[1].Destination!).View);
        Assert.Equal("../other file.pdf", Assert.IsType<PdfUriAction>(links[2].Action).Uri);
    }

    [Fact]
    public void ASymbolFontIsUsable()
    {
        byte[] font = SymbolFont();
        FopFontResolver.Shared.Registry.RegisterFont(font, "PdfRendererTests Symbol");
        var key = new FontKey("PdfRendererTests Symbol", 20_000, 400, FontStyle.Normal);
        var page = new PageArea(200_000, 100_000);
        page.Add(new TextRun(10_000, 50_000, "HHH", key, Black));

        using PdfDocument document = Render(page);
        Assert.Equal(3, document.Pages[0].ExtractText().Glyphs.Count);
        Assert.Contains(Enumerable.Range(10, 20), x => Pixel(document, x, 43)[1] < 128);
        Assert.Equal(new FontMeasurer().MeasureWidthMpt("HHH", Sans), new FontMeasurer().MeasureWidthMpt("HHH", key));
    }

    [Fact]
    public void AFontWhoseLicenceForbidsEmbeddingIsNamed()
    {
        byte[] font = (byte[])LiberationFontResolver.Instance.GetFont("LiberationSans-Regular").Clone();
        BinaryPrimitives.WriteUInt16BigEndian(font.AsSpan(TableOffset(font, "OS/2") + 8), 2);
        FopFontResolver.Shared.Registry.RegisterFont(font, "PdfRendererTests Restricted");
        var page = new PageArea(200_000, 100_000);
        page.Add(new TextRun(
            10_000, 50_000, "x", new FontKey("PdfRendererTests Restricted", 20_000, 400, FontStyle.Normal), Black));

        var e = Assert.Throws<InvalidOperationException>(() => RenderBytes(page));
        Assert.Contains("PdfRendererTests Restricted", e.Message);
    }

    [Fact]
    public void AFontThatIsReplacedAppliesToAnExistingMeasurer()
    {
        const string Family = "PdfRendererTests Replaced";
        FontRegistry registry = FopFontResolver.Shared.Registry;
        registry.RegisterFont(LiberationFontResolver.Instance.GetFont("LiberationSans-Regular"), Family);
        var measurer = new FontMeasurer();
        var key = new FontKey(Family, 10_000, 400, FontStyle.Normal);
        Assert.Equal(2_221.6796875, measurer.MeasureWidthMpt("i", key));

        registry.RegisterFont(LiberationFontResolver.Instance.GetFont("LiberationMono-Regular"), Family);
        Assert.Equal(6_000.9765625, measurer.MeasureWidthMpt("i", key));
    }

    [Fact]
    public void VerticalMetricsComeFromTheWindowsMetrics()
    {
        var measurer = new FontMeasurer();
        Assert.Equal(18_105.46875, measurer.AscenderMpt(Sans), 6);
        Assert.Equal(4_238.28125, measurer.DescenderMpt(Sans), 6);
        Assert.Equal(13_759.765625, measurer.CapHeightMpt(Sans), 6);
    }

    private static VectorPath Square(double at, FopColor color)
    {
        double a = at * 1000, b = a + 30_000;
        return new VectorPath(
            [
                new PathSegment(PathVerb.MoveTo, a, a), new PathSegment(PathVerb.LineTo, b, a),
                new PathSegment(PathVerb.LineTo, b, b), new PathSegment(PathVerb.LineTo, a, b),
                new PathSegment(PathVerb.Close),
            ],
            color, StrokeColor: null, StrokeWidthMpt: 0);
    }

    private static byte[] RenderBytes(PageArea page)
    {
        var tree = new AreaTree();
        tree.AddPage(page);
        return RenderBytes(tree);
    }

    private static byte[] RenderBytes(AreaTree tree)
    {
        using var output = new MemoryStream();
        new PdfRenderer(new FontMeasurer()).Render(tree, output);
        return output.ToArray();
    }

    private static PdfDocument Render(PageArea page) => new PdfEngine().Open(RenderBytes(page));

    /// <summary>The four bytes of the pixel at a point of the first page, from its top-left corner.</summary>
    private static byte[] Pixel(PdfDocument document, int x, int y)
    {
        using var rasterizer = new SoftwareRasterizer();
        using Bitmap bitmap = rasterizer.Render(document.Pages[0], new RenderOptions().WithDpi(72));
        return bitmap.GetRow(y).Slice(x * 4, 4).ToArray();
    }

    /// <summary>LiberationSans with nothing but its Windows character map, relabelled as a symbol one.</summary>
    private static byte[] SymbolFont()
    {
        byte[] font = (byte[])LiberationFontResolver.Instance.GetFont("LiberationSans-Regular").Clone();
        Span<byte> cmap = font.AsSpan(TableOffset(font, "cmap"));
        for (int i = 0; i < BinaryPrimitives.ReadUInt16BigEndian(cmap[2..]); i++)
        {
            Span<byte> record = cmap[(4 + (i * 8))..];
            bool windows = BinaryPrimitives.ReadUInt32BigEndian(record) == 0x00030001;
            BinaryPrimitives.WriteUInt32BigEndian(record, windows ? 0x00030000u : 0x00020000u + (uint)i);
        }

        return font;
    }

    private static int TableOffset(byte[] font, string tag)
    {
        for (int record = 12; ; record += 16)
        {
            if (Encoding.ASCII.GetString(font, record, 4) == tag)
            {
                return BinaryPrimitives.ReadInt32BigEndian(font.AsSpan(record + 8));
            }
        }
    }
}
