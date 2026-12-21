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

using BitMiracle.LibTiff.Classic;

namespace Fop.Imaging;

/// <summary>
/// Reads TIFF images, which SkiaSharp does not decode, with
/// <see href="https://github.com/BitMiracle/libtiff.net">LibTiff.Net</see>. Only the first image
/// (directory) of a multi-page file is read, as an <c>fo:external-graphic</c> shows one image.
/// <list type="bullet">
/// <item><description>A single-strip CCITT Group 4 bilevel image is kept as its compressed bytes
/// (<see cref="ImageEncoding.Ccitt"/>), which PDF embeds as <c>CCITTFaxDecode</c> without decoding.
/// This is the usual form of scanned and drawn line art.</description></item>
/// <item><description>Any other bilevel image is decoded to 1-bit grey rows.</description></item>
/// <item><description>Everything else goes through LibTiff's RGBA reader, which handles every
/// photometric interpretation, bit depth, the orientation tag and tiles: grey images come back as
/// 8-bit grey, the rest as RGB with an alpha plane when there is transparency.</description></item>
/// </list>
/// </summary>
internal static class TiffImage
{
    /// <summary>The largest image decoded through the RGBA reader (4 bytes a pixel while decoding).</summary>
    public const long MaxRgbaPixels = 100_000_000;

    private const int PhotometricMinIsWhite = 0;
    private const int PhotometricMinIsBlack = 1;
    private const int T6OptionUncompressed = 2;

    /// <summary>Whether <paramref name="data"/> starts with a TIFF header (either byte order).</summary>
    public static bool IsTiff(ReadOnlySpan<byte> data)
        => data.Length >= 8
           && ((data[0] == (byte)'I' && data[1] == (byte)'I' && data[2] == 42 && data[3] == 0)
               || (data[0] == (byte)'M' && data[1] == (byte)'M' && data[2] == 0 && data[3] == 42));

    /// <summary>The pixel size of the first image, or <c>null</c> when LibTiff cannot open the file.</summary>
    public static (int Width, int Height)? Identify(byte[] data)
    {
        using Tiff? tiff = Open(data);
        if (tiff is null)
        {
            return null;
        }

        int width = Int(tiff, TiffTag.IMAGEWIDTH, 0);
        int height = Int(tiff, TiffTag.IMAGELENGTH, 0);
        return width > 0 && height > 0 ? (width, height) : null;
    }

    /// <summary>
    /// Loads the first image. With <paramref name="allowPassthrough"/> a CCITT Group 4 image that PDF can
    /// take as it is comes back undecoded; without it the result is always decoded samples
    /// (<see cref="ImageEncoding.Gray"/> or <see cref="ImageEncoding.Rgb"/>). Returns <c>null</c> when the
    /// image cannot be read.
    /// </summary>
    public static EmbeddableImage? Load(byte[] data, bool allowPassthrough)
    {
        using Tiff? tiff = Open(data);
        if (tiff is null)
        {
            return null;
        }

        int width = Int(tiff, TiffTag.IMAGEWIDTH, 0);
        int height = Int(tiff, TiffTag.IMAGELENGTH, 0);
        if (width <= 0 || height <= 0)
        {
            return null;
        }

        bool bilevel = Int(tiff, TiffTag.BITSPERSAMPLE, 1) == 1
                       && Int(tiff, TiffTag.SAMPLESPERPIXEL, 1) == 1
                       && Int(tiff, TiffTag.PHOTOMETRIC, -1) is PhotometricMinIsWhite or PhotometricMinIsBlack;
        bool upright = Int(tiff, TiffTag.ORIENTATION, (int)Orientation.TOPLEFT) == (int)Orientation.TOPLEFT;

        if (bilevel && upright && !tiff.IsTiled())
        {
            if (allowPassthrough && TryReadCcitt(tiff, width, height) is { } ccitt)
            {
                return ccitt;
            }

            return ReadBilevel(tiff, width, height);
        }

        return ReadRgba(tiff, width, height);
    }

    private static Tiff? Open(byte[] data)
        => IsTiff(data) ? Tiff.ClientOpen("in-memory", "r", new MemoryStream(data, writable: false), new TiffStream()) : null;

    private static int Int(Tiff tiff, TiffTag tag, int fallback)
    {
        FieldValue[]? value = tiff.GetFieldDefaulted(tag);
        return value is { Length: > 0 } ? value[0].ToInt() : fallback;
    }

