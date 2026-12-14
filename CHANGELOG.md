# Changelog

All notable changes to this package are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com), and the package uses SemVer.

## [0.2.2] - 2026-12-14

### Fixed

- **Impostor shader now works standalone on any mesh.** Assigning
  `Retro Reflective/Impostor` to a plain Unity plane (or any static mesh)
  rendered nothing: the vertex stages trusted the spawner's baked UV
  streams, so a mesh without them read back zero or garbage — a zero region
  normal made the facing gate kill the glint, and a garbage radius closed
  the cross-fade. Both passes now validate the contract instead (corners at
  exactly [-1,1] AND a unit-length baked normal): region radius falls back
  to 0 (the size clamp still guarantees a dot), the region normal falls back
  to the mesh's own NORMAL then the object's +Y axis, and the corner
  template + star shape come from the host mesh's uv0 remapped to a unit
  square (a Unity plane is a 121-vertex grid — per-vertex position
  normalization would collapse it onto the square's boundary). Spawner-built
  quads (exact [-1,1] corners + baked normal) pass through this path
  bit-identical.

## [0.2.1] - 2026-12-14

### Fixed

- **Overlay Builder (window) output now persists.** Generated overlay and
  impostor-quad meshes were in-memory `Mesh` instances; Unity cannot serialize
  references to non-asset objects, so scene/prefab saves, reloads and the SDK's
  asset pipeline silently dropped them — the overlay and impostors vanished from
  uploaded avatars. The window now saves every generated mesh as a real `.asset`
  file in the overlay material's folder (the folder its save dialog chose); the
  derived impostor material lands in the same folder. Rebuilds replace the
  previous generated assets (Remove deletes them). The NDMF build pass is
  unchanged: it still generates in-memory, build-time-only meshes on every
  avatar build (by design).

### Changed

- The Overlay Builder window makes its output folder explicit: a HelpBox in
  the Output section, a tooltip on the overlay-material field, and the save
  dialog title all state that the material's folder is where EVERY generated
  asset (meshes + derived impostor material) is saved.
- The Overlay Builder window pre-loads the package's bundled diamond-star
  template into the impostor "Shape texture" field — it no longer starts
  empty (the build-time fallback already used it; now it is visible and
  swappable from the first moment).
- README restructured around three usage patterns (standalone toon
  surface, overlay via Builder window or `RetroOverlayTarget` component,
  standalone impostor glint) and two install variants (ZIP drop-in /
  git URL). Clarified that window-built GameObjects upload as-is (the
  SDK bundles the live hierarchy — no scene save or prefab apply
  needed). Added an AI disclosure (created with Qwen 4 35B assistance)
  and a `RetroOverlayTarget` inspector tooltip clarifying it is applied
  by the NDMF build pass.

## [0.2.0] - 2026-12-14

### Changed

- **NDMF / Modular Avatar integration is now optional.** The build-pass code
  (`RetroOverlayPlugin`) compiles only when the `nadena.dev.ndmf` package is
  present, gated by the `RETRO_NDMF` compilation symbol (asmdef
  `versionDefines`). Projects without NDMF — e.g. VRChat worlds — can use the
  standalone Overlay Builder with zero compile errors; the auto-apply build
  pass simply isn't registered. (Verified in-editor: Unity tolerates
  name-based asmdef references to missing assemblies, so the editor assembly
  needs no split.)

## [0.1.0] - 2026-12-14

### Added

- Initial UPM package release. The retroreflective shader system was migrated
  from project assets (`Assets/RetroReflective/`) into this self-contained
  package; asset GUIDs were preserved so existing material references keep
  working.
- **Shaders**: `RetroOverlay`, `RetroSurface`, `RetroImpostor`, and the shared
  `RetroReflectiveCore.cginc` (MRM retroreflective model + unified-lit base +
  stereo view vector + per-light LV/probe loop).
- **Runtime**: `RetroOverlayTarget` build-time marker + `RetroOverlaySettings`.
- **Editor**: Retro Overlay Builder window, overlay/impostor builder, distance
  impostor spawner, and an NDMF build pass (`RetroOverlayPlugin`).
- **Vendored** VRC Light Volumes shader include (MIT, © RED_SIM) under
  `Shaders/LightVolumes/`, selected via `RETRO_LV_VENDORED`, so the package is
  self-contained.
