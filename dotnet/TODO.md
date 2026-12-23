# Port TODO — Apache FOP → C# / .NET 11

Status legend: `[x]` done · `[~]` in progress · `[ ]` not started.

The port proceeds **bottom-up**: each phase depends only on phases above it, and each item should
land with passing tests before the next begins. Line counts are the Java LOC of the corresponding
package, as a rough size signal.

---

## Phase 0 — Foundation & scaffolding  `[x]`

- [x] Analyse the Java codebase (modules, package map, dependency stack, LOC).
- [x] Create `dotnet/` solution: `global.json` (.NET 11), `Directory.Build.props`, `Fop.slnx`.
- [x] Establish projects: `Fop.Util`, `Fop.Events`, `Fop.Core`, test projects.
- [x] Wire modern libraries: SkiaSharp (images; SixLabors.ImageSharp / .Drawing / Fonts were replaced).
- [x] Author `CLAUDE.md` (conventions + library mapping) and this `TODO.md`.

## Phase 1 — Utilities & events  `[~]`

- [x] `Fop.Util.CharUtilities` (+ `CharClass`) — whitespace/codepoint helpers.
- [x] `Fop.Util.CompareUtil` — equals/hashCode helpers with Java `double` semantics.
- [x] `Fop.Events` — `Event`, `EventSeverity`, `IEventListener`, `IEventBroadcaster`,
      `CompositeEventListener`, `DefaultEventBroadcaster` (DispatchProxy producers), `EventException`.
- [x] Tests: `BasicEventTests` (mirrors `BasicEventTestCase`), `CharUtilitiesTests`, `CompareUtilTests`.
- [x] `org.apache.fop.util` helpers: `StringUtils`, `HexEncoder`, `ListUtil`, `LanguageTags`,
      `ConversionUtils`, `XMLUtil`, `QName`, `UnitConv` (+ a `Locale` stand-in). `UnitConv` uses
      `System.Numerics.Matrix3x2` in place of `AffineTransform`.
- [x] `fop-util` text: `AdvancedMessageFormat` (+ parts: if/equals/choice/hex/glyph-name/locator
      and a `java.text.ChoiceFormat` port) in `Fop.Util.Text`. Service-loader registration replaced
      with explicit `RegisterPartFactory`/`RegisterObjectFormatter`/`RegisterFunction`.
- [x] `Fop.Events` extras: `EventFormatter` (template rendering via `AdvancedMessageFormat` with a
      pluggable `IEventModelMessageSource` replacing Java XML resource bundles) and
      `EventExceptionManager` (`IExceptionFactory` registry).
- [ ] More `org.apache.fop.util`: `ColorUtil`, `DataURLUtil`, `LogUtil`, `ContentHandlerFactory*`,
      color helpers.
- [ ] Replace the `StringUtils.ISoftHyphenSupport`, `XMLUtil` SAX, and
      `GlyphNameFieldPart.GlyphNameResolver` TODOs once the painter/SAX/glyph layers are ported.

## Phase 2 — Data types & traits  `[~]`  (~2,500 LOC)

- [x] `Fop.DataTypes`: `INumeric`, `ILength`, `IPercentBase`, `IPercentBaseContext`,
      `ICompoundDatatype`, `LengthBase`, `FODimension`, `KeepValue`, `URISpecification`,
      `SimplePercentBaseContext`, `ValidationPercentBaseContext` (+ temporary
      `Fop.Fo.Expr.PropertyException` stand-in).
- [x] `Fop.Traits`: `MinOptMax` (readonly record struct), `Direction`, `WritingMode`,
      `BorderStyle`, `RuleStyle`, `Visibility`, `ITraitEnum`.
- [ ] `Fop.Traits` remainder: `BorderProps`, `SpaceVal`, `WritingModeTraits*` (need the property
      layer; colour + length now available via `Fop.Colors` / `Fop.DataTypes`).
