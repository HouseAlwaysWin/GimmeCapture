Native FFmpeg DLLs (GPL shared build) for FFmpeg.AutoGen 8.x.

Populate this folder before release builds:
  powershell -ExecutionPolicy Bypass -File ../../../scripts/ensure-ffmpeg-libs.ps1

Or manually download the archive that script names and copy all *.dll from its bin\ folder into this directory.

Required at runtime next to GimmeCapture.exe under ffmpeg-lib\ (see FFmpegRuntime).
