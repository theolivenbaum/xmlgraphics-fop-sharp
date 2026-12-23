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

using Fop.Imaging;
using Fop.Layout;

namespace Fop.Render.Pdf;

/// <summary>
/// An <see cref="IImageResolver"/> that reads a raster image's intrinsic size from its header: the pixel
/// dimensions converted to points with the resolution the file declares. An image that declares none
/// counts as 72 dpi when it is a JPEG that starts with a JFIF, EXIF, ICC or Photoshop segment, and as 96 dpi
/// otherwise. A damaged image has the size its header states, and the renderer draws a box in its place.
/// </summary>
public sealed class ImageSizeResolver : IImageResolver
{
    private const double JpegDefaultDpi = 72.0;
    private const double DefaultDpi = 96.0;
    private const double InchesPerMetre = 1000 / 25.4;

    /// <inheritdoc/>
    public ImageIntrinsics? Resolve(string? path, byte[]? bytes)
        => RasterImage.Read(path, bytes) is { } data ? Read(data) : null;

    /// <summary>The size of an image file's content, or <c>null</c> when it is not an image the pipeline reads.</summary>
    internal static ImageIntrinsics? Read(byte[] data)
    {
        if (ImageDimensions.TryRead(null, data) is not { Width: > 0, Height: > 0 } image)
        {
            return null;
        }

        double dpiX = image.HorizontalResolution, dpiY = image.VerticalResolution;
        if (data is [0xFF, 0xD8, 0xFF, 0xE0 or 0xE1 or 0xE2 or 0xED, ..])
        {
            // Only the density of a leading JFIF header counts; one given in EXIF data does not.
            bool jfif = data[3] == 0xE0;
            return new ImageIntrinsics(
                ToMpt(image.Width, jfif && dpiX > 0 ? dpiX : JpegDefaultDpi),
                ToMpt(image.Height, jfif && dpiY > 0 ? dpiY : JpegDefaultDpi));
        }

        return dpiX > 0 && dpiY > 0
            ? new ImageIntrinsics(ToMpt(image.Width, WholePerMetre(dpiX)), ToMpt(image.Height, WholePerMetre(dpiY)))
            : new ImageIntrinsics(ToMpt(image.Width, DefaultDpi), ToMpt(image.Height, DefaultDpi));
    }

    private static double ToMpt(int pixels, double dpi) => pixels * 72.0 / dpi * 1000.0;

    // PNG and BMP state whole pixels per metre; rounding a TIFF's resolution the same way keeps a picture
    // one size whichever of the formats it is stored in.
    private static double WholePerMetre(double dpi) => Math.Round(dpi * InchesPerMetre) / InchesPerMetre;
}