- [x] Colour handling — `Fop.Colors`: managed `FopColor` model + `ColorUtil` parsing/serialization,
      `ColorWithFallback`, `OCAColor`/`OCAColorSpace`. (ICC/named-profile/CIE-Lab resolution deferred
      until `FOUserAgent` is ported.)

## Phase 3 — Fonts  `[~]`  (~26,000 LOC)

- [x] `Fop.Fonts` core: `Font`, `FontInfo`, `IFontMetrics`, `Typeface`, `FontTriplet`, `FontType`,
      `FontUtil`, `EmbeddingMode`, `CodePointMapping` (8 built-in single-byte encodings),
      `ISingleByteEncoding`.
- [ ] `LazyFont`, `CustomFont`/`CustomFontMetricsMapper`, `CIDFont`, `MultiByteFont`, `FontReader`,
      `FontCache`, `FontManager`, `FontDetector` — the loading/instantiation machinery.
- [ ] TrueType/OpenType/Type1 loading & metrics via **SkiaSharp** / **HarfBuzzSharp** (replacing FOP's own parsers
      where practical; port the parsers where embedding needs raw tables).
- [x] Custom-font registration in `Fop.Render.Pdf` (register TTF/OTF by family/style or scan a
      directory with OpenType name-table detection; X-Ray.Pdf embeds them; Liberation fallback).
- [~] Font subsetting: both PDF renderers embed subsets; hooks for PS/AFP are open.
- [ ] `FontEventListener` wiring (currently stubbed in `Typeface`/`FontInfo`).
- [ ] `Fop.ComplexScripts` (bidi + shaping; `IPositionable`/`ISubstitutable` stand-ins exist) — large;
      can be deferred behind a feature flag.

## Phase 4 — FO tree  `[~]`  (~44,000 LOC)

- [x] `Fop.Fo` core: `FONode`, `FObj`, `FOText`, a modern inheriting `PropertyList`, `FoLength`,
      and `FoTreeBuilder` (XmlReader). Concrete FOs: root, layout-master-set, simple-page-master,
      region-body, page-sequence, flow, block, inline.
- [x] `Fop.Fo.Expr` property-expression evaluator (arithmetic with `div`/`mod`, unit math,
      `from-parent`/`from-nearest-specified-value`/`inherited-property-value`, `max`/`min`/`abs`/
      `round`/`ceiling`/`floor`, `rgb`/`system-color`), gated into `PropertyList`.
- [~] Full property subsystem (the remaining ~290 properties, shorthands, refinement) — a curated
      subset is resolved in `PropertyList`, backed by the expression evaluator and a **shorthand
      expansion layer** (`PropertyShorthands`): `margin`, `size`, `font`, `background` (now also
      `background-image`/`-repeat`/`-position`), `page-break-before/after/inside` and `white-space`
      expand to their longhands, with the cascade longhand-on-element &gt; shorthand-on-element &gt;
      inherited. (border/padding shorthands are handled by `BoxPropertyResolver`.) A
      **`PropertyCatalog`** now transcribes FOP's `FOPropertyMapping` (~280 properties) with each
      property's inheritance flag, datatype family, enumerated value set and initial value;
      `PropertyList` resolves inheritance from the catalogue's authoritative 85-property inherited set
      (excluding `start`/`end-indent` and `keep-*`, which this engine applies positionally), and a
      **`PropertyValidator`** flags unknown property names and values violating their datatype
      (out-of-set enum keyword, malformed length/number/colour), leniently accepting `inherit` and
      property expressions (`ValidateTree` walks a whole document). Remaining: writing-mode-relative
      property mapping, full refinement, and surfacing validation through the event pipeline.
- [x] **`fo:character`** — a new inline FO contributing its single `character` as one styled word
      (own font/colour/decoration). Word-atom model limitation: it is a standalone inline word.
- [ ] Remaining flow/pagination/table FOs; `FOEventHandler`.

## Phase 5 — Area tree & layout  `[~]`  (~46,000 LOC)

