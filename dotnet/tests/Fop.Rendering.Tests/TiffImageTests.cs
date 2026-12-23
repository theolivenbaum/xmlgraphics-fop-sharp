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
using System.IO;
using System.Text;
using Fop.Imaging;
using Fop.Layout;
using Fop.Render.Pdf;
using Fop.Render.Pdf.Native;
using SkiaSharp;
using XRay.Pdf;
using XRay.Pdf.Images;
using XRay.Pdf.Objects;
using Xunit;

namespace Fop.Rendering.Tests;

/// <summary>
/// Tests TIFF support: LibTiff decoding in <c>Fop.Imaging</c>, CCITT Group 4 passthrough in the native
/// renderer, and the same formats through the default renderer.
/// The fixtures are 24x16 images written by Pillow from the same patterns the tests compute.
/// </summary>
public class TiffImageTests
{
    private const int W = 24;
    private const int H = 16;

    private const string G4MinIsBlack =
        "SUkqAHIAAAAjkRyI5BUUOUOJxxOOO0YcTjicfsTjiccVhlyI5EdwRHpxxOOISxSCCE44nHGxZHIjkFRh2R0RyI5RCCaMOJx8442JxxWJxwy5EdyhxBEenHEJYnHFIIITjjYnHFkcgqMOJx2R0RyABABACQAAAQMAAQAAABgAAAABAQMAAQAAABAAAAACAQMAAQAAAAEAAAADAQMAAQAAAAQAAAAGAQMAAQAAAAEAAAARAQQAAQAAAAgAAAAWAQMAAQAAABAAAAAXAQQAAQAAAGoAAAAcAQMAAQAAAAEAAAAAAAAA";

    private const string G4MinIsWhite =
        "SUkqAHIAAAAjkRyI5BUUOUOJxxOOO0YcTjicfsTjiccVhlyI5EdwRHpxxOOISxSCCE44nHGxZHIjkFRh2R0RyI5RCCaMOJx8442JxxWJxwy5EdyhxBEenHEJYnHFIIITjjYnHFkcgqMOJx2R0RyABABACQAAAQMAAQAAABgAAAABAQMAAQAAABAAAAACAQMAAQAAAAEAAAADAQMAAQAAAAQAAAAGAQMAAQAAAAAAAAARAQQAAQAAAAgAAAAWAQMAAQAAABAAAAAXAQQAAQAAAGoAAAAcAQMAAQAAAAEAAAAAAAAA";

    private const string G4Strips =
        "SUkqAJAAAAAjkRyI5BUUOUOJxxOOMAEAECa5HiORHIF2JxxOOKgAgAgmrLkRyI7giPTjiccQlABABCasjojsjkRzYsjkRyCgAgAgJrEdkdEciOUQgmjDiceACACAJrkci5kcsTjhlyI7ABABJqiORHiPkcliccUgghOOMAEAECORHIjkFRhxOOyOiOQAIAIACQAAAQMAAQAAABgAAAABAQMAAQAAABAAAAACAQMAAQAAAAEAAAADAQMAAQAAAAQAAAAGAQMAAQAAAAEAAAARAQQACAAAACIBAAAWAQMAAQAAAAIAAAAXAQQACAAAAAIBAAAcAQMAAQAAAAEAAAAAAAAAEQAAABAAAAARAAAAEQAAABIAAAAPAAAAEwAAABAAAAAIAAAAGQAAACkAAAA6AAAASwAAAF0AAABsAAAAfwAAAA==";

    private const string G3 =
        "SUkqAHwAAAAAEchyHIfABNUOhyHIcgATXHhyHIeABNdzHIchwATVuQ5DsAE1Q8PjkOQ6ABNWOh2OQ5gAjkOQ5D4AJrDsdDkOQAJqQ+PDkPAAmuOTmOQ4AJqY5uQ7ABNUOQ8PjkOgATVjkOh2OYAI5DkOQ+ACaw5DsdDkAAkAAAEDAAEAAAAYAAAAAQEDAAEAAAAQAAAAAgEDAAEAAAABAAAAAwEDAAEAAAADAAAABgEDAAEAAAABAAAAEQEEAAEAAAAIAAAAFgEDAAEAAAAQAAAAFwEEAAEAAABzAAAAHAEDAAEAAAABAAAAAAAAAA==";

