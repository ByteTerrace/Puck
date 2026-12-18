# Branding

This directory owns Puck's maintained visual assets and the map of their
consumers. Use it when you need the product mark, a browser icon, the palette,
or the distribution check. The manifest records the intended
variant for every maintained asset; the rasters are retained from the existing
site, dashboard, and editor consumers without pixel edits.

This is the Puck project's own brand — the docs site, NuGet, and the editor
extension. A product's own branding, when it defines one, lives under that
product's own content root rather than here.

## Canonical assets

The stable source names live under [`assets/`](assets). `puck-logo-200.png` is
the primary product mark for the documentation site and NuGet package. The
dashboard portal uses the authored `puck-logo-256.png` header variant, and the
VS Code extension retains its separate `puck-editor-icon-128.png` variant.
The favicon, touch icon, and dark application icons are canonicalized by size.
The favicon carries only the 16 to 48 pixel images a browser uses for tabs and
bookmarks; larger icons come from the PNG links and the web manifest, so every
first visit does not download them twice.
Choose the smallest supplied size that matches the consumer's declared slot;
do not resize a raster in a source change.

The site palette and light/dark tokens live in
[`tokens.css`](tokens.css). The checked-in
[`docs/site/_theme/tokens.css`](../docs/site/_theme/tokens.css) is its staged
copy for the deployed site. The site theme and the DocFX adapter import that
copy while keeping their layout rules local; the dashboard imports the
canonical file directly and adds only Mantine bindings. The existing self-hosted
Lora and JetBrains Mono files remain under
[`docs/site/_theme/fonts/`](../docs/site/_theme/fonts/); their existing font
license and provenance treatment is unchanged.

The shared `--font-body` and `--font-code` stacks live beside the palette. Site
and DocFX consume them directly; the dashboard keeps its longer code fallback
where its local component rules require it. Consolidate a duplicated web
palette value into a shared token only where every consuming adapter can read
it without changing its layout or behavior; keep a local value where an
adapter's layout depends on it.

| Variant | Preview | Use |
| --- | --- | --- |
| Primary 200 | <img src="assets/puck-logo-200.png" alt="Primary Puck square mark" width="96"> | Documentation site and package icon |
| Portal 256 | <img src="assets/puck-logo-256.png" alt="Dashboard portal Puck mark" width="96"> | Dashboard header |
| Steam library | <img src="assets/puck-steam-wide.png" alt="Puck mark on its Steam library banner" width="96"> | The installed game in the Steam library: cover, banner, background and logo (`puck-steam-*.png`), composed from the marks at their authored sizes |
| Editor 128 | <img src="assets/puck-editor-icon-128.png" alt="Puck editor extension mark" width="96"> | VS Code extension |

## Distribution map

`docs/site` is the source for the staged documentation site and its `_theme`
directory is copied beside the generated API reference by `puck docs build`.
The NuGet pack target consumes the canonical 200px mark directly as `icon.png`.
The dashboard host serves the shared favicon, touch icon, and app-icon sizes;
its portal keeps the 256px header variant. The VS Code extension's `icon.png`
is a synchronized copy of the 128px variant.

Prefer a direct reference to the canonical source where a package's build
permits one, the way the NuGet pack target does. Where a package instead needs
an in-package copy, derive or synchronize it from the canonical asset and cover
it with the deterministic drift check below rather than let the copy diverge
silently. Inspect a package's own license selection before summarizing its
terms here: a Gaming Brick package can carry different license terms from the
engine.

## Updating an asset

Replace the canonical bytes deliberately, then update or add copy entries in
[`manifest.json`](manifest.json) for every consumer. Keep a distinct manifest asset when a consumer's authored dimensions
or treatment are intentional. Run the deterministic check from the repository
root:

```powershell
puck generate branding --check
```

Run `puck generate branding` after changing a canonical file to update every
non-deferred copy from the manifest, then run the read-only check again:

```text
puck generate branding
puck generate branding --check
```

The command validates every canonical file and every destination path before it
writes. `--check` fails on a missing canonical or active consumer file, or on an
active distributed copy whose bytes differ from its canonical file; no hash is
recorded. Deferred
consumers are counted and retain path validation, but their files are not
synchronized or required to exist. The verification workflow runs this check
with the candidate CLI; see [contributing](../docs/contributing.md).

## Documentation

📚 [Engine manual](../docs/README.md) · 🛠️ [Contributing](../docs/contributing.md)
