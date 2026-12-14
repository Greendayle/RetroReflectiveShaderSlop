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
  material slots are written to real `.mat` files and every generated mesh to
  real `.asset` files, all in the overlay material's folder (the folder its
  save dialog chose); impostor F0 / intensity / sharpness persist into the
  materials. Build modes: `Overlay`, `Impostor`, `Both`. Standalone — no NDMF
  or Modular Avatar required. The built GameObjects are scene-side and upload
  as-is (the SDK bundles the live hierarchy); save the scene or apply them to
  the prefab only to keep them across sessions.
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

Two variants — both fully self-contained (the Light Volumes include is
vendored; no external dependencies).

### 1. ZIP download (drop-in folder)

Download the repo ZIP (**Code → Download ZIP**) and extract the folder that
contains `package.json` as a subfolder of either:

- **`Packages/`** — becomes an *embedded package*, auto-detected by Unity
  (no manifest entry required). This is how the dev project itself uses it.
- **`Assets/`** — becomes a plain asset folder; the bundled `.asmdef` files
  still create their assemblies (runtime + editor-only tooling) and the
  shaders/textures import normally.

It works right either way. Notes:

- Keep the `.meta` files — GUIDs keep shader/material references stable.
- The folder NAME does not matter (Unity reads the package identity from
  `package.json`), so a GitHub ZIP root like `RetroReflectiveShaderSlop-main`
  is fine — as long as `package.json` sits at that folder's root (if the ZIP
  nests the package in a subfolder, extract the inner folder).
- The impostor star template is resolved from the package path, then a legacy
  project path, then by name search — so even an `Assets/` drop in an
  arbitrary folder still finds it.

### 2. Git URL (Package Manager)

Unity **Window → Package Manager → “+” (top-left) → Install package from
git URL**, then paste:

```
https://github.com/Greendayle/RetroReflectiveShaderSlop.git
```

Or put the same line into `Packages/manifest.json`:

```json
"com.retrorefleciveslop.shaders": "https://github.com/Greendayle/RetroReflectiveShaderSlop.git"
```

The repository root must contain the package's `package.json` (the
`com.retrorefleciveslop.shaders` folder contents, as-is). If the package
lives in a subfolder of the repo, append `?path=/<folder>` to the URL.

> In the dev project the package is *embedded* at
> `Packages/com.retrorefleciveslop.shaders/` while the manifest also carries
> the git URL — the embedded copy wins as long as the folder exists (Unity
> gives embedded packages precedence). Remove the folder and the git
> dependency takes over.

## Quick start

Three ways to use the system — all VRChat-safe (Built-in RP, Forward,
stereo-correct).

### 1. Standalone toon surface

Use the unified-lit flat/toon base directly — no tooling needed:

1. Create a material with the shader **`Retro Reflective/Surface`** and
   assign it to any renderer.
2. Set **`_RetroMap`** (RGB = retro colour, A = mask — where the shine may
   appear), plus `_BaseColor` / `_BaseTex` and an optional `[HDR]`
   `_EmissionColor`.
3. Tune the retro knobs: `_RetroPower`, `_RetroSharpness`, `_RetroF0`,
   `_RetroModel` (Cheap Lobe / Physical MRM) and `_LVPerLight`.

The base is dark when unlit (toon) unless emission is set; the retro term
lights up per-light when the surface retro-aligns with the viewer — realtime
lights, light probes, or VRC Light Volumes.

### 2. Retro overlay over an existing renderer

An additive overlay drawn on top of the source mesh — the source's mesh,
material and transform are never modified. Two ways to apply it.

**a) Builder window (standalone — any project, worlds included)**

1. Menu **Retro Reflective → Overlay Builder**.
2. Drag the GameObject of the mesh you want to add retroreflection to into
   the **Source GameObject** field (it needs a SkinnedMeshRenderer or
   MeshRenderer — the resolved renderer is shown beneath the field).