    private const string G4At300Dpi =
        "SUkqAHIAAAAjkRyI5BUUOUOJxxOOO0YcTjicfsTjiccVhlyI5EdwRHpxxOOISxSCCE44nHGxZHIjkFRh2R0RyI5RCCaMOJx8442JxxWJxwy5EdyhxBEenHEJYnHFIIITjjYnHFkcgqMOJx2R0RyABABADAAAAQMAAQAAABgAAAABAQMAAQAAABAAAAACAQMAAQAAAAEAAAADAQMAAQAAAAQAAAAGAQMAAQAAAAEAAAARAQQAAQAAAAgAAAAWAQMAAQAAABAAAAAXAQQAAQAAAGoAAAAaAQUAAQAAAAgBAAAbAQUAAQAAABABAAAcAQMAAQAAAAEAAAAoAQMAAQAAAAIAAAAAAAAALAEAAAEAAAAsAQAAAQAAAA==";

    private const string RgbLzw =
        "SUkqAAYFAACAACBAoAAUKAAFB4AA8UAAKDIABkeAAPEYACMoAAUFoAC0yAAZG4ADc8AAeIIAEFGAAjJYAEtQAAoKoAFVaAAtL4AF9kAAyNIAGluAA3OYAHOFgUFA8FBQHg8PA8KCgHhkZVAeA8RkaGFAHi0tA8ZGQHjc3A8eHgHkFBA8jIwHktLA8oKAHlVVA8tLQHl9fA8yMgHmlpA83NwHnNzA+Sh4FQmpB4KB4PBkUZQZB4RjwPCgjB4WlAPDItB4bmQPDw3B4gniKoIPEtGB4oJYPFVQB4tKoPF9aB4yL4PGlkB43NIPHNuB48OYPH2O0wWhQKC0M6DOi0RjIWigeC0WkYWjIoC0bloWjwyC0gm7wngWktBaFGC0qpawKAWl9VR5aBaNJfBaNxkBaOZpBaPBuBaPpzBalAeAoBQeAyCjONSEbvBQGTvh4HgZCMHgbihDwtB4IIyB4Iw3B4JY8B4KBBB4KpGB4LRLB4L5QPUVQeDSWjVF8Hg5mQtJpB4PpuJOcweEOl4MgUJbJCWEbYhQFAlvGJcOCWG4jCXGAliCLQliMMgliWNwligPAliqQQli0Rgli+SwljIUAljSVU0loJY5l9FxkCWPppPkbglkOczZJwxwtBGCgtMu9CNhk0gbxtFQtCCKAtCMLUyDILQoDcLQqjxUBBC0L5GC0MhLC0NJQC0NxVC0OZaC0PBfC0PpkC0QRpC0Q5uTkcwtEioIRgUNIUAoNIWuGGQUDSG4ZDTDw0iCIw0iMKA0ziNIoDINIqjcNNdDSL5BDSMhGDSNJLDSNxQDSOZVDSPBaDSPpfDSQRkDSQ5pDSRhuDSSJzXiAA8BQBT4AoPDMjwG4UReGQ8CCtIjCNNs2U6PAqjJVA3DwL48DwMhBDxgo8DcSw8DmUGUFUPA+loPBBF8PBDmQPBGGkPBIm4PBLHMPBNgAQ4WgUQ4ZAoQ4bg8Q4eBQQ4ghkQ8QkPMpDigKBDirYdXEOL43EPkZD3+Q43EYQ45ksQ48FAQ4+lUQ5BFoQ5Dl8Q5GGQQ5ImkQ5LG4Q5NnMQ6YksGQFEsG4KRwDxLCCFBLCMGU7B4SwoJaKra1ASwv1eMmX3ySw3EESw5kZmBLEsPpQEsQRVbiWhLEYXxLEiZHXmkSxNm4SxQHMSxSgAUobgUUsIlKIIPFKIwUFLLZSxIUoqiMUtRlKL4tFKMgyFLeZS5KUo5kEUuflKPvjEEUBSkOVRSkYWhSkiXxSksZBSk2aQpRQDcFKKUcwpSaJAAULQIIFBaGfT8CgWgUAZC0CqDxXIRhaBfCgLRUS+wyC0DcG4Wgc19M5FoH1+rqm9CgFoIwVQtBIi0duL4WgmxkC0FANJ+w3BaCqHMLQV4ABhhBAUMMIwFBhpSGGFAFAwwqgyGGiYYYXwjDDDIFAYa6BhhuDIMMOYbhhsoGGH0QQwxBCMGG4QYYjBQDDEiKoYYlhaDDE2L4YYoBkDDFKNIYYqhuDDFeOYYZNxpBGAUoYCg0jRDSCqChYQMhpBfB4NIMgRmCBQGkqUaQcyfsuGkH0PA0hBLBb8NJ1o0hIw5EsKoaQmxaDSFAL5/4yBpSsGkK8bkOhzDSFyAAcISwFDhCgBQcIVQPDhUkOEL4MhwopHCt0cIbgoDhDmFocLKRwh9DcOFlY4W8DhEYIwcIkRLDheGOETYqhwwsHCKUXw4RVDIHCK8aQ4RaDcHCLkcw4RfEBAKAAABAwABAAAAGAAAAAEBAwABAAAAEAAAAAIBAwADAAAAhAUAAAMBAwABAAAABQAAAAYBAwABAAAAAgAAABEBBAABAAAACAAAABUBAwABAAAAAwAAABYBAwABAAAAEAAAABcBBAABAAAA/gQAABwBAwABAAAAAQAAAAAAAAAIAAgACAA=";

