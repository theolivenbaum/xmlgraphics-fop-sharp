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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Fop.Imaging;
using SkiaSharp;
using Xunit;

namespace Fop.Rendering.Tests;

/// <summary>
/// Tests the SkiaSharp-backed image pipeline in <c>Fop.Imaging</c>: pixel size from the codec, the
/// declared resolution read from each format's own header (always converted to DPI), and decoding to
/// RGB plus an alpha plane.
/// </summary>
public class ImageDimensionsTests
{
    private static byte[] Encode(SKEncodedImageFormat format, byte alpha = 255)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(4, 3, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        bitmap.Erase(new SKColor(10, 20, 30, alpha));
        using SKData data = bitmap.Encode(format, 90);
        return data.ToArray();
    }

    private static uint Crc32(ReadOnlySpan<byte> bytes)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte b in bytes)
        {
            crc ^= b;
            for (int k = 0; k < 8; k++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
            }
        }

        return ~crc;
    }

    private static byte[] BigEndian(uint v) => [(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v];

    // Inserts a pHYs chunk right after IHDR (8-byte signature + 25-byte IHDR chunk).
    private static byte[] WithPhys(byte[] png, uint x, uint y, byte unit)
    {
        byte[] body = [.. "pHYs"u8.ToArray(), .. BigEndian(x), .. BigEndian(y), unit];
        byte[] chunk = [.. BigEndian(9), .. body, .. BigEndian(Crc32(body))];
        return [.. png[..33], .. chunk, .. png[33..]];
    }

    // Replaces the JPEG's leading APP0 (if any) by a JFIF APP0 with the given density.
    private static byte[] WithJfif(byte[] jpeg, byte units, ushort x, ushort y)
    {
        int rest = 2;
        if (jpeg[2] == 0xFF && jpeg[3] == 0xE0)
        {
            rest = 4 + ((jpeg[4] << 8) | jpeg[5]);
        }

        byte[] app0 =
        [
            0xFF, 0xE0, 0x00, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0x00, 0x01, 0x02, units,
            (byte)(x >> 8), (byte)x, (byte)(y >> 8), (byte)y, 0x00, 0x00,
        ];
        return [0xFF, 0xD8, .. app0, .. jpeg[rest..]];
    }

    // Inserts an EXIF APP1 (big-endian TIFF, IFD0 with XResolution, YResolution, ResolutionUnit) after SOI.
    private static byte[] WithExif(byte[] jpeg, uint dpi, ushort unit)
    {
        var tiff = new List<byte> { (byte)'M', (byte)'M', 0x00, 0x2A, 0x00, 0x00, 0x00, 0x08, 0x00, 0x03 };
        const uint rationalAt = 8 + 2 + (3 * 12) + 4;
        void Entry(ushort tag, ushort type, uint value)
        {
            tiff.AddRange([(byte)(tag >> 8), (byte)tag, (byte)(type >> 8), (byte)type, 0, 0, 0, 1]);
            tiff.AddRange(BigEndian(value));
        }

        Entry(282, 5, rationalAt);
        Entry(283, 5, rationalAt + 8);
        tiff.AddRange([0x01, 0x28, 0x00, 0x03, 0, 0, 0, 1, (byte)(unit >> 8), (byte)unit, 0, 0]);
        tiff.AddRange(BigEndian(0)); // no next IFD
        tiff.AddRange(BigEndian(dpi));
        tiff.AddRange(BigEndian(1));
        tiff.AddRange(BigEndian(dpi));
        tiff.AddRange(BigEndian(1));

        byte[] payload = [.. "Exif\0\0"u8.ToArray(), .. tiff];
        int length = payload.Length + 2;
        byte[] app1 = [0xFF, 0xE1, (byte)(length >> 8), (byte)length, .. payload];
        return [0xFF, 0xD8, .. app1, .. jpeg[2..]];
    }

    [Fact]
    public void PngWithoutPhysHasUnknownResolution()
    {
        ImageDimensions? dims = ImageDimensions.TryRead(null, Encode(SKEncodedImageFormat.Png));
        Assert.Equal(new ImageDimensions(4, 3, 0, 0), dims);
    }

    [Fact]
    public void PngPhysIsConvertedFromPixelsPerMetreToDpi()
    {
        // 11811 px/m = 300 dpi (to within the metre/inch rounding).
        ImageDimensions dims = ImageDimensions.TryRead(null, WithPhys(Encode(SKEncodedImageFormat.Png), 11811, 5906, 1))!.Value;
        Assert.Equal(4, dims.Width);
        Assert.Equal(300, dims.HorizontalResolution, 0);
        Assert.Equal(150, dims.VerticalResolution, 0);
        Assert.Equal(4 * 72.0 / dims.HorizontalResolution * 1000.0, dims.WidthMpt());
    }

    [Fact]
    public void PngPhysAspectRatioOnlyIsUnknownResolution()
    {
        ImageDimensions dims = ImageDimensions.TryRead(null, WithPhys(Encode(SKEncodedImageFormat.Png), 2, 1, 0))!.Value;
        Assert.Equal(0, dims.HorizontalResolution);
        Assert.Equal(0, dims.VerticalResolution);
    }

    [Theory]
    [InlineData(1, 300, 300.0)]
    [InlineData(2, 100, 254.0)]
    [InlineData(0, 1, 0.0)]
    public void JpegJfifDensity(byte units, ushort density, double expectedDpi)
    {
        ImageDimensions dims = ImageDimensions.TryRead(null, WithJfif(Encode(SKEncodedImageFormat.Jpeg), units, density, density))!.Value;
        Assert.Equal((4, 3), (dims.Width, dims.Height));
        Assert.Equal(expectedDpi, dims.HorizontalResolution, 6);
        Assert.Equal(expectedDpi, dims.VerticalResolution, 6);
    }

    [Theory]
    [InlineData(2, 200u, 200.0)]
    [InlineData(3, 100u, 254.0)]
    public void JpegExifResolution(ushort unit, uint value, double expectedDpi)
    {
        byte[] jpeg = Encode(SKEncodedImageFormat.Jpeg);
        if (jpeg[2] == 0xFF && jpeg[3] == 0xE0)
        {
            jpeg = [0xFF, 0xD8, .. jpeg[(4 + ((jpeg[4] << 8) | jpeg[5]))..]]; // drop JFIF so EXIF is read
        }

        ImageDimensions dims = ImageDimensions.TryRead(null, WithExif(jpeg, value, unit))!.Value;
        Assert.Equal(expectedDpi, dims.HorizontalResolution, 6);
        Assert.Equal(expectedDpi, dims.VerticalResolution, 6);
    }

    [Fact]
    public void UnrecognisedBytesYieldNull()
    {
        Assert.Null(ImageDimensions.TryRead(null, [1, 2, 3, 4, 5, 6, 7, 8, 9]));
        Assert.Null(ImageDimensions.TryRead(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".png"), null));
    }

    [Fact]
    public async Task ReadAsyncThrowsOnUnrecognisedBytes()
    {
        using var stream = new MemoryStream([1, 2, 3, 4, 5, 6, 7, 8, 9]);
        await Assert.ThrowsAsync<InvalidDataException>(() => ImageDimensions.ReadAsync(stream));
    }

    [Fact]
    public async Task ReadAsyncReadsAStream()
    {
        using var stream = new MemoryStream(WithPhys(Encode(SKEncodedImageFormat.Png), 11811, 11811, 1));
        ImageDimensions dims = await ImageDimensions.ReadAsync(stream);
        Assert.Equal((4, 3), (dims.Width, dims.Height));
        Assert.Equal(300, dims.HorizontalResolution, 0);
    }

    [Fact]
    public void RasterImageDecodesUnpremultipliedRgbAndAlpha()
    {
        EmbeddableImage image = RasterImage.Load(null, Encode(SKEncodedImageFormat.Png, alpha: 128))!;
        Assert.Equal(ImageEncoding.Rgb, image.Encoding);
        Assert.Equal(4 * 3 * 3, image.Data.Length);
        Assert.Equal(new byte[] { 10, 20, 30 }, image.Data[..3]);
        Assert.NotNull(image.Alpha);
        Assert.All(image.Alpha!, a => Assert.Equal(128, a));
    }

    [Fact]
    public void RasterImageOpaqueHasNoAlpha()
    {
        EmbeddableImage image = RasterImage.Load(null, Encode(SKEncodedImageFormat.Png))!;
        Assert.Null(image.Alpha);
        Assert.True(image.Data.Chunk(3).All(px => px.SequenceEqual(new byte[] { 10, 20, 30 })));
    }

    [Fact]
    public void RasterImageDecodesWebp()
    {
        EmbeddableImage image = RasterImage.Load(null, Encode(SKEncodedImageFormat.Webp))!;
        Assert.Equal((4, 3), (image.Width, image.Height));
        Assert.Equal(ImageEncoding.Rgb, image.Encoding);
    }
}
