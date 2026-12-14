# Retro Reflective Shaders

A VRChat-safe retroreflective shader system: a **per-light MRM retroreflective
overlay** plus a **distance impostor glint**, rendered over a **unified-lit
flat/toon base**. Built for eyes and reflective accents that should "light up"
when a light source aligns with the viewer — the retroreflective (cat-eye /
road-sign) look.

## Highlights

- **MRM retroreflective model** (Minimal Retroreflective Microfacet Model)
  evaluated with the reflected view vector, so a curved surface (e.g. an eye)
  lights up all at once when retroaligned.
- **Per-light retro** across realtime lights, light probes, and VRC Light
  Volumes (parametric + baked), via the shared `RetroReflectiveCore.cginc`.
- **Unified-lit base** (OpenLit-style flat/toon): dark when unlit unless an
  artistic emission mix is enabled.
- **Stereo-correct** per-eye view vector (safe in VR single-pass stereo).
- **Overlay + impostor**: an additive transparent overlay over the untouched
  source mesh, plus a camera-facing distance impostor that takes over at range
  (minimum angular size, behind-facing gate so it never shines through the head).
- **No runtime C#** — pure shaders plus editor-only tooling.
- **Worlds welcome** — the Overlay Builder is standalone; NDMF/Modular Avatar
  is only needed for avatar build-time auto-apply, so the package also works
  in plain VRChat world projects (signs, road markings, NPC eyes, ...).
- **Self-contained**: a vendored copy of the VRC Light Volumes shader include
  (MIT) is bundled, so it works in worlds with or without the LV package.

## Shaders

| File | Role |
| --- | --- |
| `Shaders/RetroOverlay.shader` | Additive transparent retro overlay (over a source renderer). |
| `Shaders/RetroSurface.shader` | Unified-lit flat/toon base carrying the retro term. |
| `Shaders/RetroImpostor.shader` | Camera-facing distance impostor glint. |
| `Shaders/RetroReflectiveCore.cginc` | Shared MRM + unified-lighting + LV/probe core. |

## Tooling (Editor only)

- **Retro Overlay Builder** — menu **Retro Reflective → Overlay Builder**.
  Builds the overlay and/or the distance impostor for a target renderer; blank
  material slots are written to real `.mat` files; impostor F0 / intensity /
  sharpness persist into the materials. Build modes: `Overlay`, `Impostor`,
  `Both`. Standalone — no NDMF or Modular Avatar required.
- **`RetroOverlayTarget`** marker + **NDMF build pass** *(optional — needs
  NDMF)* — declare "apply retro here at build time." The NDMF processor
  applies it to the build-time avatar copy; the source prefab is never
  modified and the marker is stripped. Without NDMF the pass isn't
  registered; build manually with the Overlay Builder instead.

## Requirements

- Unity **2022.3**, **Built-in Render Pipeline** (Forward).
- **NDMF / Modular Avatar** — *optional, auto-detected* (details below).
  Required only for the build-time auto-apply pass; in projects without it
  — e.g. VRChat **worlds** — the package compiles with zero errors and the
  Overlay Builder works standalone.
- **VRC Light Volumes** — optional. A vendored include is bundled; without
  the LV package the retro term falls back to light probes automatically.

## Optional NDMF integration (auto-detected)

The package declares **no dependency on NDMF** (`dependencies` stays empty)
and there is nothing to configure. At compile time the editor asmdef checks —
via `versionDefines` — whether a package named `nadena.dev.ndmf` is present
in the project:

- **Present** (embedded, registry, or git — any install method counts) →
  the `RETRO_NDMF` symbol is defined and the avatar build pass compiles in.
- **Absent** (e.g. a plain VRChat world project) → the pass compiles to
  nothing; the standalone Overlay Builder works with zero console errors.

Install or remove NDMF / Modular Avatar later and the next recompile adapts
on its own — no edits to the package or the project manifest. The NDMF pass
is editor-only and never ships in a player build, world or avatar.

## Install

### Embedded (already set up in this project)

The package lives at `Packages/com.retrorefleciveslop.shaders/` and is
auto-detected — no `manifest.json` entry required.

### Via Git (other projects)

Add to that project's `Packages/manifest.json`:

```json
"com.retrorefleciveslop.shaders": "https://github.com/<you>/<repo>.git"
```

## Quick start

1. Menu **Retro Reflective → Overlay Builder**.
2. Choose a target renderer (e.g. an eye mesh, a sign quad, ...) and a build
   mode.
3. Assign or create the overlay / impostor materials — the builder writes
   `.mat` files for blank slots.
4. *(Avatars with NDMF — optional)* For automatic application during the
   avatar build, add a `RetroOverlayTarget` marker to the avatar (or the
   target renderer's GameObject) and set its overlay material + build mode in
   the inspector; the NDMF build pass applies it at Build & Test time. In
   worlds (or any project without NDMF), steps 1–3 are the whole workflow.

> Built materials and any light-volume examples are project content and stay
> in the consuming project under `Assets/RetroReflective/` — they are not part
> of the package.

## Third-party code

`Shaders/LightVolumes/` vendors the **VRC Light Volumes** shader include
(MIT, © 2025 RED_SIM, https://github.com/REDSIM/VRCLightVolumes) so the
package is self-contained. See `Shaders/LightVolumes/LICENSE.md`.

## License

MIT — see `LICENSE.md` (covers this package's own code; the vendored Light
Volumes include retains its own MIT license).
