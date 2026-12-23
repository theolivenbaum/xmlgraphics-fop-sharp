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
using XRay.Pdf;
using XRay.Pdf.Graphics;
using XRay.Pdf.Images;
using XRay.Pdf.Objects;

namespace Fop.Render.Pdf;

/// <summary>
/// The raster images of one document being written. PNG and JPEG files are embedded by X-Ray.Pdf as they
/// are; any other format, and a PNG or JPEG it refuses, goes through the image pipeline
/// (<see cref="RasterImage"/>), as in the native renderer; a CCITT Group 4 TIFF keeps its encoding. An image used several times is embedded once.
/// </summary>
internal sealed class DocumentImages(PdfDocument document)
{
    private static readonly CosName Interpolate = new("Interpolate");

    private readonly Dictionary<object, LoadedImage?> images = [];

    /// <summary>An embedded image and its intrinsic size, when that can be read.</summary>
    public sealed record LoadedImage(PdfImage Image, ImageIntrinsics? Size);

    /// <summary>The image at a path or in bytes, or <c>null</c> when it is missing or cannot be read.</summary>
    public LoadedImage? Load(string? path, byte[]? bytes)
    {
        object? key = bytes is { Length: > 0 } ? bytes : path;
        if (key is null)
        {
            return null;
        }

        if (!images.TryGetValue(key, out LoadedImage? image))
        {
            image = RasterImage.Read(path, bytes) is { } data ? Embed(data) : null;
            images.Add(key, image);
        }

        return image;
    }

    private LoadedImage? Embed(byte[] data)
    {
        if ((EmbedAsIs(data) ?? EmbedDecoded(data)) is not { } image)
        {
            return null;
        }

        // Ask viewers to smooth an image shown larger than its pixels.
        image.Dictionary[Interpolate] = CosBoolean.True;
        return new LoadedImage(image, ImageSizeResolver.Read(data));
    }

    private PdfImage? EmbedAsIs(byte[] data) => data switch
    {
        [0x89, (byte)'P', (byte)'N', (byte)'G', ..] => Try(() => document.CreateImageFromPng(data)),
        [0xFF, 0xD8, 0xFF, ..] => Try(() => document.CreateImageFromJpeg(data)),
        _ => null,
    };

    private PdfImage? EmbedDecoded(byte[] data)
    {
        EmbeddableImage? image = RasterImage.Load(null, data);
        if (image is { Encoding: ImageEncoding.Ccitt } && Try(() => document.CreateImageFromTiff(data, 0)) is { } fax)
        {
            return fax;
        }

        if (image is { Encoding: ImageEncoding.Ccitt or ImageEncoding.Jpeg })
        {
            image = RasterImage.Decode(null, data);
        }

        if (image is null)
        {
            return null;
        }

        PdfColorSpace space = image.Encoding == ImageEncoding.Gray
            ? PdfDeviceGrayColorSpace.Instance
            : PdfDeviceRgbColorSpace.Instance;
        var layout = new PdfImageLayout(image.Width, image.Height, space, image.BitsPerComponent);
        return image.Alpha is null
            ? document.CreateImage(image.Data, layout, PdfImageCompression.Flate)
            : document.CreateImage(image.Data, image.Alpha, layout, PdfImageCompression.Flate);
    }

    // X-Ray.Pdf's answer to a damaged file, or to a variant it does not embed, is an ArgumentException.
    private static PdfImage? Try(Func<PdfImage> create)
    {
        try
        {
            return create();
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