    // The strip is G4 data with no fill-order reversal or uncompressed-mode extension, so its bytes are
    // a valid CCITTFaxDecode stream (K = -1). Several strips would each restart the coding, so they are not.
    private static EmbeddableImage? TryReadCcitt(Tiff tiff, int width, int height)
    {
        if (Int(tiff, TiffTag.COMPRESSION, (int)Compression.NONE) != (int)Compression.CCITTFAX4
            || Int(tiff, TiffTag.FILLORDER, (int)FillOrder.MSB2LSB) != (int)FillOrder.MSB2LSB
            || (Int(tiff, TiffTag.T6OPTIONS, 0) & T6OptionUncompressed) != 0
            || tiff.NumberOfStrips() != 1)
        {
            return null;
        }

        long rawSize = tiff.RawStripSize(0);
        if (rawSize <= 0 || rawSize > Array.MaxLength)
        {
            return null;
        }

        int size = (int)rawSize;

        var raw = new byte[size];
        int read = tiff.ReadRawStrip(0, raw, 0, size);
        if (read <= 0)
        {
            return null;
        }

        // A coded black run is 1 bits in TIFF: MinIsWhite shows it black, as PDF does by default (BlackIs1
        // false decodes it to 0, black in DeviceGray); MinIsBlack shows it white, as BlackIs1 true does.
        bool blackIs1 = Int(tiff, TiffTag.PHOTOMETRIC, PhotometricMinIsWhite) == PhotometricMinIsBlack;
        return new EmbeddableImage(width, height, ImageEncoding.Ccitt, raw[..read], Components: 1, Alpha: null)
        {
            BitsPerComponent = 1,
            Ccitt = new CcittParameters(K: -1, BlackIs1: blackIs1),
        };
    }

    // 1-bit rows, 0 = black as PDF's DeviceGray reads them: a MinIsWhite image is inverted.
    private static EmbeddableImage? ReadBilevel(Tiff tiff, int width, int height)
    {
        int rowBytes = (width + 7) / 8;
        int scanline = tiff.ScanlineSize();
        if (scanline < rowBytes)
        {
            return null;
        }

        bool invert = Int(tiff, TiffTag.PHOTOMETRIC, PhotometricMinIsWhite) == PhotometricMinIsWhite;
        var rows = new byte[(long)rowBytes * height];
        var buffer = new byte[scanline];
        for (int y = 0; y < height; y++)
        {
            if (!tiff.ReadScanline(buffer, y))
            {
                return null;
            }

            Span<byte> row = rows.AsSpan(y * rowBytes, rowBytes);
            buffer.AsSpan(0, rowBytes).CopyTo(row);
            if (invert)
            {
                for (int i = 0; i < row.Length; i++)
                {
                    row[i] = (byte)~row[i];
                }
            }
        }

        return new EmbeddableImage(width, height, ImageEncoding.Gray, rows, Components: 1, Alpha: null) { BitsPerComponent = 1 };
    }

    private static EmbeddableImage? ReadRgba(Tiff tiff, int width, int height)
    {
        if ((long)width * height > MaxRgbaPixels)
        {
            return null;
        }

        int pixels = width * height;
        var raster = new int[pixels];
        if (!tiff.ReadRGBAImageOriented(width, height, raster, Orientation.TOPLEFT, stopOnError: true))
        {
            return null;
        }

        bool gray = Int(tiff, TiffTag.PHOTOMETRIC, -1) is PhotometricMinIsWhite or PhotometricMinIsBlack
                    && Int(tiff, TiffTag.SAMPLESPERPIXEL, 1) - ExtraSamples(tiff) == 1;
        var color = new byte[pixels * (gray ? 1 : 3)];
        var alpha = new byte[pixels];
        bool hasAlpha = false;
        for (int p = 0; p < pixels; p++)
        {
            int rgba = raster[p];
            int a = Tiff.GetA(rgba);
            alpha[p] = (byte)a;
            hasAlpha |= a != 255;

            // LibTiff's RGBA raster is premultiplied (it premultiplies unassociated alpha too); PDF's soft
            // mask applies to unpremultiplied colour.
            if (gray)
            {
                color[p] = Unpremultiply(Tiff.GetR(rgba), a);
            }
            else
            {
                color[(p * 3) + 0] = Unpremultiply(Tiff.GetR(rgba), a);
                color[(p * 3) + 1] = Unpremultiply(Tiff.GetG(rgba), a);
                color[(p * 3) + 2] = Unpremultiply(Tiff.GetB(rgba), a);
            }
        }

        return new EmbeddableImage(
            width,
            height,
            gray ? ImageEncoding.Gray : ImageEncoding.Rgb,
            color,
            Components: gray ? 1 : 3,
            hasAlpha ? alpha : null);
    }

    private static int ExtraSamples(Tiff tiff)
    {
        FieldValue[]? value = tiff.GetField(TiffTag.EXTRASAMPLES);
        return value is { Length: > 0 } ? value[0].ToInt() : 0;
    }

    private static byte Unpremultiply(int channel, int alpha)
        => alpha is 255 or 0 ? (byte)(alpha == 0 ? 0 : channel) : (byte)Math.Min(255, ((channel * 255) + (alpha / 2)) / alpha);
}