- [x] `Fop.Layout` — flat area model (`AreaTree`/`PageArea`/`TextRun`/`RectFill`), `IFontMeasurer`,
      and a `LayoutEngine` doing block stacking, greedy line breaking, alignment/justification,
      nested-block indent, and pagination.
- [x] **Tables** (`fo:table` + column/header/body/footer/row/cell): %/proportional/absolute column
      widths, row heights, per-cell box model, column spanning, **row spanning**, row-level
      pagination with best-effort header repetition.
- [x] Box model (borders/padding/backgrounds), painted **across page breaks**, + `fo:external-graphic`.
- [x] **`background-image`** — `background-image`/`background-repeat`/`background-position-horizontal`/
      `-vertical` (and the `background-position`/`background` shorthands) resolve into a `BackgroundImage`
      on `BoxProperties`. The layout engine emits a `BackgroundImageArea` over the box's **padding
      rectangle**; both PDF renderers load the image, clip to the padding rect and
      **tile** it per the repeat mode, offsetting a non-tiling axis by the resolved position
      (percentages against the free space). Shared tiling arithmetic in `BackgroundTiling`; mirrors
      FOP's `AbstractPathOrientedRenderer.drawBackground`.
- [x] **`border-collapse`** — the collapsing border model (`border-collapse="collapse"`): adjacent
      cells share a single interior border instead of doubling. Each cell paints its before/start
      (top/left) edges always and its after/end (bottom/right) edges only on the table's outer rows/
      columns. The separate (default) model is unchanged; width/style conflict resolution is not modelled.
- [x] **Lists** (`fo:list-block`/item/label/body) with provisional label/body geometry and nesting.
- [x] **Static content / regions**: `fo:region-before`/`after` bands + `fo:static-content` running
      headers/footers + `fo:page-number`.
- [x] **Keeps & breaks**: `break-before`/`break-after` (page/column/even-page/odd-page),
      `keep-together.within-page` (move-whole-to-next-page).
- [x] **Nesting** — tables and lists lay out inside table cells / list bodies / kept blocks (unified
      block/table/list layout over the paginating-or-buffered target abstraction). Kept blocks taller
      than a page now split instead of overflowing.
- [x] **Footnotes** (`fo:footnote`/`footnote-body`): body at the page bottom with a separator; the
      footnote reserve reduces body height.
- [x] **`fo:page-number-citation`/`-last`**: forward/backward `ref-id` references resolved via a
      two-pass layout (unknown ref-ids → "?").
- [x] **Knuth–Plass total-fit** line breaking (box/glue/penalty + active-node DP) as the default.
- [x] **`fo:block-container`** — absolute/fixed/auto positioning + `reference-orientation` rotation
      (transform group in the area tree, a transform in the renderer).
- [x] **PDF bookmarks** (`fo:bookmark-tree` → document outline).
- [x] **ids inside buffered contexts** (table cells, list items, footnote bodies) are recorded against
      the page their buffer is placed on, so `fo:page-number-citation` to such content resolves
      (previously rendered "?").
- [x] **widows/orphans** control: a block split across a page break keeps at least `orphans` lines at
      the bottom of the first page (pushing the whole block forward when too few fit) and at least
      `widows` lines on the continuation page (pulling lines back), defaulting to 2/2.
- [x] **rotated-group link annotations**: a `fo:basic-link` inside a rotated `fo:block-container`
      surfaces as a page-space link annotation. Its rect is the axis-aligned bounding box of the four
      group-local link corners mapped through the group's translate-then-clockwise-rotate transform
      (PDF link rectangles cannot themselves rotate).
- [x] **native renderer paints transformed groups**: rotated `fo:block-container`s now render in the
      native renderer too, under a content-stream CTM (translate-then-clockwise-rotate),
      with their links mapped to page-space annotations -- closing the gap with the default path.
