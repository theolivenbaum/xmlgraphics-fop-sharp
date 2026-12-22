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

using Xunit;

namespace Fop.Svg.Tests;

/// <summary>Tests for clips, paint servers, stroke styles, images and text fitting in <see cref="SvgParser"/>.</summary>
public class SvgPaintTests
{
    private static SvgGraphic Parse(string content) => SvgParser.Parse(
        "<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" "
        + $"viewBox=\"0 0 100 100\">{content}</svg>");

    private static readonly string Hatch =
        "<defs><pattern id=\"p\" patternUnits=\"userSpaceOnUse\" width=\"10\" height=\"10\">"
        + "<path d=\"M0 0H10\" fill=\"none\" stroke=\"red\"/></pattern></defs>";

    [Fact]
    public void StrokeStyleIsReadAndScaled()
    {
        SvgShape shape = Assert.Single(Parse(
            "<g transform=\"scale(2)\" fill-rule=\"evenodd\"><path d=\"M0 0H9\" stroke=\"red\" stroke-dasharray=\"3 1 2\" "
            + "stroke-dashoffset=\"1\" stroke-linecap=\"round\" stroke-linejoin=\"bevel\" stroke-miterlimit=\"7\"/></g>").Shapes);

        Assert.True(shape.EvenOdd);
        Assert.Equal([6, 2, 4, 6, 2, 4], shape.Dashes);
        Assert.Equal(2, shape.DashOffset);
        Assert.Equal(SvgLineCap.Round, shape.Cap);
        Assert.Equal(SvgLineJoin.Bevel, shape.Join);
        Assert.Equal(7, shape.MiterLimit);
    }

    [Fact]
    public void ClipsNestAndAreShared()
    {
        SvgGraphic graphic = Parse(
            "<clipPath id=\"a\"><rect width=\"50\" height=\"50\" fill=\"none\"/></clipPath>"
            + "<clipPath id=\"b\"><circle r=\"9\" clip-rule=\"evenodd\"/></clipPath>"
            + "<g clip-path=\"url(#a)\"><rect width=\"9\" height=\"9\"/><rect width=\"9\" height=\"9\"/>"
            + "<rect width=\"9\" height=\"9\" clip-path=\"url('#b')\"/></g>");

        Assert.Single(graphic.Items[0].Clips);
        Assert.Same(graphic.Items[0].Clips, graphic.Items[1].Clips);
        Assert.Equal(2, graphic.Items[2].Clips.Count);
        Assert.True(graphic.Items[2].Clips[1].EvenOdd);
    }

    [Fact]
    public void PatternRepeatsOverTheShapeAndIsClippedToIt()
    {
        SvgGraphic graphic = Parse(Hatch + "<rect x=\"1\" y=\"1\" width=\"28\" height=\"18\" fill=\"url(#p)\"/>");

        SvgShape hatch = Assert.Single(graphic.Shapes);
        Assert.Null(hatch.Fill);
        Assert.Equal(255, hatch.Stroke!.Red);
        Assert.Equal(3 * 2, hatch.Segments.Count(s => s.Verb == SvgVerb.MoveTo));
        Assert.Equal(1, Assert.Single(hatch.Clips).Segments[0].X0);
    }

    [Fact]
    public void PatternWithTooManyTilesPaintsItsColour()
    {
        SvgGraphic graphic = Parse(
            "<pattern id=\"p\" patternUnits=\"userSpaceOnUse\" width=\"0.01\" height=\"0.01\">"
            + "<rect width=\"1\" height=\"1\" fill=\"#102030\"/></pattern>"
            + "<rect width=\"100\" height=\"100\" fill=\"url(#p)\"/>");
        SvgShape shape = Assert.Single(graphic.Shapes);
        Assert.Equal((0x10, 0x20, 0x30), (shape.Fill!.Red, shape.Fill.Green, shape.Fill.Blue));
        Assert.Empty(shape.Clips);
    }

    [Fact]
    public void GradientPaintsTheMeanOfItsStops()
    {
        SvgGraphic graphic = Parse(
            "<linearGradient id=\"s\"><stop stop-color=\"white\"/><stop offset=\"1\" stop-color=\"black\"/></linearGradient>"
            + "<linearGradient id=\"g\" xlink:href=\"#s\"/><rect width=\"9\" height=\"9\" fill=\"url(#g)\"/>");
        Assert.Equal(127, Assert.Single(graphic.Shapes).Fill!.Red);
    }

    [Theory]
    [InlineData("<pattern id=\"p\" width=\"1\" height=\"1\"><rect width=\"9\" height=\"9\" fill=\"url(#p)\"/></pattern>")]
    [InlineData("<linearGradient id=\"p\" xlink:href=\"#p\"/>")]
    [InlineData("<clipPath id=\"p\"><rect width=\"9\" height=\"9\" clip-path=\"url(#p)\"/></clipPath>")]
    public void SelfReferencesEnd(string definition)
    {
        Parse(definition + "<rect width=\"9\" height=\"9\" fill=\"url(#p)\" clip-path=\"url(#p)\"/>");
    }

    [Fact]
    public void DeepNestingEnds()
    {
        const int depth = 5000;
        Assert.Empty(Parse(string.Concat(Enumerable.Repeat("<g>", depth)) + "<rect width=\"9\" height=\"9\"/>"
            + string.Concat(Enumerable.Repeat("</g>", depth))).Items);
    }

    [Fact]
    public void ItemsKeepDocumentOrder()
    {
        SvgGraphic graphic = Parse(
            "<text>a</text><image width=\"1\" height=\"1\" xlink:href=\"data:,x\"/><rect width=\"9\" height=\"9\"/>"
            + "<rect width=\"9\" height=\"9\" display=\"none\"/>");
        Assert.Equal([typeof(SvgTextItem), typeof(SvgImage), typeof(SvgShape)], graphic.Items.Select(i => i.GetType()));
    }

    [Fact]
    public void PreservedSpaceIsKept()
    {
        Assert.Equal("a  b ", Assert.Single(Parse("<text xml:space=\"preserve\">a  b </text>").Texts).Text);
        Assert.Equal("a b", Assert.Single(Parse("<text>a  b </text>").Texts).Text);
    }
}
