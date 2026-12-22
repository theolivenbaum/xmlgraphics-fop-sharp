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

using System.IO.Compression;
using System.Text;
using Fop.Fo;
using Fop.Svg;
using Xunit;

namespace Fop.Layout.Tests;

/// <summary>
/// Tests for an SVG document as the source of <c>fo:external-graphic</c>: it is recognised by content,
/// sized from its own width and height, and carried as a <see cref="VectorGraphic"/> on the image.
/// </summary>
public sealed class SvgExternalGraphicTests
{
    private static readonly FakeFontMeasurer Measurer = new();

    private const string Shapes =
        "<rect width=\"100\" height=\"50\" fill=\"red\" stroke=\"blue\" stroke-width=\"2\"/>"
        + "<text x=\"10\" y=\"20\" font-size=\"12\">Hi</text>";

    private static string Svg(string content, string size = "width=\"100\" height=\"50\"") =>
        $"<svg xmlns=\"http://www.w3.org/2000/svg\" {size} viewBox=\"0 0 100 50\">{content}</svg>";

    private static ImageRun LayOut(byte[]? resolved, string attributes = "", string src = "figure-1",
        string before = "")
    {
        string fo = $"""
            <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format">
              <fo:layout-master-set>
                <fo:simple-page-master master-name="p" page-width="1000pt" page-height="1000pt">
                  <fo:region-body/>
                </fo:simple-page-master>
              </fo:layout-master-set>
              <fo:page-sequence master-reference="p">
                <fo:flow flow-name="xsl-region-body">
                  {before}<fo:block><fo:external-graphic src="{src}" {attributes}/></fo:block>
                </fo:flow>
              </fo:page-sequence>
            </fo:root>
            """;
        var engine = new LayoutEngine(Measurer)
        {
            ResourceResolver = ResourceResolvers.FromDelegate(
                _ => resolved is null ? null : new MemoryStream(resolved, writable: false)),
        };
        return Assert.Single(engine.LayOut(FoTreeBuilder.ParseString(fo)).Pages[0].Images);
    }

    private static ImageRun LayOut(string svg, string attributes = "") =>
        LayOut(Encoding.UTF8.GetBytes(svg), attributes);

    [Fact]
    public void ResolvedSvgIsSizedFromItselfAndCarriesItsItemsInOrder()
    {
        ImageRun image = LayOut(Svg(Shapes));

        Assert.Equal(100_000, image.WidthMpt, 1);
        Assert.Equal(50_000, image.HeightMpt, 1);
        Assert.Collection(image.Graphic!.Items,
            item => Assert.IsType<GraphicPath>(item),
            item => Assert.IsType<GraphicText>(item));
    }

    [Fact]
    public void PhysicalUnitsGiveTheIntrinsicSize()
    {
        ImageRun image = LayOut(Svg(Shapes, "width=\"25.4mm\" height=\"0.5in\""));
        Assert.Equal(72_000, image.WidthMpt, 1);
        Assert.Equal(36_000, image.HeightMpt, 1);
    }

    [Fact]
    public void StrokesAndFontsScaleWithTheContentSize()
    {
        ImageRun image = LayOut(Svg(Shapes), "content-width=\"300pt\"");

        Assert.Equal(150_000, image.HeightMpt, 1);
        VectorPath path = Assert.IsType<GraphicPath>(image.Graphic!.Items[0]).Path;
        TextRun text = Assert.IsType<GraphicText>(image.Graphic.Items[1]).Run;
        Assert.Equal(6_000, path.StrokeWidthMpt, 1);
        Assert.Equal(36_000, text.Font.SizeMpt, 1);
        Assert.Equal(30_000, text.XMpt, 1);
        Assert.Equal(60_000, text.BaselineYMpt, 1);
    }

