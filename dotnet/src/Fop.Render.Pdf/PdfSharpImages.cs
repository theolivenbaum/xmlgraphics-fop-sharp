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
using PdfSharp.Drawing;

namespace Fop.Render.Pdf;

/// <summary>
/// Loads an image as a PdfSharp <see cref="XImage"/>. PdfSharp reads PNG, JPEG and BMP; any other format
/// the image pipeline decodes (TIFF, GIF, WebP, ...) is re-encoded as a lossless PNG with its declared
/// resolution first (<see cref="PngTranscoder"/>), so it is drawn at the same size the native renderer
/// draws it.
/// </summary>
internal static class PdfSharpImages
{
    /// <summary>The image, or <c>null</c> when it is missing or neither PdfSharp nor the pipeline can read it.</summary>
    public static XImage? Load(string? path, byte[]? bytes)
    {
        byte[]? data = bytes is { Length: > 0 }
            ? bytes
            : !string.IsNullOrEmpty(path) && File.Exists(path) ? File.ReadAllBytes(path) : null;
        if (data is null)
        {
            return null;
        }

        try
        {
            return XImage.FromStream(new MemoryStream(data, writable: false));
        }
        catch (InvalidOperationException)
        {
            // PdfSharp's "Unsupported image format."
        }

        byte[]? png = PngTranscoder.Transcode(null, data);
        return png is null ? null : XImage.FromStream(new MemoryStream(png, writable: false));
    }
}
