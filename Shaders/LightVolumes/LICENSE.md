VRC Light Volumes — vendored shader include
===========================================

The files in this folder (LightVolumes.cginc, LightVolumesBuildConfig.cginc) are a
vendored copy of the shader include from VRC Light Volumes. They are bundled here so
the Retro Reflective package is self-contained and its shaders still compile in
worlds that do not have the Light Volumes package installed (LightVolumeSH() falls
back to unity_SH* light probes when _UdonLightVolumeEnabled == 0).

  Source:   https://github.com/REDSIM/VRCLightVolumes   (UPM: red.sim.lightvolumes)
  Original: Packages/red.sim.lightvolumes/Shaders/LightVolumes.cginc

The vendored code is copied unmodified. It is distributed under its original MIT
license (reproduced below). The retro shaders select this bundled copy via the
RETRO_LV_VENDORED define in RetroReflectiveCore.cginc.

---------------------------------------------------------------------

MIT License

Copyright (c) 2025 RED_SIM

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.