    private const string RgbaLzw =
        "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";

    private const string GrayRotated180 =
        "SUkqAAgAAAAKAAABBAABAAAAGAAAAAEBBAABAAAAEAAAAAIBAwABAAAACAAAAAMBAwABAAAAAQAAAAYBAwABAAAAAQAAABEBBAABAAAAhgAAABIBAwABAAAAAwAAABYBBAABAAAAEAAAABcBBAABAAAAgAEAABwBAwABAAAAAQAAAAAAAAAABAcLDhIVGRwgJCcrLjI1OT1AREdLTlIJDRAUGBsfIiYpLTE0ODs/QkZJTVFUWFsTFhodISUoLC8zNjo9QUVITE9TVlpeYWUcICMnKi4xNTk8QENHSk5SVVlcYGNnam4mKS0wNDc7PkJGSU1QVFdbXmJmaW1wdHcvMjY6PUFESEtPUlZaXWFkaGtvc3Z6fYE4PD9DRkpOUVVYXF9jZ2pucXV4fH+Dh4pCRUlMUFNXW15iZWlscHN3e36ChYmMkJRLT1JWWV1gZGdrb3J2eX2AhIiLj5KWmZ1UWFtfY2ZqbXF0eHx/g4aKjZGUmJyfo6ZeYWVobHBzd3p+gYWIjJCTl5qeoaWprLBna25ydXl8gISHi46SlZmdoKSnq66ytblxdHh7f4KGiY2RlJibn6Kmqa2xtLi7v8J6fYGFiIyPk5aanaGlqKyvs7a6vsHFyMyDh4qOkZWZnKCjp6qusrW5vMDDx8rO0tWNkJSXm56ipqmtsLS3u77CxsnN0NTX298=";

    private static byte[] Bytes(string base64) => Convert.FromBase64String(base64);

    private static bool Black(int x, int y) => (x * 3 + y * 5) % 7 == 0 || x == y;

    private static (byte R, byte G, byte B) Rgb(int x, int y) => ((byte)(x * 10), (byte)(y * 15), (byte)((x + y) * 5));

    private static bool Bit(EmbeddableImage image, int x, int y)
        => (image.Data[(y * ((image.Width + 7) / 8)) + (x >> 3)] & (0x80 >> (x & 7))) != 0;

    // 1-bit DeviceGray: a 0 bit is black.
    private static void AssertBilevel(EmbeddableImage image, Func<int, int, bool> black)
    {
        Assert.Equal(ImageEncoding.Gray, image.Encoding);
        Assert.Equal(1, image.BitsPerComponent);
        Assert.Equal((W, H), (image.Width, image.Height));
        for (int y = 0; y < H; y++)
        {
            for (int x = 0; x < W; x++)
            {
                Assert.True(black(x, y) == !Bit(image, x, y), $"pixel ({x}, {y})");
            }
        }
    }

