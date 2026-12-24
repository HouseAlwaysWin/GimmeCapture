using System;
using System.IO;
using System.Runtime.Versioning;
using GimmeCapture.Services.Core.Media;

namespace GimmeCapture.Tests;

public sealed class RecordingReadAheadTests
{
    [WindowsFact]
    [SupportedOSPlatform("windows")]
    public void EveryLibrary_IsReadWhole_AndNothingElse()
    {
        string folder = Path.Combine(Path.GetTempPath(), "GimmeCapture.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllBytes(Path.Combine(folder, "avcodec-62.dll"), new byte[(1 << 20) + 5]);
            File.WriteAllBytes(Path.Combine(folder, "avutil-60.dll"), new byte[7]);
            File.WriteAllBytes(Path.Combine(folder, "README.txt"), new byte[11]);

            Assert.Equal((1 << 20) + 5 + 7, RecordingReadAhead.ReadThrough(folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
