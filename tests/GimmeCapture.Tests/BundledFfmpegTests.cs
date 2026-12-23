using System;
using System.IO;
using System.Linq;
using FFmpeg.AutoGen;
using GimmeCapture.Services.Core.Media.NativeFFmpeg;

namespace GimmeCapture.Tests;

// What the bundled FFmpeg must hold, and must not. .github/workflows/ffmpeg.yml builds it without DVD support; every
// build of BtbN's own, which the app shipped until 2026-12-23, links libdvdcss, and that decrypts DVDs.
public sealed unsafe class BundledFfmpegTests
{
    public BundledFfmpegTests() => FFmpegRuntime.EnsureInitialized();

    [Fact]
    public void ItCannotReadDvds() => Assert.True(ffmpeg.av_find_input_format("dvdvideo") == null);

    [Fact]
    public void NoLibrary_HoldsTheDvdDecryption()
    {
        // A variable libdvdcss reads from the environment: its name stays in the file when the symbols are stripped.
        byte[] trace = "DVDCSS_METHOD"u8.ToArray();
        string[] libraries = Directory.GetFiles(ffmpeg.RootPath).Where(path => Path.GetExtension(path) != ".txt").ToArray();

        Assert.NotEmpty(libraries);
        Assert.Empty(libraries.Where(path => File.ReadAllBytes(path).AsSpan().IndexOf(trace) >= 0).Select(Path.GetFileName));
    }

    [Theory]
    [InlineData("libx264")]
    [InlineData("libx265")]
    [InlineData("libsvtav1")]
    [InlineData("libaom-av1")]
    [InlineData("h264_nvenc")]
    [InlineData("hevc_nvenc")]
    [InlineData("av1_nvenc")]
    [InlineData("aac")]
    [InlineData("libopus")]
    [InlineData("libmp3lame")]
    [InlineData("gif")]
    public void ItHasTheEncodersTheAppNames(string name) => Assert.True(ffmpeg.avcodec_find_encoder_by_name(name) != null);

    [Fact]
    public void ItCanCaptureThisSystem()
    {
        string[] inputs = OperatingSystem.IsWindows() ? ["gdigrab", "dshow"] : ["x11grab", "pulse", "video4linux2,v4l2"];

        Assert.All(inputs, name => Assert.True(ffmpeg.av_find_input_format(name.Split(',')[0]) != null, name));
        Assert.Equal(OperatingSystem.IsWindows(), ffmpeg.avfilter_get_by_name("ddagrab") != null);
    }
}