- [x] **intra-row table splitting**: a table row taller than a whole content region splits across pages
      at text-line boundaries instead of overflowing. Each slice paints its cell/row box (top border on
      the first slice, bottom on the last, side borders/background on every slice) and the header repeats
      on each continuation page. Scoped to rows with no row-spanning cell (those still paint at their
      origin page); cuts fall between lines, with non-text content (images/vectors) assigned whole to the
      slice its top falls in.
- [x] **`fo:wrapper`** — the transparent grouping FO: inline content is flattened with the wrapper's
      inherited style (font/colour/…); block-level children stack in the parent flow (the wrapper itself
      generates no area). Nested wrappers expand recursively. Previously a block-level wrapper's content
      was silently dropped.
- [x] **`fo:float`** — `float="before"` is anchored at the region top (placed immediately when the
      region is still empty, else deferred to the top of the next region, mirroring FOP). `start`/`end`
      side floats are placed against the region edge and reserve a vertical band: following flow blocks
      wrap into the remaining column (narrowed, and shifted for a start float) until the cursor clears
      the float. `float="none"` lays out in the normal flow; in a buffered context (table cell, list
      body) a float's content is laid out in place. Float width resolves from the float's own `width`,
      else a child block-container's, else half the available width. Side-float residuals: a single
      block that begins beside a float keeps the narrowed column for its whole height (no mid-block
      reflow to full width below the float); side floats are page-local and clamped to the region bottom.
- [ ] Total-fit *page* breaking. (Residual approximations: footnote reserve is greedy not iterative; a
      row-spanning cell crossing a page break paints on its origin page only; a row that fits on a fresh
      page but not the remaining space still moves whole rather than splitting; citation-last equals the
      single recorded page under the flat area model.)

## Phase 6 — Renderers  `[ ]`  (~79,000 LOC)

Independent back-ends; port in priority order. Each can be its own project (`Fop.Render.Pdf`, …).

- [ ] `Fop.Render` shared: `Renderer`, `IFDocumentHandler` (intermediate format), painter abstractions.
- [~] **PDF** — two tracks:
      - `Fop.Render.Pdf` renders the area tree to PDF via **X-Ray.Pdf** (text, subset fonts, colour,
        opacity, images, vectors, links, outline) and exposes the `FopProcessor` facade. Open: a bookmark
        with an external destination goes to the first page instead of opening the URI; tagged PDF.
      - `Fop.Pdf` is a from-scratch port of FOP's low-level PDF object model (PDFObject/Name/Number/
        String/Array/Dictionary/Reference/Null + serialization).
      - **`Fop.Render.Pdf.Native`** is a native renderer built on that model: it writes
        the file structure (objects/xref/trailer) directly and emits pages, text, vector graphics,
        rules/backgrounds, link annotations and the document outline. It **embeds raster images**
        (`Fop.Imaging.RasterImage`: JPEG pass-through as DCTDecode, other formats decoded to FlateDecode
        RGB + an `/SMask` for alpha) and **embeds + subsets TrueType/OpenType fonts** as Type0 composite
        fonts (Identity-H, CIDFontType2, `/ToUnicode`), so any Unicode the face covers renders -- not
        just WinAnsi -- with the standard-14 fonts as a metric-compatible fallback; `TrueTypeSubsetter`
        rebuilds `glyf`/`loca` keeping glyph ids so subsetting stays valid (a sample drops ~630 KB →
        ~80 KB). Content streams are **FlateDecode-compressed**, and the document can be **encrypted**
        (standard RC4-128 handler with owner/user passwords + permission flags via `PdfEncryptionOptions`).
        Exposed via `FopProcessor.ConvertNative` and the CLI `-native` flag; X-Ray.Pdf's reader
        re-opens the output. Remaining: AES encryption,
        object/xref streams, tagged/accessible PDF.