    private static string RenderNative(byte[] imageBytes)
    {
        using var output = new MemoryStream();
        new NativePdfRenderer(new FontMeasurer()).Render(Tree(imageBytes), output);
        return Encoding.Latin1.GetString(output.ToArray());
    }

    private static PdfImage RenderDefault(byte[] imageBytes)
    {
        using var output = new MemoryStream();
        new PdfRenderer(new FontMeasurer()).Render(Tree(imageBytes), output);
        PdfDocument document = new PdfEngine().Open(output.ToArray());
        return Assert.Single(document.Pages[0].ExtractImages()).Image;
    }

    private static AreaTree Tree(byte[] imageBytes)
    {
        var tree = new AreaTree();
        var page = new PageArea(100_000, 100_000);
        page.Add(new ImageRun(10_000, 10_000, W * 1000, H * 1000, SourcePath: null, imageBytes));
        tree.AddPage(page);
        return tree;
    }

    [Fact]
    public void Group4SingleStripIsKeptAsCcitt()
    {
        EmbeddableImage image = RasterImage.Load(null, Bytes(G4MinIsBlack))!;
        Assert.Equal(ImageEncoding.Ccitt, image.Encoding);
        Assert.Equal(1, image.BitsPerComponent);
        Assert.Equal(new CcittParameters(K: -1, BlackIs1: true), image.Ccitt);
        Assert.Equal((W, H), (image.Width, image.Height));
    }

    [Fact]
    public void Group4MinIsWhiteHasBlackIs1False()
        => Assert.Equal(new CcittParameters(K: -1, BlackIs1: false), RasterImage.Load(null, Bytes(G4MinIsWhite))!.Ccitt);

    [Fact]
    public void Group4DecodesToTheDrawnPattern() => AssertBilevel(RasterImage.Decode(null, Bytes(G4MinIsBlack))!, Black);

    [Fact]
    public void Group4MinIsWhiteDecodesInverted()
        => AssertBilevel(RasterImage.Decode(null, Bytes(G4MinIsWhite))!, (x, y) => !Black(x, y));

    [Fact]
    public void Group4WithSeveralStripsIsDecoded() => AssertBilevel(RasterImage.Load(null, Bytes(G4Strips))!, Black);

    [Fact]
    public void Group3IsDecoded() => AssertBilevel(RasterImage.Load(null, Bytes(G3))!, Black);

    [Fact]
    public void RgbLzwDecodesExactly()
    {
        EmbeddableImage image = RasterImage.Load(null, Bytes(RgbLzw))!;
        Assert.Equal(ImageEncoding.Rgb, image.Encoding);
        Assert.Null(image.Alpha);
        for (int y = 0; y < H; y++)
        {
            for (int x = 0; x < W; x++)
            {
                int p = ((y * W) + x) * 3;
                Assert.Equal(Rgb(x, y), (image.Data[p], image.Data[p + 1], image.Data[p + 2]));
            }
        }
    }

    [Fact]
    public void RgbaIsUnpremultiplied()
    {
        EmbeddableImage image = RasterImage.Load(null, Bytes(RgbaLzw))!;
        Assert.NotNull(image.Alpha);
        for (int y = 0; y < H; y++)
        {
            for (int x = 0; x < W; x++)
            {
                int p = (y * W) + x;
                Assert.Equal(128 + (x * 5), image.Alpha![p]);
                (byte r, byte g, byte b) = Rgb(x, y);
                Assert.InRange(image.Data[(p * 3) + 0], r - 2, r + 2);
                Assert.InRange(image.Data[(p * 3) + 1], g - 2, g + 2);
                Assert.InRange(image.Data[(p * 3) + 2], b - 2, b + 2);
            }
        }
    }

