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

using SkiaSharp;

namespace Fop.Imaging;

/// <summary>
/// Re-encodes any image the pipeline can decode as a lossless PNG that carries the source's declared
/// resolution, for a consumer that reads only a few formats (PdfSharp reads PNG, JPEG and BMP, and not
/// TIFF, GIF or WebP).
/// </summary>
public static class PngTranscoder
{
    private const double MetresPerInch = 0.0254;

    /// <summary>
    /// The image at <paramref name="path"/> or in <paramref name="bytes"/> (exactly one non-null) as PNG
    /// bytes, or <c>null</c> when it cannot be decoded. Grey images stay grey (a bilevel one becomes 8-bit
    /// grey); transparency is kept.
    /// </summary>
    public static byte[]? Transcode(string? path, byte[]? bytes)
    {
        byte[]? data = RasterImage.Read(path, bytes);
        if (data is null)
        {
            return null;
        }

        EmbeddableImage? image = RasterImage.Decode(null, data);
        if (image is null)
        {
            return null;
        }

        byte[]? png = Encode(image);
        if (png is null)
        {
            return null;
        }

        (double dpiX, double dpiY) = ImageResolution.Read(data);
        return dpiX > 0 && dpiY > 0 ? WithPhys(png, dpiX, dpiY) : png;
    }

    private static byte[]? Encode(EmbeddableImage image)
    {
        bool gray = image.Encoding == ImageEncoding.Gray && image.Alpha is null;
        SKImageInfo info = gray
            ? new SKImageInfo(image.Width, image.Height, SKColorType.Gray8, SKAlphaType.Opaque)
            : new SKImageInfo(image.Width, image.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);

        byte[] pixels = gray ? GraySamples(image) : RgbaSamples(image);
        using var bitmap = new SKBitmap(info);
        if (bitmap.RowBytes != info.Width * info.BytesPerPixel)
        {
            return null;
        }

        System.Runtime.InteropServices.Marshal.Copy(pixels, 0, bitmap.GetPixels(), pixels.Length);
        using SKData? data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data?.ToArray();
    }

    // One byte a pixel, 0 = black; a 1-bit image is expanded.
    private static byte[] GraySamples(EmbeddableImage image)
    {
        if (image.BitsPerComponent == 8)
        {
            return image.Data;
        }

        int rowBytes = (image.Width + 7) / 8;
        var gray = new byte[image.Width * image.Height];
        for (int y = 0; y < image.Height; y++)
        {
            for (int x = 0; x < image.Width; x++)
            {
                bool one = (image.Data[(y * rowBytes) + (x >> 3)] & (0x80 >> (x & 7))) != 0;
                gray[(y * image.Width) + x] = one ? (byte)255 : (byte)0;
            }
        }

        return gray;
    }

    private static byte[] RgbaSamples(EmbeddableImage image)
    {
        byte[] gray = image.Encoding == ImageEncoding.Gray ? GraySamples(image) : [];
        int pixels = image.Width * image.Height;
        var rgba = new byte[pixels * 4];
        for (int p = 0; p < pixels; p++)
        {
            if (image.Encoding == ImageEncoding.Gray)
            {
                rgba[(p * 4) + 0] = rgba[(p * 4) + 1] = rgba[(p * 4) + 2] = gray[p];
            }
            else
            {
                rgba[(p * 4) + 0] = image.Data[(p * 3) + 0];
                rgba[(p * 4) + 1] = image.Data[(p * 3) + 1];
                rgba[(p * 4) + 2] = image.Data[(p * 3) + 2];
            }

            rgba[(p * 4) + 3] = image.Alpha?[p] ?? 255;
        }

        return rgba;
    }

    // Inserts a pHYs chunk (pixels per metre) right after IHDR, which is always the first chunk.
    private static byte[] WithPhys(byte[] png, double dpiX, double dpiY)
    {
        const int afterIhdr = 8 + 4 + 4 + 13 + 4;
        var chunk = new byte[4 + 4 + 9 + 4];
        WriteU32(chunk, 0, 9);
        "pHYs"u8.CopyTo(chunk.AsSpan(4));
        WriteU32(chunk, 8, (uint)Math.Round(dpiX / MetresPerInch));
        WriteU32(chunk, 12, (uint)Math.Round(dpiY / MetresPerInch));
        chunk[16] = 1; // unit: metre
        WriteU32(chunk, 17, Crc32(chunk.AsSpan(4, 13)));

        return [.. png.AsSpan(0, afterIhdr), .. chunk, .. png.AsSpan(afterIhdr)];
    }

    private static void WriteU32(byte[] buffer, int offset, uint value)
    {
        buffer[offset] = (byte)(value >> 24);
        buffer[offset + 1] = (byte)(value >> 16);
        buffer[offset + 2] = (byte)(value >> 8);
        buffer[offset + 3] = (byte)value;
    }

    private static uint Crc32(ReadOnlySpan<byte> bytes)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte b in bytes)
        {
            crc ^= b;
            for (int k = 0; k < 8; k++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
        }

        return ~crc;
    }
}
