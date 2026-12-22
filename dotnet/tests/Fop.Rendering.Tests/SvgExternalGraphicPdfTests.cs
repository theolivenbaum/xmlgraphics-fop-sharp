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
using Fop.Layout;
using Fop.Render.Pdf;
using Xunit;

namespace Fop.Rendering.Tests;

/// <summary>
/// An SVG <c>fo:external-graphic</c> is drawn, not replaced with the grey placeholder of an unreadable
/// image. The native renderer's inflated content stream shows which operators were written.
/// </summary>
public class SvgExternalGraphicPdfTests
{
    private const string Svg = """
        <svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" width="100" height="100">
          <defs>
            <clipPath id="c"><rect x="10" y="10" width="50" height="50"/></clipPath>
            <pattern id="p" patternUnits="userSpaceOnUse" width="5" height="5">
              <path d="M0 0H5" stroke="green"/>
            </pattern>
          </defs>
          <path clip-path="url(#c)" d="M0 0H90V90H0ZM20 20H40V40H20Z" fill="#0080ff" fill-rule="evenodd"/>
          <rect width="20" height="20" fill="url(#p)"/>
          <path d="M0 50H100M0 60H100" stroke="red" stroke-width="2" stroke-dasharray="0 4" stroke-linecap="round"/>
          <text transform="translate(50 50) rotate(90)" font-size="10">Turned</text>
          <image x="5" y="5" width="10" height="10" xlink:href="data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVQI12P4z8AAAAMBAQAY3Y2wAAAAAElFTkSuQmCC"/>
          <rect width="5" height="5" fill="#123456" fill-opacity="0"/>
        </svg>
        """;

    private static string Fo(int copies = 1) =>
        """
        <fo:root xmlns:fo="http://www.w3.org/1999/XSL/Format">
          <fo:layout-master-set>
            <fo:simple-page-master master-name="p" page-width="200pt" page-height="200pt"><fo:region-body/></fo:simple-page-master>
          </fo:layout-master-set>
          <fo:page-sequence master-reference="p"><fo:flow flow-name="xsl-region-body">
        """
        + string.Concat(Enumerable.Repeat("<fo:block><fo:external-graphic src=\"figure\"/></fo:block>", copies))
        + "</fo:flow></fo:page-sequence></fo:root>";

    private static FopProcessor Processor() => new()
    {
        ResourceResolver = ResourceResolvers.FromDelegate(
            _ => new MemoryStream(Encoding.UTF8.GetBytes(Svg), writable: false)),
    };

    /// <summary>The PDF's text with every deflated stream appended in the clear.</summary>
    private static string Native(string fo)
    {
        byte[] pdf = Processor().ConvertNative(fo);
        string raw = Encoding.Latin1.GetString(pdf);
        var text = new StringBuilder(raw);
        for (int at = raw.IndexOf("/FlateDecode"); at >= 0; at = raw.IndexOf("/FlateDecode", at + 1))
        {
            int start = raw.IndexOf(">>\nstream\n", at) + ">>\nstream\n".Length;
            using var zlib = new ZLibStream(new MemoryStream(pdf, start, pdf.Length - start), CompressionMode.Decompress);
            using var clear = new MemoryStream();
            zlib.CopyTo(clear);
            text.Append(Encoding.Latin1.GetString(clear.ToArray()));
        }

        return text.ToString();
    }

    private static int Count(string text, string part) => text.Split(part).Length - 1;

    [Fact]
    public void NativeRendererDrawsTheSvg()
    {
        string pdf = Native(Fo());

        Assert.DoesNotContain("0.9 0.9 0.9 rg", pdf);      // the placeholder
        Assert.Contains("0 0.502 1 rg", pdf);
        Assert.Contains("f*\n", pdf);
        Assert.Contains("W n\n", pdf);
        Assert.Contains("[0 4] 0 d\n1 J 0 j 4 M\n", pdf);
        Assert.Contains("0 -1 1 0 50 150 Tm\n", pdf);     // a quarter turn clockwise
        Assert.Contains(" Do Q\n", pdf);
        Assert.DoesNotContain("0.0706 0.2039 0.3373 rg", pdf); // the transparent rectangle
        Assert.Equal(Count(pdf, "q\n") + Count(pdf, "q 1 0 0 1") + Count(pdf, " Do Q\n"), Count(pdf, "Q\n"));
    }

    [Fact]
    public void AnImageDrawnTwiceIsEmbeddedOnce()
    {
        string once = Native(Fo());
        string twice = Native(Fo(copies: 2));
        Assert.Equal(Count(once, "/Subtype /Image"), Count(twice, "/Subtype /Image"));
        Assert.Equal(2, Count(twice, " Do Q\n"));
    }

    [Fact]
    public void PdfSharpRendererDrawsTheSvg()
    {
        byte[] pdf = Processor().Convert(Fo());
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(pdf, 0, 5));
        Assert.Contains("/Subtype/Image", Encoding.Latin1.GetString(pdf).Replace("/Subtype /Image", "/Subtype/Image"));
    }
}
