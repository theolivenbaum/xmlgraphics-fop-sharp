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

namespace Fop.Imaging;

/// <summary>
/// Reads the resolution an image file declares in its own headers, without decoding any pixels:
/// the JFIF density or EXIF <c>XResolution</c>/<c>YResolution</c> of a JPEG, the same tags in a TIFF's
/// first image, the <c>pHYs</c> chunk of a PNG, and the pixels-per-metre fields of a BMP. SkiaSharp,
/// which decodes the pixels, does not expose any of these.
/// <para>
/// Every value is returned in dots per inch. A file that declares no resolution, or only an aspect
/// ratio, yields 0 for both axes, which callers read as "unknown".
/// </para>
/// </summary>
internal static class ImageResolution
{
    private const double CentimetresPerInch = 2.54;
    private const double MetresPerInch = 0.0254;

    /// <summary>The declared resolution in DPI, or <c>(0, 0)</c> when the file declares none.</summary>
    public static (double Horizontal, double Vertical) Read(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
        {
            return ReadJpeg(data);
        }

        if (data.Length >= 8 && data[..8].SequenceEqual(PngSignature))
        {
            return ReadPng(data);
        }

        if (TiffImage.IsTiff(data))
        {
            return ReadTiffIfd(data);
        }

        if (data.Length >= 46 && data[0] == (byte)'B' && data[1] == (byte)'M')
        {
            return ReadBmp(data);
        }

        return (0, 0);
    }

    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    // JFIF APP0 wins over EXIF APP1 when both are present: it is the JPEG container's own field.
    private static (double, double) ReadJpeg(ReadOnlySpan<byte> d)
    {
        (double, double) exif = (0, 0);
        int i = 2;
        while (i + 3 < d.Length)
        {
            if (d[i] != 0xFF)
            {
                i++;
                continue;
            }

            byte marker = d[i + 1];
            i += 2;
            if (marker is 0xD8 or 0x01 or 0xFF || (marker >= 0xD0 && marker <= 0xD7))
            {
                continue;
            }

            // Start of scan or end of image: no header segment follows.
            if (marker is 0xDA or 0xD9)
            {
                break;
            }

            int length = (d[i] << 8) | d[i + 1];
            if (length < 2 || (long)i + length > d.Length)
            {
                break;
            }

            ReadOnlySpan<byte> payload = d.Slice(i + 2, length - 2);
            if (marker == 0xE0 && payload.Length >= 12 && payload[..5].SequenceEqual("JFIF\0"u8))
            {
                return FromUnits(payload[7], (payload[8] << 8) | payload[9], (payload[10] << 8) | payload[11]);
            }

            if (marker == 0xE1 && exif == (0, 0) && payload.Length > 6 && payload[..6].SequenceEqual("Exif\0\0"u8))
            {
                exif = ReadTiffIfd(payload[6..]);
            }

            i += length;
        }

        return exif;
    }

    // JFIF / EXIF units: JFIF 0 = aspect ratio only, 1 = per inch, 2 = per cm.
    private static (double, double) FromUnits(byte units, double x, double y) => units switch
    {
        1 => (x, y),
        2 => (x * CentimetresPerInch, y * CentimetresPerInch),
        _ => (0, 0),
    };

    // A TIFF header followed by IFD0 - a TIFF file, or the payload of a JPEG's EXIF segment. Only
    // XResolution (282), YResolution (283) and ResolutionUnit (296), whose default is inches in both.
    private static (double, double) ReadTiffIfd(ReadOnlySpan<byte> tiff)
    {
        if (tiff.Length < 8)
        {
            return (0, 0);
        }

        bool little = tiff[0] == (byte)'I' && tiff[1] == (byte)'I';
        if (!little && !(tiff[0] == (byte)'M' && tiff[1] == (byte)'M'))
        {
            return (0, 0);
        }

        uint ifd = U32(tiff, 4, little);
        if ((long)ifd + 2 > tiff.Length)
        {
            return (0, 0);
        }

        int count = U16(tiff, (int)ifd, little);
        double x = 0;
        double y = 0;
        int unit = 2; // EXIF default: inches
        for (int n = 0; n < count; n++)
        {
            long entryAt = (long)ifd + 2 + (n * 12L);
            if (entryAt + 12 > tiff.Length)
            {
                break;
            }

            int entry = (int)entryAt;
            int tag = U16(tiff, entry, little);
            switch (tag)
            {
                case 282: x = Rational(tiff, entry, little); break;
                case 283: y = Rational(tiff, entry, little); break;
                case 296: unit = U16(tiff, entry + 8, little); break;
            }
        }

        return unit switch
        {
            2 => (x, y),
            3 => (x * CentimetresPerInch, y * CentimetresPerInch),
            _ => (0, 0),
        };
    }

    private static double Rational(ReadOnlySpan<byte> tiff, int entry, bool little)
    {
        uint offset = U32(tiff, entry + 8, little);
        if ((long)offset + 8 > tiff.Length)
        {
            return 0;
        }

        uint numerator = U32(tiff, (int)offset, little);
        uint denominator = U32(tiff, (int)offset + 4, little);
        return denominator == 0 ? 0 : (double)numerator / denominator;
    }

    // The pHYs chunk: pixels per unit on X and Y, then a unit byte (1 = metre, 0 = aspect ratio only).
    private static (double, double) ReadPng(ReadOnlySpan<byte> d)
    {
        int i = 8;
        while (i + 8 <= d.Length)
        {
            long length = U32(d, i, little: false);
            ReadOnlySpan<byte> type = d.Slice(i + 4, 4);
            if (i + 12 + length > d.Length || type.SequenceEqual("IDAT"u8) || type.SequenceEqual("IEND"u8))
            {
                break;
            }

            if (type.SequenceEqual("pHYs"u8) && length >= 9)
            {
                ReadOnlySpan<byte> chunk = d.Slice(i + 8, (int)length);
                return chunk[8] == 1
                    ? (U32(chunk, 0, little: false) * MetresPerInch, U32(chunk, 4, little: false) * MetresPerInch)
                    : (0, 0);
            }

            i += 12 + (int)length;
        }

        return (0, 0);
    }

    // BITMAPINFOHEADER and later: biXPelsPerMeter / biYPelsPerMeter at offsets 38 and 42 of the file.
    private static (double, double) ReadBmp(ReadOnlySpan<byte> d)
    {
        uint headerSize = U32(d, 14, little: true);
        if (headerSize < 40)
        {
            return (0, 0);
        }

        int x = (int)U32(d, 38, little: true);
        int y = (int)U32(d, 42, little: true);
        return x > 0 && y > 0 ? (x * MetresPerInch, y * MetresPerInch) : (0, 0);
    }

    private static int U16(ReadOnlySpan<byte> d, int i, bool little)
        => little ? d[i] | (d[i + 1] << 8) : (d[i] << 8) | d[i + 1];

    private static uint U32(ReadOnlySpan<byte> d, int i, bool little)
        => little
            ? (uint)(d[i] | (d[i + 1] << 8) | (d[i + 2] << 16) | (d[i + 3] << 24))
            : (uint)((d[i] << 24) | (d[i + 1] << 16) | (d[i + 2] << 8) | d[i + 3]);
}