- [ ] Bitmap/Java2D → **SkiaSharp** raster renderer (`Fop.Render.Bitmap`).
- [x] **Text-family back-ends** (`Fop.Render.Text`): plain text, Markdown and HTML, rendered from the
      FO tree's logical structure (a shared `DocExtractor` → paragraphs/headings/lists/tables/links/
      images model) rather than the positioned area tree. Wired into the CLI via the output extension
      or the `-txt`/`-md`/`-html` flags.
- [ ] PostScript, AFP, PCL, RTF, intermediate XML — subsequent.
- [ ] Image loading pipeline (`Fop.Imaging`) — built on SkiaSharp, TIFF on LibTiff.Net (single-strip CCITT G4 passed through as `CCITTFaxDecode`); `ImageDimensions` started. `PngTranscoder` turns any of them into a lossless PNG for a consumer that reads only a few formats.
- [x] **SVG** (`fo:instream-foreign-object`, and `fo:external-graphic` when the source is an SVG or .svgz) — `Fop.Svg` parses a static SVG subset (basic shapes,
      `path` with arc→Bezier, `g`/`transform`, presentation attrs + `style`, simple `text`) into
      renderer-neutral vector primitives; `Fop.Layout` scales them onto the object's content box as
      area-tree `VectorPath`s/`TextRun`s and the PDF renderers paint them (`Fop.Render.Pdf`
      replacing Batik). An external SVG travels on its `ImageRun` as a `VectorGraphic`, painted in document
      order. Clips, pattern fills (repeated as shapes, up to a limit), dashes, embedded `data:` images and
      `textLength` are modelled; a gradient paints the mean colour of its stops. Not modelled: filters,
      masks, `<use>`, animation, SVG in `background-image`, and partial opacity in the native renderer.
- [x] **text-decoration** (underline/overline/line-through): painted over the glyphs (a line-through
      overlays the text) using FOP's `renderTextDecoration` geometry (thickness `descender/8`;
      underline `baseline + descender/2`, overline `baseline - 1.1*capHeight`, line-through
      `baseline - 0.45*capHeight`) with per-line colours taken from the FO that declares the
      decoration (mirroring `CommonTextDecoration`); and **letter-spacing** (per-glyph tracking between
      glyphs, `(n-1)` gaps per word, written as PDF character spacing). SVG embedding honours `preserveAspectRatio`
      (default `xMidYMid meet`).

## Phase 7 — Front-end & integration  `[~]`

- [x] `Fop.Cli` — command-line tool (port of `org.apache.fop.cli`): `fop in.fo out.pdf`, the
      `-fo`/`-pdf` flags, an `-xml`/`-xsl` XSLT-to-FO path (via `XslCompiledTransform`), `-fontdir`
      font registration, and `-version`/`-help`. Packable as a global .NET tool (`ToolCommandName=fop`).
- [ ] `FopFactory` / `Fop` user-facing API, configuration (`Fop.Configuration`).
- [x] Hyphenation (`Fop.Hyphenation`): `TernaryTree` + `HyphenationTree` (Liang algorithm),
      `PatternParser` (XmlReader), `Hyphenator` with an embedded English pattern set, wired into
      `Fop.Layout` line breaking via `hyphenate="true"`. (More languages/fuller patterns can be
      dropped in as embedded resources.)
- [ ] Accessibility / tagged PDF, SVG (Batik) integration strategy.

## Cross-cutting / ongoing

- [ ] Port JUnit suites alongside each module; add golden-file output comparisons vs. the Java FOP
      for end-to-end equivalence once a renderer works.
- [ ] CI workflow: `dotnet build` + `dotnet test` on the `dotnet/` solution.
- [x] Decide SVG story: a dedicated, dependency-light SVG parser (`Fop.Svg`) flattens a static SVG
      subset to vector primitives painted by the PDF renderers (no Batik, no
      ImageSharp.Drawing dependency). Richer SVG (gradients, filters, `<use>`) is future work.
- [ ] Replace `commons-logging` call sites with `Microsoft.Extensions.Logging`.
