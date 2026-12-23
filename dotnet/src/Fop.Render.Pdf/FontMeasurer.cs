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

using System.Collections.Concurrent;
using Fop.Layout;

namespace Fop.Render.Pdf;

/// <summary>
/// The <see cref="IFontMeasurer"/> of the PDF renderers. It reads the metrics from the font's own tables
/// (<see cref="FontFace"/>) and resolves fonts via the shared <see cref="FopFontResolver"/>, which
/// consults the <see cref="FontRegistry"/> first and falls back to the embedded Liberation faces. The
/// renderers embed the face resolved here, so the metrics and the embedded face always agree.
/// </summary>
public sealed class FontMeasurer : IFontMeasurer
{
    private readonly FopFontResolver resolver = FopFontResolver.Shared;
    private readonly ConcurrentDictionary<FontKey, (int Version, FontFace Face)> faces = new();

    /// <summary>The font registry shared with the resolver, so callers can register custom fonts.</summary>
    public FontRegistry Registry => resolver.Registry;

    /// <summary>
    /// Returns the face name the resolver would use for <paramref name="font"/>: a registered custom
    /// face if one matches, otherwise the embedded Liberation face. Exposed so tests can assert the
    /// measurer and resolver agree on the same face for a given <see cref="FontKey"/>.
    /// </summary>
    public string ResolveFaceName(FontKey font) => resolver.ResolveFaceName(font.Family, font.IsBold, font.IsItalic);

    /// <summary>The face of a <see cref="FontKey"/>, looked up again once another font has been registered.</summary>
    internal FontFace GetFace(FontKey font)
    {
        int version = Registry.Version;
        if (!faces.TryGetValue(font, out (int Version, FontFace Face) cached) || cached.Version != version)
        {
            cached = (version, resolver.GetFace(ResolveFaceName(font)));
            faces[font] = cached;
        }

        return cached.Face;
    }

    /// <inheritdoc/>
    public double MeasureWidthMpt(string text, FontKey font)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        FontFace face = GetFace(font);
        return face.MeasureWidth(text) * font.SizePoints / face.UnitsPerEm * 1000.0;
    }

    /// <inheritdoc/>
    public double AscenderMpt(FontKey font) => ToMpt(font, static face => face.Ascent);

    /// <inheritdoc/>
    public double DescenderMpt(FontKey font) => ToMpt(font, static face => face.Descent);

    /// <inheritdoc/>
    public double CapHeightMpt(FontKey font) => ToMpt(font, static face => face.CapHeight);

    private double ToMpt(FontKey font, Func<FontFace, int> metric)
    {
        FontFace face = GetFace(font);
        return (double)metric(face) / face.UnitsPerEm * font.SizeMpt;
    }
}
