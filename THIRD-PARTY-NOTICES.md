# Third-Party Notices

GimmeCapture (the "Program") is licensed under the **GNU General Public License, version 3**
(see [LICENSE](LICENSE)). The Program combines and distributes the third-party components
listed below. The GPL applies to the Program as a whole; each component remains under its own
license, all of which are compatible with GPLv3.

The full text of every license is in the [`licenses`](licenses) folder, which every release carries beside the app and the
**Licenses** button on the About tab opens. The files there are written by
[`scripts/collect-licenses.py`](scripts/collect-licenses.py) from each component's own sources:

| File | Holds |
|---|---|
| `GimmeCapture.txt` | The GPLv3, GimmeCapture's own license ([LICENSE](LICENSE)) |
| `ffmpeg.txt` | FFmpeg and every library linked into its build, each with the revision it was built from |
| `packages.txt` | .NET and the NuGet packages |
| `fonts.txt` | The fonts |

## Why GimmeCapture is GPL

GimmeCapture bundles and links against **FFmpeg** compiled with `--enable-gpl`, which includes
the GPL-licensed **x264** and **x265** encoders used for H.264/H.265 recording and compression.
Because those components are under the GPL, the combined work — GimmeCapture as distributed —
must be, and is, released under the GPL.

## Native media components (copyleft — the reason for the GPL)

| Component | License | Source |
|---|---|---|
| **FFmpeg** (libavcodec/format/util/…), built with `--enable-gpl` | GPL-2.0-or-later (the GPL build; FFmpeg's own code is LGPL-2.1-or-later) | https://ffmpeg.org/ · build: [`ffmpeg.yml`](.github/workflows/ffmpeg.yml), with the scripts of https://github.com/FFmpeg-Builds/FFmpeg-Builds |
| **x264** (libx264) | GPL-2.0-or-later (or commercial) | https://www.videolan.org/developers/x264.html |
| **x265** (libx265) | GPL-2.0-or-later (or commercial) | https://www.videolan.org/developers/x265.html |

The exact FFmpeg build is **FFmpeg `n8.1.4-20261223`**, `win64-gpl-shared` and `linux64-gpl-shared` (avcodec-62 /
avformat-62 / avutil-60 ABI). This repository's [`ffmpeg.yml`](.github/workflows/ffmpeg.yml) workflow builds it from
unmodified sources with BtbN's build scripts and images, leaving out DVD support (libdvdread, libdvdnav and libdvdcss),
which the app does not use. The archives are in the
[`deps-ffmpeg-n8.1.4-20261223`](https://github.com/HouseAlwaysWin/GimmeCapture/releases/tag/deps-ffmpeg-n8.1.4-20261223)
prerelease and pinned by URL and SHA-256 in
[`scripts/ensure-ffmpeg-libs.ps1`](scripts/ensure-ffmpeg-libs.ps1) and
[`scripts/ensure-ffmpeg-libs-linux.sh`](scripts/ensure-ffmpeg-libs-linux.sh), which place the libraries in
`src/GimmeCapture/ffmpeg-lib/` at build time. They are **not** committed to this repository.

### Corresponding source (GPLv3 §6 / GPLv2 §3)

The complete corresponding source for FFmpeg, x264, and x265 is freely available from the
upstream projects linked above: FFmpeg's own source is its `n8.1.4` release tag, and the build
scripts that pin the source revision of every library bundled into this build are at
https://github.com/FFmpeg-Builds/FFmpeg-Builds/tree/162691525a439dbec17f5d01a8d241f134b7516d.
`licenses/ffmpeg.txt` lists each library with its repository and that revision. No GPL component is modified by
this project.

## Managed FFmpeg bindings

| Component | License | Source |
|---|---|---|
| **FFmpeg.AutoGen** (P/Invoke bindings) | MIT | https://github.com/Ruslan-B/FFmpeg.AutoGen |

## Permissively licensed dependencies (GPLv3-compatible)

These NuGet packages are under permissive licenses (MIT / Apache-2.0), which are compatible with
GPLv3:

| Package | License |
|---|---|
| Avalonia, Avalonia.Desktop, Avalonia.Themes.Fluent, Avalonia.Controls.ColorPicker, Avalonia.Fonts.Inter | MIT |
| ReactiveUI.Avalonia | MIT |
| NAudio | MIT |
| SkiaSharp | MIT |
| LLamaSharp, LLamaSharp.Backend.Cpu | MIT |
| Microsoft.ML.OnnxRuntime | MIT |
| ZLinq | MIT |
| Serilog, Serilog.Sinks.File | Apache-2.0 |

## Bundled fonts

| Font | License |
|---|---|
| Cinzel | SIL Open Font License 1.1 |
| Noto Serif TC | SIL Open Font License 1.1 |
| Noto Serif JP | SIL Open Font License 1.1 |
| Inter | SIL Open Font License 1.1 |

Noto Serif TC and JP are Regular (weight 400) instances of Google Fonts' variable fonts, made by
`scripts/make-cjk-fonts.py`.

## AI models

Local AI features (OCR, background removal, smart selection, translation) use models that are
**downloaded on demand** from the Modules tab and are **not** bundled with the Program. Each model is under its own
license, which the Modules tab names and links to:

| Model | Used for | License |
|---|---|---|
| U2Net | Background removal | [Apache-2.0](https://github.com/xuebinqin/U-2-Net/blob/master/LICENSE) |
| SAM 2 | Smart selection | [Apache-2.0](https://github.com/facebookresearch/sam2/blob/main/LICENSE) |
| PaddleOCR (as converted by RapidOCR) | Text recognition | [Apache-2.0](https://github.com/PaddlePaddle/PaddleOCR/blob/main/LICENSE) |
| Hy-MT3 | Translation | [Apache-2.0](https://huggingface.co/tencent/Hy-MT3-1.8B-GGUF/blob/main/LICENSE.txt) |
| Gemma 3, TranslateGemma | Translation | [Gemma Terms of Use](https://ai.google.dev/gemma/terms), which the app asks you to agree to before the download |

Gemma is provided under and subject to the Gemma Terms of Use found at ai.google.dev/gemma/terms.
