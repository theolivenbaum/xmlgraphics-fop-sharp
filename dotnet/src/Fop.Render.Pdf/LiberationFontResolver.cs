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
using System.Reflection;

namespace Fop.Render.Pdf;

/// <summary>
/// The embedded Liberation fonts (metric-compatible with Arial / Times New Roman / Courier New), which
/// keep the renderer self-contained and portable: they stand in for every family no custom font is
/// registered for.
/// <para>Families are mapped: serif/Times -&gt; LiberationSerif, monospace/Courier -&gt; LiberationMono,
/// everything else -&gt; LiberationSans (sans-serif).</para>
/// </summary>
public sealed class LiberationFontResolver
{
    private readonly ConcurrentDictionary<string, byte[]> fontData = new(StringComparer.Ordinal);

    private LiberationFontResolver()
    {
    }

    /// <summary>The shared instance.</summary>
    public static LiberationFontResolver Instance { get; } = new();

    /// <summary>The font program of an embedded face, by the name <see cref="MapToLiberationFace"/> returns.</summary>
    /// <exception cref="InvalidOperationException">There is no such face.</exception>
    public byte[] GetFont(string faceName) => fontData.GetOrAdd(faceName, LoadEmbeddedFont);

    /// <summary>
    /// Maps a requested family + style to the embedded Liberation face name (e.g.
    /// <c>LiberationSerif-BoldItalic</c>). Exposed so <see cref="FopFontResolver"/> can reuse the exact
    /// base-14 / sans fallback mapping when no custom font is registered.
    /// </summary>
    public static string MapToLiberationFace(string familyName, bool isBold, bool isItalic)
    {
        string family = familyName.Trim().ToLowerInvariant();
        string baseName = family switch
        {
            "times" or "times new roman" or "times roman" or "serif" or "liberationserif" => "LiberationSerif",
            "courier" or "courier new" or "monospace" or "mono" or "liberationmono" => "LiberationMono",
            _ => "LiberationSans",
        };

        string suffix = (isBold, isItalic) switch
        {
            (true, true) => "-BoldItalic",
            (true, false) => "-Bold",
            (false, true) => "-Italic",
            (false, false) => "-Regular",
        };

        return baseName + suffix;
    }

    private static byte[] LoadEmbeddedFont(string faceName)
    {
        Assembly assembly = typeof(LiberationFontResolver).Assembly;
        // Embedded resource names look like "Fop.Render.Pdf.Fonts.LiberationSans-Regular.ttf".
        string suffix = $"Fonts.{faceName}.ttf";
        string? resourceName = assembly.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith(suffix, StringComparison.Ordinal));

        if (resourceName is null)
        {
            throw new InvalidOperationException($"Embedded font not found for face '{faceName}'.");
        }

        using Stream stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Could not open embedded font resource '{resourceName}'.");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}
