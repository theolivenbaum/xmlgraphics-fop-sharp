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
/// Lightweight description of a raster image: pixel dimensions and resolution.
/// <para>
/// In the original FOP the image pipeline is built on Apache XML Graphics Commons and Java AWT
/// (<c>java.awt.image</c>). This port reads the pixel size with
/// <see href="https://github.com/mono/SkiaSharp">SkiaSharp</see>'s <see cref="SKCodec"/>, which parses
/// the header without decoding pixels (LibTiff for TIFF, which SkiaSharp does not read), and the
/// resolution with <see cref="ImageResolution"/>, since SkiaSharp does not expose it.
/// </para>
/// </summary>
/// <param name="Width">Width in pixels.</param>
/// <param name="Height">Height in pixels.</param>
/// <param name="HorizontalResolution">Horizontal resolution in DPI (0 if unknown).</param>
/// <param name="VerticalResolution">Vertical resolution in DPI (0 if unknown).</param>
public readonly record struct ImageDimensions(
    int Width,
    int Height,
    double HorizontalResolution,
    double VerticalResolution)
{
    /// <summary>
    /// Reads the dimensions and resolution of an image from a stream without decoding all pixels.
    /// </summary>
    public static async Task<ImageDimensions> ReadAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        return Identify(buffer.ToArray());
    }

    /// <summary>
    /// Reads the dimensions and resolution of an image file without decoding all pixels.
    /// </summary>
    public static async Task<ImageDimensions> ReadAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        byte[] data = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        return Identify(data);
    }

    /// <summary>
    /// Reads the dimensions and resolution of an image from a file path or raw bytes (exactly one
    /// non-null) synchronously, without decoding all pixels. Returns <c>null</c> when the image cannot
    /// be identified (missing file, unsupported codec). Does not throw.
    /// </summary>
    public static ImageDimensions? TryRead(string? path, byte[]? bytes)
    {
        byte[]? data;
        try
        {
            data = bytes is { Length: > 0 }
                ? bytes
                : !string.IsNullOrEmpty(path) && File.Exists(path) ? File.ReadAllBytes(path) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        return data is null ? null : TryIdentify(data);
    }

    /// <summary>
    /// The intrinsic width in millipoints given the resolution (defaulting to <paramref name="defaultDpi"/>
    /// when unknown): <c>pixels × 72 / dpi × 1000</c>.
    /// </summary>
    public double WidthMpt(double defaultDpi = 72.0)
        => Width * 72.0 / (HorizontalResolution > 0 ? HorizontalResolution : defaultDpi) * 1000.0;

    /// <summary>The intrinsic height in millipoints given the resolution (see <see cref="WidthMpt"/>).</summary>
    public double HeightMpt(double defaultDpi = 72.0)
        => Height * 72.0 / (VerticalResolution > 0 ? VerticalResolution : defaultDpi) * 1000.0;

    /// <summary>Identifies an image, throwing <see cref="InvalidDataException"/> when SkiaSharp has no codec for it.</summary>
    private static ImageDimensions Identify(byte[] data)
        => TryIdentify(data) ?? throw new InvalidDataException("The image format is not recognised.");

    private static ImageDimensions? TryIdentify(byte[] data)
    {
        (int Width, int Height)? size = TiffImage.IsTiff(data) ? IdentifyTiff(data) : IdentifyWithSkia(data);
        if (size is not { } pixels)
        {
            return null;
        }

        (double horizontal, double vertical) = ImageResolution.Read(data);
        return new ImageDimensions(pixels.Width, pixels.Height, horizontal, vertical);
    }

    private static (int Width, int Height)? IdentifyWithSkia(byte[] data)
    {
        using SKData skData = SKData.CreateCopy(data);
        using SKCodec? codec = SKCodec.Create(skData);
        return codec is null ? null : (codec.Info.Width, codec.Info.Height);
    }

    private static (int Width, int Height)? IdentifyTiff(byte[] data)
    {
        try
        {
            return TiffImage.Identify(data);
        }
        catch (Exception)
        {
            return null;
        }
    }
}
