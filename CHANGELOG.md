# Changelog

All notable changes to this package are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com), and the package uses SemVer.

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
