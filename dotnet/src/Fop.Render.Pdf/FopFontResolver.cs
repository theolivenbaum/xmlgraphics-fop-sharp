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

using System.Runtime.CompilerServices;

namespace Fop.Render.Pdf;

/// <summary>
/// Resolves a font family and style to a face and its font program, for the PDF renderers and the
/// measurer. It consults a <see cref="FontRegistry"/> of caller-supplied fonts first; if no custom font
/// matches the requested family, it delegates to the embedded-Liberation mapping (Arial/Helvetica/sans
/// -&gt; LiberationSans, Times/serif -&gt; LiberationSerif, Courier/monospace -&gt; LiberationMono, with
/// bold/italic).
/// <para>
/// There is one shared resolver and one shared <see cref="Registry"/> for the whole process (exposed as
/// <see cref="Shared"/>), so every <see cref="FopProcessor"/> sees the same registered fonts. A font
/// registered later, also under a family already used, applies from the next conversion.
/// </para>
/// </summary>
public sealed class FopFontResolver
{
    private readonly LiberationFontResolver liberation = LiberationFontResolver.Instance;

    // One parsed face per font program; a face goes when its program does.
    private readonly ConditionalWeakTable<byte[], FontFace> faces = [];

    /// <summary>Creates a resolver backed by the given registry (the shared one is usually preferred).</summary>
    public FopFontResolver(FontRegistry registry)
    {
        Registry = registry ?? throw new ArgumentNullException(nameof(registry));
    }

    /// <summary>The process-wide shared resolver.</summary>
    public static FopFontResolver Shared { get; } = new(new FontRegistry());

    /// <summary>The registry of caller-supplied fonts consulted before the Liberation fallback.</summary>
    public FontRegistry Registry { get; }

    /// <summary>The name of the face for a family and style: a registered one, else a Liberation one.</summary>
    public string ResolveFaceName(string familyName, bool isBold, bool isItalic)
        => Registry.Resolve(familyName, isBold, isItalic)
           ?? LiberationFontResolver.MapToLiberationFace(familyName, isBold, isItalic);

    /// <summary>The font program of a face <see cref="ResolveFaceName"/> returned.</summary>
    /// <exception cref="InvalidOperationException">There is no such face.</exception>
    public byte[] GetFont(string faceName) => Registry.GetFaceBytes(faceName) ?? liberation.GetFont(faceName);

    /// <summary>The metrics of a face.</summary>
    internal FontFace GetFace(string faceName)
        => faces.GetValue(GetFont(faceName), data => FontFace.Read(data, faceName));
}
