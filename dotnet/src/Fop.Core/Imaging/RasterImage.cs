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

/// <summary>How an <see cref="EmbeddableImage"/>'s sample data is encoded.</summary>
public enum ImageEncoding
{
    /// <summary>The original JPEG byte stream (embed directly as <c>DCTDecode</c>).</summary>
    Jpeg,

    /// <summary>Interleaved 8-bit RGB samples (embed as raw, e.g. <c>FlateDecode</c>-compressed).</summary>
    Rgb,

    /// <summary>
    /// Grey samples of <see cref="EmbeddableImage.BitsPerComponent"/> bits (1 or 8), rows padded to a whole
    /// byte, 0 = black as in PDF's <c>DeviceGray</c>.
    /// </summary>
    Gray,

    /// <summary>
    /// A CCITT fax-encoded stream (embed directly as <c>CCITTFaxDecode</c> with
    /// <see cref="EmbeddableImage.Ccitt"/>), 1 bit per pixel.
    /// </summary>
    Ccitt,
}

/// <summary>The <c>CCITTFaxDecode</c> parameters of an <see cref="ImageEncoding.Ccitt"/> image.</summary>
/// <param name="K">The coding scheme: negative for Group 4, 0 for Group 3 1-D, positive for Group 3 2-D.</param>
/// <param name="BlackIs1">Whether a decoded 1 bit is black (PDF's <c>BlackIs1</c>).</param>
public sealed record CcittParameters(int K, bool BlackIs1);

/// <summary>
/// A raster image prepared for embedding in a page-description format. JPEG sources are kept verbatim
/// (so they can be embedded losslessly as <c>DCTDecode</c>), as are single-strip CCITT Group 4 TIFFs
/// (<c>CCITTFaxDecode</c>); every other format is decoded to 8-bit RGB or grey samples (1-bit for
/// bilevel TIFFs), with an optional 8-bit grayscale <see cref="Alpha"/> channel (a soft mask) when the
/// source has transparency.
/// </summary>
/// <param name="Width">Width in pixels.</param>
/// <param name="Height">Height in pixels.</param>
/// <param name="Encoding">How <see cref="Data"/> is encoded.</param>
/// <param name="Data">The JPEG or CCITT stream, or the samples (row-major) of an RGB or grey image.</param>
/// <param name="Components">Colour components (1=gray, 3=RGB, 4=CMYK in a JPEG); 3 for decoded RGB.</param>
/// <param name="Alpha">An 8-bit grayscale alpha plane (1 byte/pixel), or <c>null</c> when fully opaque.</param>
public sealed record EmbeddableImage(
    int Width,
    int Height,
    ImageEncoding Encoding,
    byte[] Data,
    int Components,
    byte[]? Alpha)
{
    /// <summary>Bits per sample: 8, or 1 for a bilevel <see cref="ImageEncoding.Gray"/> or a CCITT image.</summary>
    public int BitsPerComponent { get; init; } = 8;

    /// <summary>The CCITT decoding parameters of an <see cref="ImageEncoding.Ccitt"/> image, otherwise <c>null</c>.</summary>
    public CcittParameters? Ccitt { get; init; }
}

/// <summary>
/// Loads a raster image into an <see cref="EmbeddableImage"/> for a renderer to embed. JPEG inputs are
/// passed through unchanged; TIFF is read by <see cref="TiffImage"/>; all other formats are decoded with
/// <see href="https://github.com/mono/SkiaSharp">SkiaSharp</see> to RGB (+ alpha).
/// </summary>
public static class RasterImage
{
    /// <summary>
    /// Loads from a file path or raw bytes (exactly one non-null) for embedding in PDF, or <c>null</c> when
    /// the image cannot be read. JPEG and CCITT Group 4 data are kept as they are.
    /// </summary>
    public static EmbeddableImage? Load(string? path, byte[]? bytes)
    {
        byte[]? data = Read(path, bytes);
        if (data is null)
        {
            return null;
        }

        if (IsJpeg(data) && TryReadJpegInfo(data, out int jw, out int jh, out int comps))
        {
            return new EmbeddableImage(jw, jh, ImageEncoding.Jpeg, data, comps, Alpha: null);
        }

        return BestEffort(data, allowPassthrough: true);
    }