    [Fact]
    public void OrientationTagIsApplied()
    {
        // Stored left-to-right, top-to-bottom ascending; orientation 3 shows it rotated by 180 degrees.
        EmbeddableImage image = RasterImage.Load(null, Bytes(GrayRotated180))!;
        Assert.Equal(ImageEncoding.Gray, image.Encoding);
        Assert.Equal(8, image.BitsPerComponent);
        Assert.True(image.Data[0] > image.Data[^1]);
        for (int x = 1; x < W; x++)
        {
            Assert.True(image.Data[x] <= image.Data[x - 1], $"first row at {x}");
        }
    }

    [Fact]
    public void TiffDimensionsAndResolution()
    {
        Assert.Equal(new ImageDimensions(W, H, 300, 300), ImageDimensions.TryRead(null, Bytes(G4At300Dpi)));
        Assert.Equal(new ImageDimensions(W, H, 0, 0), ImageDimensions.TryRead(null, Bytes(G4MinIsBlack)));
    }

    [Fact]
    public void TruncatedTiffIsUnreadableNotAnError()
    {
        byte[] truncated = Bytes(G4MinIsBlack)[..12];
        Assert.Null(RasterImage.Load(null, truncated));
        Assert.Null(ImageDimensions.TryRead(null, truncated));
        Assert.Null(PngTranscoder.Transcode(null, truncated));
    }

    [Fact]
    public void NativeRendererEmbedsGroup4AsCcittFaxDecode()
    {
        string pdf = RenderNative(Bytes(G4MinIsBlack));
        Assert.Contains("/Filter /CCITTFaxDecode", pdf);
        Assert.Contains("/DecodeParms << /K -1 /Columns 24 /Rows 16 /BlackIs1 true >>", pdf);
        Assert.Contains("/BitsPerComponent 1", pdf);
        Assert.Contains("/ColorSpace /DeviceGray", pdf);
    }

    [Fact]
    public void NativeRendererEmbedsDecodedBilevelAsOneBitGray()
    {
        string pdf = RenderNative(Bytes(G4Strips));
        Assert.DoesNotContain("CCITTFaxDecode", pdf);
        Assert.Contains("/BitsPerComponent 1 /ColorSpace /DeviceGray /Filter /FlateDecode", pdf);
    }

    [Fact]
    public void DefaultRendererKeepsAGroup4Tiff()
    {
        PdfImage image = RenderDefault(Bytes(G4MinIsBlack));
        Assert.Equal((W, H, 1), (image.Width, image.Height, image.BitsPerComponent));
        Assert.Equal(new CosName("CCITTFaxDecode"), image.Dictionary[new CosName("Filter")]);
    }

    [Fact]
    public void DefaultRendererDrawsTiffWithAlpha()
        => Assert.True(RenderDefault(Bytes(RgbaLzw)).Dictionary.ContainsKey(new CosName("SMask")));

    [Theory]
    [InlineData(SKEncodedImageFormat.Webp)]
    [InlineData(SKEncodedImageFormat.Png)]
    public void DefaultRendererDrawsOtherFormats(SKEncodedImageFormat format)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(W, H, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        bitmap.Erase(new SKColor(10, 20, 30));
        using SKData data = bitmap.Encode(format, 90);
        PdfImage image = RenderDefault(data.ToArray());
        Assert.Equal((W, H), (image.Width, image.Height));
    }

    [Fact]
    public void LayoutKeepsTheTiffResolution()
    {
        ImageIntrinsics size = new ImageSizeResolver().Resolve(null, Bytes(G4At300Dpi))!.Value;
        Assert.Equal(W * 72.0 / 300 * 1000, size.WidthMpt, 0);
        Assert.Equal(H * 72.0 / 300 * 1000, size.HeightMpt, 0);
    }

    [Fact]
    public void PngTranscodeKeepsGreyAndResolution()
    {
        byte[] png = PngTranscoder.Transcode(null, Bytes(G4At300Dpi))!;
        using SKCodec codec = SKCodec.Create(new MemoryStream(png));
        Assert.Equal(SKColorType.Gray8, codec.Info.ColorType);

        ImageDimensions dims = ImageDimensions.TryRead(null, png)!.Value;
        Assert.Equal((W, H), (dims.Width, dims.Height));
        Assert.Equal(300, dims.HorizontalResolution, 0);
        Assert.Equal(300, dims.VerticalResolution, 0);
    }
}