3. Optionally set the **Mask** (assign `_RetroMap`; "Bake mask into
   geometry" is the primary region mechanism), a region pre-filter, and
   the **Build mode** (`Overlay` / `Impostor` / `Both`).
4. Assign an **Overlay material** — or leave it blank and the window asks
   where to save one. Every asset the build generates (derived impostor
   material, overlay mesh, impostor quads) lands in that material's folder
   as real `.mat` / `.asset` files.
5. Hit **Build** — the overlay/impostor GameObjects appear as scene-side
   siblings of the source. Upload right away: the SDK bundles the live
   hierarchy, so no scene save or prefab apply is needed. (Save the scene
   or apply to the prefab only to keep the GameObjects across sessions —
   the generated `.mat`/`.asset` files remain on disk either way.)

**b) RetroOverlayTarget component (non-destructive — NDMF avatar builds)**

1. **Select the mesh** you want to add retroreflection to — click its
   GameObject in the Hierarchy (the component may live on the avatar root
   or anywhere under it; put it on the target renderer's GameObject if
   you prefer).
2. **Add Component → type "Retro" → Retro Overlay Target**.
3. In the component's **Settings** block: assign **Overlay Material**
   (required — a material using the `Retro Reflective/Overlay` shader with
   your `_RetroMap` assigned), pick **Build Mode**, and tune the
   region/mask/impostor knobs. Optionally set **Target** to a specific
   renderer instead of this GameObject's own.
4. **Build & Test / upload** with the VRChat SDK: the NDMF pass builds the
   overlay onto the build-time avatar copy. The source prefab is never
   modified, and the component is stripped from the built avatar
   (**Remove At Build**).

> **The component is pure configuration** — it does nothing in the editor
> or at runtime by itself; it is applied during an NDMF-enabled avatar
> build. Without NDMF (e.g. a plain world project) the pass isn't
> registered — use the Builder window (2a) instead. Everything is
> auto-detected; the console stays clean either way.

### 3. Impostor glint, standalone

The distance impostor (camera-facing, angular-size-clamped glint) also works
without any overlay:

- **Via the window**: run the Builder with build mode **`Impostor`** — one
  billboard per connected shine region, bone-parented (follows gaze), with
  radius/normal/tint baked in.
- **Directly**: a material with the shader **`Retro Reflective/Impostor`**
  (`_ImpostorTex` = white star shape, `[HDR] _ImpostorTint` = glint colour,
  plus `_ImpostorMinDeg` / `_ImpostorMinPx` / `_ImpostorFade` /
  `_ImpostorBias` / `_ImpostorFacingGate`) on a quad following the spawner's
  UV contract (see `RetroImpostorSpawner.BuildQuadMesh`): `uv0` = corner
  0..1, `uv1` = mask rect (vestigial), `uv2` = (region radius in metres,
  surface normal in parent-local space). Place the GO at the glint's centre
  — the shader billboards from the GO origin and clamps the on-screen size
  with distance. Assign the bundled
  `Textures/Impostor_DiamondStar.png` to `_ImpostorTex` for the star shape
  (a fresh material defaults to a plain white quad glow).

  > **Standalone fallback** — the material also works on ANY mesh without the
  > spawner's baked UV streams (a plain Unity plane, quad, static mesh). The
  > shader validates the contract instead of trusting it: a missing `TEXCOORD2`
  > falls back to the mesh's own normal (then the object's +Y axis) for the
  > lobe and facing gate, and the corner template + star shape come from the
  > host mesh's `uv0` remapped to a unit square, so the glint billboards at the
  > clamped radius regardless of the host mesh's shape or vertex density
  > (Unity's plane is a 121-vertex grid — position-based corners would not
  > survive it). A mesh without UVs draws nothing. Spawner-built quads pass
  > through this path bit-identical.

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

## AI Disclosure

Parts of this package — code, shaders, editor tooling, and documentation —
were created with AI assistance using the **Qwen 4 35B** language model.
The vendored VRC Light Volumes include is not AI-generated; it is
third-party code under its own MIT license (see *Third-party code*).