    /// <summary>
    /// Decodes an image to samples (<see cref="ImageEncoding.Rgb"/> or <see cref="ImageEncoding.Gray"/>),
    /// whatever its format, or <c>null</c> when it cannot be read. For a consumer that cannot take JPEG or
    /// CCITT data as it is.
    /// </summary>
    public static EmbeddableImage? Decode(string? path, byte[]? bytes)
    {
        byte[]? data = Read(path, bytes);
        if (data is null)
        {
            return null;
        }

        return BestEffort(data, allowPassthrough: false);
    }

    // A decoder that throws on a malformed file makes the image unreadable, not the document.
    private static EmbeddableImage? BestEffort(byte[] data, bool allowPassthrough)
    {
        try
        {
            return TiffImage.IsTiff(data) ? TiffImage.Load(data, allowPassthrough) : DecodeWithSkia(data);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The bytes, or the file's content; <c>null</c> when neither is there or the file cannot be read.</summary>
    internal static byte[]? Read(string? path, byte[]? bytes)
    {
        if (bytes is { Length: > 0 })
        {
            return bytes;
        }

        try
        {
            return !string.IsNullOrEmpty(path) && File.Exists(path) ? File.ReadAllBytes(path) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static EmbeddableImage? DecodeWithSkia(byte[] data)
    {
        using SKData skData = SKData.CreateCopy(data);
        using SKCodec? codec = SKCodec.Create(skData);
        if (codec is null)
        {
            return null;
        }

        int w = codec.Info.Width;
        int h = codec.Info.Height;

        // Unpremultiplied, so the colour samples are the same whatever the alpha (a PDF soft mask is
        // applied to unpremultiplied colour).
        var info = new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        SKCodecResult result = codec.GetPixels(info, out byte[] rgba);
        if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
        {
            return null;
        }

        var rgb = new byte[w * h * 3];
        var alpha = new byte[w * h];
        bool hasAlpha = false;
        for (int p = 0, src = 0; p < alpha.Length; p++, src += 4)
        {
            rgb[(p * 3) + 0] = rgba[src + 0];
            rgb[(p * 3) + 1] = rgba[src + 1];
            rgb[(p * 3) + 2] = rgba[src + 2];
            alpha[p] = rgba[src + 3];
            hasAlpha |= rgba[src + 3] != 255;
        }

        return new EmbeddableImage(w, h, ImageEncoding.Rgb, rgb, Components: 3, hasAlpha ? alpha : null);
    }

    private static bool IsJpeg(byte[] data) => data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF;

    /// <summary>
    /// Reads a JPEG's pixel dimensions and component count from its first Start-Of-Frame marker,
    /// skipping other segments. Returns <c>false</c> if no SOF is found.
    /// </summary>
    private static bool TryReadJpegInfo(byte[] d, out int width, out int height, out int components)
    {
        width = height = components = 0;
        int i = 2; // past SOI (FF D8)
        while (i + 1 < d.Length)
        {
            if (d[i] != 0xFF)
            {
                i++;
                continue;
            }

            byte marker = d[i + 1];
            i += 2;

            // Standalone markers without a length payload.
            if (marker is 0xD8 or 0xD9 || (marker >= 0xD0 && marker <= 0xD7))
            {
                continue;
            }

            if (i + 1 >= d.Length)
            {
                break;
            }

            int segLength = (d[i] << 8) | d[i + 1];
            // SOF0..SOF15 (except DHT=C4, JPG=C8, DAC=CC) carry frame dimensions.
            bool isSof = marker is >= 0xC0 and <= 0xCF && marker is not (0xC4 or 0xC8 or 0xCC);
            if (isSof && i + 7 < d.Length)
            {
                height = (d[i + 3] << 8) | d[i + 4];
                width = (d[i + 5] << 8) | d[i + 6];
                components = d[i + 7];
                return width > 0 && height > 0;
            }

            i += segLength;
        }

        return false;
    }
}