    [Fact]
    public void ItemsArePositionedFromTheImageCorner()
    {
        ImageRun image = LayOut(Encoding.UTF8.GetBytes(Svg(Shapes)),
            before: "<fo:block space-after=\"100pt\">x</fo:block>");
        Assert.True(image.YMpt > 100_000);
        Assert.Equal(0, Assert.IsType<GraphicPath>(image.Graphic!.Items[0]).Path.Segments[0].Y0, 1);
    }

    [Fact]
    public void SvgIsReadFromAFile()
    {
        string path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        File.WriteAllText(path, Svg(Shapes));
        try
        {
            Assert.NotNull(LayOut(resolved: null, src: path).Graphic);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SvgIsReadFromADataUri()
    {
        string data = Convert.ToBase64String(Encoding.UTF8.GetBytes(Svg(Shapes)));
        Assert.NotNull(LayOut(resolved: null, src: "data:image/svg+xml;base64," + data).Graphic);
    }

    [Fact]
    public void CompressedAndUtf16SvgAreRecognised()
    {
        var zipped = new MemoryStream();
        using (var gzip = new GZipStream(zipped, CompressionMode.Compress))
        {
            gzip.Write(Encoding.UTF8.GetBytes(Svg(Shapes)));
        }

        Assert.NotNull(LayOut(zipped.ToArray()).Graphic);

        byte[] utf16 = [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(Svg(Shapes))];
        Assert.NotNull(LayOut(utf16).Graphic);
    }

    [Theory]
    [InlineData("<html><body/></html>")]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\"><rect")]
    [InlineData("not markup")]
    public void AnythingElseStaysAPlainImage(string content)
    {
        ImageRun image = LayOut(content);
        Assert.Null(image.Graphic);
        Assert.NotNull(image.SourceBytes);
    }

    [Fact]
    public void RotatedTextKeepsItsTransform()
    {
        ImageRun image = LayOut(Svg("<text transform=\"translate(50 25) rotate(90)\" font-size=\"10\">Up</text>"));
        TextRun run = Assert.IsType<GraphicText>(Assert.Single(image.Graphic!.Items)).Run;
        Assert.Equal(50_000, run.XMpt, 1);
        Assert.Equal(10_000, run.Font.SizeMpt, 1);
        Assert.Equal(1, run.Transform.B, 6);
        Assert.Equal(-1, run.Transform.C, 6);
    }

    [Fact]
    public void TextLengthStretchesGlyphsOrSpacing()
    {
        double natural = Measurer.MeasureWidthMpt("Text", new FontKey("Arial", 10_000, 400, FontStyle.Normal));
        double target = natural * 2 / 1000;
        string text = FormattableString.Invariant(
            $"<text font-family=\"Arial\" font-size=\"10\" textLength=\"{target}\" lengthAdjust=\"KIND\">Text</text>");

        TextRun Run(string kind) => Assert.IsType<GraphicText>(
            Assert.Single(LayOut(Svg(text.Replace("KIND", kind))).Graphic!.Items)).Run;

        Assert.Equal(2, Run("spacingAndGlyphs").Transform.A, 4);
        Assert.Equal(natural / 3, Run("spacing").LetterSpacingMpt, 1);
    }

    [Fact]
    public void ImageInSvgMapsTheUnitSquareToItsRectangle()
    {
        ImageRun image = LayOut(Svg(
            "<image x=\"10\" y=\"5\" width=\"40\" height=\"20\" preserveAspectRatio=\"none\" href=\"data:;base64,AQID\"/>"
            + "<image width=\"10\" height=\"10\" href=\"file:///etc/hostname\"/>"));

        // The second one points outside the drawing and is not followed.
        var picture = Assert.IsType<GraphicImage>(Assert.Single(image.Graphic!.Items));
        Assert.Equal(new byte[] { 1, 2, 3 }, picture.Bytes);
        Assert.Equal((40_000d, 20_000d, 10_000d, 5_000d), (picture.A, picture.D, picture.E, picture.F));
    }
}
