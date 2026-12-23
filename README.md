# Apache FOP for .NET

A modern, cross-platform **C# port of [Apache FOP](https://xmlgraphics.apache.org/fop/)**
(Formatting Objects Processor): read an [XSL-FO](https://www.w3.org/TR/xsl/) document and
render it to **PDF**, **plain text**, **Markdown** or **HTML**. It targets **.NET 11**, runs
anywhere .NET runs (Windows, Linux, macOS), and replaces FOP's Java AWT/Java2D/Batik stack
with .NET libraries ([X-Ray.Pdf](https://www.nuget.org/packages/X-Ray.Pdf),
[SkiaSharp](https://www.nuget.org/packages/SkiaSharp) and
[LibTiff.Net](https://www.nuget.org/packages/BitMiracle.LibTiff.NET)).

> This is the C# port. The original Java sources live alongside it in this repository
> (`fop-core/`, `fop-util/`, `fop/`, …) and remain the source of truth for the port; see the
> upstream Apache FOP [`README`](./README) for the Java project. The .NET solution lives under
> [`dotnet/`](./dotnet).

## Packages

The port is split into many small component projects internally, but ships as **two NuGet
packages**:

| Package | Kind | Description |
|---------|------|-------------|
| [`FOP.Sharp`](https://www.nuget.org/packages/FOP.Sharp) | Library | The full engine in a single package. Reference it and use the `FopProcessor` facade (FO in → PDF out) or the text renderers. |
| [`FOP.Sharp.Cli`](https://www.nuget.org/packages/FOP.Sharp.Cli) | .NET tool | The `fop` command-line tool. Install globally, then run `fop in.fo out.pdf`. |

### What's inside the `FOP.Sharp` package

The `FOP.Sharp` library package is self-contained: it **bundles every component assembly** of the
port (you only ever reference `FOP.Sharp`). The bundled assemblies are:

| Assembly | Responsibility |
|----------|----------------|
| `Fop.Util` | Dependency-free foundational utilities |
| `Fop.Events` | Type-safe event broadcasting infrastructure |
| `Fop.DataTypes` | XSL-FO datatype layer (lengths, percentages, numerics, keeps) |
| `Fop.Traits` | Layout trait value types (`MinOptMax`, trait enums) |
| `Fop.Colors` | Managed colour model and colour parsing/serialization |
| `Fop.Configuration` | XML-backed configuration subsystem |
| `Fop.Fonts` | Font value types, metrics and registry |
| `Fop.Hyphenation` | Hyphenation data structures and Liang algorithm |
| `Fop.Pdf` | Low-level PDF object model |
| `Fop.Svg` | Static-SVG parser → renderer-neutral vector primitives |
| `Fop.Fo` | XSL-FO object model (typed FO tree with resolved properties) |
| `Fop.Core` | Engine core and the image pipeline (SkiaSharp; TIFF through LibTiff.Net) |
| `Fop.Layout` | Lays the FO tree out into a positioned area tree |
| `Fop.Render.Pdf.Native` | Native PDF renderer built on `Fop.Pdf` (text/image/font embedding, encryption) |
| `Fop.Render.Pdf` | PDF renderer built on X-Ray.Pdf, and the high-level `FopProcessor` facade |
| `Fop.Render.Text` | Plain-text / Markdown / HTML back-ends |

Its third-party NuGet dependencies (`X-Ray.Pdf`, `SkiaSharp`,
`SkiaSharp.NativeAssets.Linux.NoDependencies` and `BitMiracle.LibTiff.NET`) are declared on the package and restored automatically.

## Installation

```bash
# Library
dotnet add package FOP.Sharp

# Command-line tool (global)
dotnet tool install --global FOP.Sharp.Cli
```

## Usage

### Render XSL-FO to PDF (library)

```csharp
using Fop.Render.Pdf;

var processor = new FopProcessor();

// From a file
processor.ConvertFile("input.fo", "output.pdf");

// From a string, into a byte[]
byte[] pdf = processor.Convert(File.ReadAllText("input.fo"));

// From streams
using var fo  = File.OpenRead("input.fo");
using var pdf2 = File.Create("output.pdf");
processor.Convert(fo, pdf2);
```

Register custom fonts before converting (Liberation faces are bundled as the fallback):

```csharp
var processor = new FopProcessor();
processor.RegisterFont("MyFont-Regular.ttf", "My Font");
processor.RegisterFontsDirectory("./fonts");
processor.ConvertFile("input.fo", "output.pdf");
```

Fonts are embedded as subsets. A character the font has no glyph for is drawn as the font's box for
missing characters. A font whose licence bits forbid embedding is refused with an error that names it.

Use the native renderer, which writes the PDF itself and supports encryption:

```csharp
byte[] pdf = processor.ConvertNative(File.ReadAllText("input.fo"));
```

### Resolve images that are not files (library)

An `fo:external-graphic` or a `background-image` normally names a file on the local disk. When a
document's illustrations live somewhere else -- a content management system, an object store, a
zip, a database -- set a `ResourceResolver` and the engine asks it for the bytes instead of
writing every image out to a temporary file first:

```csharp
using Fop.Layout;

var processor = new FopProcessor
{
    ResourceResolver = ResourceResolvers.FromDelegate(
        uri => uri.StartsWith("icn:") ? store.Open(uri[4..]) : null),
};

processor.ConvertFile("input.fo", "output.pdf");
```

The resolver is consulted for every image URI before the file system is; returning `null` for a
URI leaves it to the normal handling, so a resolver covering one scheme need not know about any
other. A URI nothing resolves is passed to the renderer as a path exactly as before, and an image
that cannot be read leaves its area empty rather than failing the document.

`ResourceResolvers` also has `Directory(...)` (files under fixed base directories, looked up by the
URI's last segment), `Compose(...)` (first resolver that has the URI wins) and `None`. RFC 2397
`data:` URIs are decoded whether or not a resolver is set.

### Render to plain text, Markdown or HTML (library)

```csharp
using Fop.Render.Text;

string text     = new PlainTextRenderer().Convert(foXml);
string markdown = new MarkdownRenderer().Convert(foXml);
string html     = new HtmlRenderer().Convert(foXml);
```

### Command-line tool

```bash
# Output format inferred from the extension
fop input.fo output.pdf
fop input.fo output.md

# Explicit flags
fop -fo input.fo -pdf output.pdf
fop -xml data.xml -xsl style.xsl -html output.html

# Register fonts / use the native renderer
fop -fo input.fo -pdf out.pdf -fontdir ./fonts -native
```

Run `fop -help` for the full option list.

## Building from source

```bash
cd dotnet
dotnet build Fop.slnx
dotnet test  Fop.slnx
```

Requires the **.NET 11 SDK** (pinned in [`dotnet/global.json`](./dotnet/global.json)).

To produce the NuGet packages locally:

```bash
cd dotnet
dotnet pack src/Fop/Fop.csproj         -c Release   # the Fop library
dotnet pack src/Fop.Cli/Fop.Cli.csproj -c Release   # the fop .NET tool
```

## Status

The port is an incremental, bottom-up effort. A working end-to-end FO → PDF pipeline already
covers a substantial XSL-FO subset (block/inline text, fonts, colour, the box model, tables,
lists, static content, keeps & breaks, footnotes, floats, markers, links, leaders, hyphenation,
Knuth–Plass line breaking, embedded SVG, bookmarks and more). See
[`dotnet/CLAUDE.md`](./dotnet/CLAUDE.md) for the architecture and
[`dotnet/TODO.md`](./dotnet/TODO.md) for the phased plan and current progress.

## License

Licensed under the [Apache License, Version 2.0](./LICENSE), the same license as upstream
Apache FOP.

Other parts keep their own licences:

- The Liberation fonts embedded in `Fop.Render.Pdf` are under the SIL Open Font License 1.1; see
  [their README](./dotnet/src/Fop.Render.Pdf/Fonts/README.md).
- X-Ray.Pdf is under the MIT license, with parts under BSD-3-Clause, Apache-2.0, OFL-1.1 and the IJG
  licence. SkiaSharp is under the MIT license and LibTiff.Net under BSD-3-Clause. `FOP.Sharp` depends on
  these packages; the `FOP.Sharp.Cli` tool contains them.
