# Bundled fonts

The `Liberation*` TrueType fonts in this folder are embedded as resources and used by the default
`LiberationFontResolver` so the PDF renderer works out of the box on any platform, without fonts installed on it.

The Liberation fonts are metric-compatible substitutes for Arial (Sans), Times New Roman (Serif),
and Courier New (Mono).

- Copyright (c) 2010 Google Corporation (Reserved Font Name: Arimo, Tinos, Cousine)
- Copyright (c) 2012 Red Hat, Inc. (Reserved Font Name: Liberation)
- Licensed under the **SIL Open Font License, Version 1.1** — <http://scripts.sil.org/OFL>

These fonts are redistributable under the OFL; this notice satisfies the attribution requirement.
Applications register their own fonts with `FopProcessor.RegisterFont` or `RegisterFontsDirectory`.
