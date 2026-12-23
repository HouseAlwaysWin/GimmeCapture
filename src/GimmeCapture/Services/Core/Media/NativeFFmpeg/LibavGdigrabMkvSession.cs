using System;
using GimmeCapture.Models;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using FFmpeg.AutoGen;
using SkiaSharp;

namespace GimmeCapture.Services.Core.Media.NativeFFmpeg;

/// <summary>
/// Captures a screen region and writes an H.264/x265-in-Matroska segment. On Windows the region comes through Desktop
/// Duplication where it can, gdigrab otherwise (<see cref="RegionCaptureSource"/>); on Linux through x11grab.
/// </summary>
internal sealed class LibavGdigrabMkvSession : LibavRecordingSession
{
    /// <summary>Composite a webcam picture-in-picture into each frame.</summary>
    public bool EnableWebcam { get; set; }

    /// <summary>dshow device name of the webcam (as listed by ffmpeg -list_devices).</summary>
    public string WebcamDeviceName { get; set; } = string.Empty;

    /// <summary>PiP corner: 0 = top-left, 1 = top-right, 2 = bottom-left, 3 = bottom-right.</summary>
    public int WebcamCorner { get; set; } = 3;

    /// <summary>PiP width as a fraction of the frame width (e.g. 0.18 / 0.25 / 0.33).</summary>
    public float WebcamWidthFraction { get; set; } = 0.25f;

    /// <summary>Clip the webcam PiP to a circle with a ring border instead of a rectangle.</summary>
    public bool WebcamCircular { get; set; }

    /// <summary>Burn a cursor spotlight ring into each frame.</summary>
    public bool HighlightCursor { get; set; }

    /// <summary>Burn a click ripple into each frame.</summary>
    public bool HighlightClicks { get; set; }

    /// <summary>Burn recently pressed keys (as chord pills) into each frame.</summary>
    public bool ShowKeystrokes { get; set; }

    /// <summary>
    /// Experimental: run capture/composite and encoding on separate threads (producer/consumer) so they
    /// overlap, reducing dropped frames at high resolution/fps with overlays. Default false keeps the
    /// proven single-threaded loop. Drops frames under sustained back-pressure rather than stalling capture.
    /// </summary>
    public bool PipelinedEncoding { get; set; }

    /// <summary>
    /// Timestamp output frames by wall-clock arrival time instead of a frame counter. Whenever gdigrab can't keep
    /// up with the target fps, a frame counter at 1/fps spacing yields a video SHORTER than real time (5 s
    /// captured → ~1 s playback). The recorded audio is real-time either way, so that same gap is exactly what
    /// desynchronises audio from video, growing as the recording runs. Wall-clock PTS keeps the output duration
    /// equal to real time (lower effective fps, but correct speed and in sync).
    /// </summary>
    /// <remarks>
    /// Works with <see cref="PipelinedEncoding"/>: PTS is stamped on the producer thread at frame arrival and
    /// travels with the frame through the queue, so pipelining does not affect the timeline.
    /// </remarks>
    public bool UseWallClockPts { get; set; }

    /// <summary>
    /// Grab the region through Desktop Duplication where it can (Windows, a region on one display) rather than gdigrab.
    /// On by default; off records through the screen grab alone.
    /// </summary>
    public bool UseDesktopDuplication { get; set; } = true;

    /// <summary>
    /// What grabbed the last recording's frames: "ddagrab", "gdigrab" or "x11grab" (the screen grab once a duplication
    /// gave way to it); null before one has opened.
    /// </summary>
    public string? CaptureSourceName { get; private set; }

    protected override TimeSpan StartupGateTimeout => TimeSpan.FromSeconds(4);

    protected override TimeSpan DisposeWait => TimeSpan.FromSeconds(8);

    protected override bool OnStartupGateTimedOut()
    {
        // Live capture may need longer than startup window before first frame is encoded.
        // Keep session running and report started; runtime errors are still surfaced by worker completion.
        LogNative("StartupGate: timeout, return started=true.");
        return true;
    }

    public Task<bool> StartAsync(string outputPath, int offsetX, int offsetY, int width, int height, int fps, bool drawMouse, VideoCodec codec)
    {
        FFmpegRuntime.EnsureInitialized();
        LogNative($"StartAsync requested: out={outputPath}, x={offsetX}, y={offsetY}, w={width}, h={height}, fps={fps}, drawMouse={drawMouse}, codec={codec}");
        return StartWorker((ct, firstFrameTcs) =>
            RunTranscode(outputPath, offsetX, offsetY, width, height, fps, drawMouse, codec, ct, firstFrameTcs));
    }

    private unsafe void RunTranscode(
        string outputPath,
        int offsetX,
        int offsetY,
        int width,
        int height,
        int fps,
        bool drawMouse,
        VideoCodec codec,
        CancellationToken ct,
        TaskCompletionSource<bool> firstFrameTcs)
    {
        AVFrame* captured = null;
        DuplicationDevice? duplication = null;
        RegionCaptureSource? capture = null;
        RecordingSegmentWriter? writer = null;
        CapturedFrameConverter? converter = null;
        CaptureSourceName = null;

        // Optional webcam picture-in-picture, composited per frame via a BGRA round-trip in the encode loop.
        WebcamPipCompositor? webcam = null;
        if (EnableWebcam && !string.IsNullOrWhiteSpace(WebcamDeviceName))
        {
            try
            {
                webcam = new WebcamPipCompositor(WebcamDeviceName, WebcamCorner, WebcamWidthFraction, WebcamCircular);
                webcam.Start();
            }
            catch (Exception ex)
            {
                LogNative($"Webcam PiP unavailable: {ex.Message}");
                webcam = null;
            }
        }

        // Optional per-frame cursor / click overlay, burned in via the same BGRA round-trip.
        CursorOverlayRenderer? overlay = (HighlightCursor || HighlightClicks)
            ? new CursorOverlayRenderer(offsetX, offsetY, HighlightCursor, HighlightClicks)
            : null;

        // Optional keystroke overlay (recent keys as fading pills along the bottom).
        KeystrokeOverlayRenderer? keystrokes = ShowKeystrokes ? new KeystrokeOverlayRenderer() : null;

        // One per-frame draw combining all overlays: cursor/click first, webcam PiP, then keystrokes on top.
        Action<SKBitmap>? composite = (overlay != null || webcam != null || keystrokes != null)
            ? sk => { overlay?.Draw(sk); webcam?.Draw(sk); keystrokes?.Draw(sk); }
            : null;

        captured = ffmpeg.av_frame_alloc();

        try
        {
            // Desktop Duplication's Direct3D device takes about as long to make as the encoder takes to open, so it is
            // made on a thread of its own meanwhile; the display is duplicated once the encoder is open.
            Task<DuplicationDevice?>? preparing = UseDesktopDuplication
                ? Task.Factory.StartNew(
                    () => PrepareDesktopDuplication(offsetX, offsetY, width, height),
                    CancellationToken.None,
                    TaskCreationOptions.LongRunning,
                    TaskScheduler.Default)
                : null;
            try
            {
                writer = RecordingSegmentWriter.Open(
                    outputPath, codec, PreferHardwareEncoder, width, height, fps, VideoCrf, VideoBitrate);
            }
            finally
            {
                // Waited for even when the encoder failed, so the device is let go of below.
                duplication = preparing?.GetAwaiter().GetResult();
            }

            // gdigrab is opened on this thread, which reads it: its GDI handles fail on another (EIO).
            DuplicationDevice? device = duplication;
            capture = new RegionCaptureSource(
                () => device != null ? LibavDesktopDuplicationSource.TryOpen(device, offsetX, offsetY, width, height, fps, drawMouse) : null,
                () => LibavScreenGrabSource.Open(offsetX, offsetY, width, height, fps, drawMouse));
            CaptureSourceName = capture.Name;
            LogNative($"Capture source: {capture.Name}");

            SelectedEncoderName = writer.EncoderName;
            EncoderOpenTime = writer.EncoderOpenTime;
            LastWarningMessage = writer.EncoderWarning;
            if (!string.IsNullOrWhiteSpace(writer.EncoderWarning))
            {
                LogNative(writer.EncoderWarning);
            }
            LogNative($"Selected encoder: {writer.EncoderName}");

            converter = new CapturedFrameConverter(width, height, writer.Encoder, composite);
            WallClockPts? wallClock = UseWallClockPts ? new WallClockPts(writer.Encoder->time_base) : null;

            if (PipelinedEncoding)
            {
                RunPipelinedEncode(capture, captured, writer, converter, wallClock, firstFrameTcs, ct);
            }
            else
            {
                while (!ct.IsCancellationRequested && capture.TryRead(captured, ct))
                {
                    EncodeCaptured(captured, writer, converter, wallClock, firstFrameTcs);
                }

                writer.Flush();
            }

            CaptureSourceName = capture.Name;
            writer.WriteTrailer();
            VideoLength = writer.VideoLength;

            if (writer.FrameCount == 0)
            {
                throw new InvalidOperationException("Recording pipeline produced zero frames.");
            }

            long outputBytes = 0;
            try
            {
                if (System.IO.File.Exists(outputPath))
                {
                    outputBytes = new System.IO.FileInfo(outputPath).Length;
                }
            }
            catch
            {
                // ignore telemetry failure
            }

            AppLog.Debug("LibavGdigrabMkvSession", $"[LibavGdigrab] segment done: frames={writer.FrameCount}, packets={writer.PacketCount}, output='{outputPath}', bytes={outputBytes}");
        }
        finally
        {
            webcam?.Dispose();
            overlay?.Dispose();
            keystrokes?.Dispose();

            // A segment that never got a frame holds the file's header alone, which the finalize would take for one:
            // the encoder opens before the capture, so a capture that does not open left one behind.
            bool wroteNothing = writer != null && writer.FrameCount == 0;
            writer?.Dispose();
            if (wroteNothing)
            {
                TryDelete(outputPath);
            }

            capture?.Dispose();
            duplication?.Dispose();
            SafeFreeFrame(&captured);
            converter?.Dispose();
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            System.IO.File.Delete(path);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            AppLog.Debug("RecordingNative", ex);
        }
    }

    // The Direct3D device for duplicating the display that holds the region, or null where none does or no device is
    // made, and the screen grab records it. Never throws.
    private static DuplicationDevice? PrepareDesktopDuplication(int x, int y, int width, int height)
    {
        using var raised = UiPriority.RaiseFor(); // the start waits for it
#if WINDOWS
        if (OperatingSystem.IsWindows())
        {
            try
            {
                if (!LibavDesktopDuplicationSource.Available)
                {
                    LogNative("Desktop Duplication: this FFmpeg has no ddagrab filter.");
                    return null;
                }

                return GimmeCapture.Services.Platforms.Windows.DxgiOutputs.TryCreateDuplicationDevice(x, y, width, height);
            }
            catch (Exception ex)
            {
                AppLog.Warning("RecordingNative.DesktopDuplication", ex);
            }
        }
#endif
        return null;
    }

    // Single-threaded encode step: hands the captured frame to the encoder as it is when it already is what the encoder
    // takes, or converts it into the writer's frame, and encodes it here.
    private static unsafe void EncodeCaptured(
        AVFrame* captured,
        RecordingSegmentWriter writer,
        CapturedFrameConverter converter,
        WallClockPts? wallClock,
        TaskCompletionSource<bool> firstFrameTcs)
    {
        bool asIs = converter.PassesThrough(captured);
        if (!asIs)
        {
            converter.Convert(captured, writer.FrameToFill());
        }

        long framePts = wallClock?.Next() ?? writer.FrameCount;

        if (writer.FrameCount == 0)
        {
            firstFrameTcs.TrySetResult(true);
        }

        if (asIs)
        {
            writer.EncodeAsIs(captured, framePts);
        }
        else
        {
            writer.EncodeFrame(framePts);
        }
    }

    // Producer/consumer variant of the encode loop. This (the worker) thread grabs + composites
    // each frame into a fresh encoder-format frame and hands it to a bounded queue; a dedicated encoder
    // thread drains the queue and muxes. Capture/composite and the (CPU-heavy) software encode overlap.
    // The writer (encoder + muxer) is used only by the consumer thread, until the producer writes the trailer after
    // joining it; the producer only reads the encoder's frame size, format and time base, fixed once it is open.
    // Under sustained back-pressure full-queue frames are dropped rather than stalling capture. Each queued frame is
    // owned by exactly one side (consumer after encode, producer on drop), so there is no double-free.
    private static unsafe void RunPipelinedEncode(
        RegionCaptureSource capture,
        AVFrame* captured,
        RecordingSegmentWriter writer,
        CapturedFrameConverter converter,
        WallClockPts? wallClock,
        TaskCompletionSource<bool> firstFrameTcs,
        CancellationToken ct)
    {
        using var queue = new BlockingCollection<IntPtr>(boundedCapacity: 8);
        Exception? consumerEx = null;
        AVCodecContext* encCtx = writer.Encoder;
        long producedFrames = 0; // dropped frames included; the writer counts the ones it encodes

        var consumer = new Thread(() =>
        {
            try
            {
                foreach (IntPtr p in queue.GetConsumingEnumerable())
                {
                    writer.EncodeAndFree((AVFrame*)p, "send_frame(enc,pipe)");
                }

                // Flush the encoder on the thread that owns it.
                writer.Flush("flush_encoder(pipe)");
            }
            catch (Exception ex)
            {
                consumerEx = ex;
            }
        })
        // The capture drops a frame this has left no room for. libx265's own threads, which do its work, stay at normal.
        { IsBackground = true, Name = "RecordEncode", Priority = UiPriority.Level };
        consumer.Start();

        try
        {
            while (!ct.IsCancellationRequested && consumerEx == null && capture.TryRead(captured, ct))
            {
                ComposeEnqueue(captured, encCtx, converter, wallClock, queue, ref producedFrames, firstFrameTcs);
            }
        }
        finally
        {
            queue.CompleteAdding();
            consumer.Join();

            // Free any frames the consumer didn't drain (e.g. it faulted early).
            while (queue.TryTake(out IntPtr leftover))
            {
                var lf = (AVFrame*)leftover;
                ffmpeg.av_frame_free(&lf);
            }
        }

        if (consumerEx != null)
        {
            throw consumerEx;
        }
    }

    // Producer half of the pipeline: convert the captured frame into a fresh encoder-format frame and enqueue it,
    // dropping it if the queue is full. Its pts is stamped here, at arrival, and travels with it through the queue
    // (the consumer only encodes), so wall-clock pacing is as correct pipelined as not.
    private static unsafe void ComposeEnqueue(
        AVFrame* captured,
        AVCodecContext* encCtx,
        CapturedFrameConverter converter,
        WallClockPts? wallClock,
        BlockingCollection<IntPtr> queue,
        ref long producedFrames,
        TaskCompletionSource<bool> firstFrameTcs)
    {
        AVFrame* encFrame;
        if (converter.PassesThrough(captured))
        {
            // A second reference to the captured pixels, which the next grab leaves alone: it fills a buffer of its own.
            encFrame = ffmpeg.av_frame_clone(captured);
            if (encFrame == null)
            {
                throw new OutOfMemoryException("frame_clone(enc,pipe)");
            }

            RecordingSegmentWriter.ClearSourceProperties(encFrame);
        }
        else
        {
            encFrame = ffmpeg.av_frame_alloc();
            try
            {
                encFrame->format = (int)encCtx->pix_fmt;
                encFrame->width = encCtx->width;
                encFrame->height = encCtx->height;
                ThrowIfErr(ffmpeg.av_frame_get_buffer(encFrame, 32), "frame_get_buffer(enc,pipe)");
                converter.Convert(captured, encFrame);
            }
            catch
            {
                ffmpeg.av_frame_free(&encFrame);
                throw;
            }
        }

        encFrame->pts = wallClock?.Next() ?? producedFrames;
        producedFrames++;
        if (producedFrames == 1)
        {
            firstFrameTcs.TrySetResult(true);
        }

        if (!queue.TryAdd((IntPtr)encFrame))
        {
            // Queue full — drop this frame rather than stall capture.
            ffmpeg.av_frame_free(&encFrame);
        }
    }

    private static unsafe void SafeFreeFrame(AVFrame** frame)
    {
        if (frame != null && *frame != null)
        {
            ffmpeg.av_frame_free(frame);
        }
    }

    private static void ThrowIfErr(int err, string ctx)
    {
        if (err < 0)
        {
            throw FFmpegErrors.ToException(err, ctx);
        }
    }

    /// <summary>
    /// Converts each captured frame into the encoder's pixel format and size. With overlays to burn in (cursor,
    /// clicks, webcam picture-in-picture, keystrokes) it goes through a BGRA frame they are drawn on; otherwise it
    /// scales directly. The scalers and the BGRA frame are set up from the first frame and kept until the frames
    /// change format or size (from a source that took over from another) or it is disposed.
    /// </summary>
    private sealed unsafe class CapturedFrameConverter : IDisposable
    {
        private readonly int _captureWidth;
        private readonly int _captureHeight;
        private readonly AVPixelFormat _targetFormat;
        private readonly AVColorSpace _targetSpace;
        private readonly AVColorRange _targetRange;
        private readonly int _targetWidth;
        private readonly int _targetHeight;
        private readonly Action<SKBitmap>? _overlays;
        private SwsContext* _toTarget;
        private SwsContext* _toBgra;
        private AVFrame* _bgra;
        private AVPixelFormat _sourceFormat;
        private int _sourceWidth;
        private int _sourceHeight;

        /// <param name="captureWidth">The region's width, standing in for a frame that carries none.</param>
        /// <param name="captureHeight">The region's height, likewise.</param>
        /// <param name="encoder">The opened encoder, whose pixel format and size every frame is converted to.</param>
        /// <param name="overlays">Draws every overlay onto a BGRA frame, or null when there are none.</param>
        public CapturedFrameConverter(int captureWidth, int captureHeight, AVCodecContext* encoder, Action<SKBitmap>? overlays)
        {
            _captureWidth = captureWidth;
            _captureHeight = captureHeight;
            _targetFormat = encoder->pix_fmt;
            _targetSpace = encoder->colorspace;
            _targetRange = encoder->color_range;
            _targetWidth = encoder->width;
            _targetHeight = encoder->height;
            _overlays = overlays;
        }

        /// <summary>
        /// Whether <paramref name="captured"/> already is what the encoder takes, in its pixel format and size with nothing
        /// to draw on it, so it is encoded as it is rather than converted: BGRA from either grabber for NVENC and AMF.
        /// Converting it was a copy of every frame, 48-49 M cycles a second of a 1450x900 recording's 263-265.
        /// </summary>
        public bool PassesThrough(AVFrame* captured) =>
            _overlays == null
            && (AVPixelFormat)captured->format == _targetFormat
            && captured->width == _targetWidth
            && captured->height == _targetHeight;

        /// <summary>Converts <paramref name="captured"/> into <paramref name="target"/>, a frame in the encoder's format.</summary>
        public void Convert(AVFrame* captured, AVFrame* target)
        {
            var srcFmt = (AVPixelFormat)captured->format;
            int srcW = captured->width > 0 ? captured->width : _captureWidth;
            int srcH = captured->height > 0 ? captured->height : _captureHeight;
            if (_toTarget == null || srcFmt != _sourceFormat || srcW != _sourceWidth || srcH != _sourceHeight)
            {
                Release();
                SetUp(srcFmt, srcW, srcH);
            }

            if (_overlays != null)
            {
                // captured → BGRA, the overlays drawn onto those pixels in place, then BGRA → encoder format.
                ffmpeg.sws_scale(_toBgra, captured->data, captured->linesize, 0, captured->height, _bgra->data, _bgra->linesize);

                var info = new SKImageInfo(_bgra->width, _bgra->height, SKColorType.Bgra8888, SKAlphaType.Premul);
                using (var sk = new SKBitmap())
                {
                    if (sk.InstallPixels(info, (IntPtr)_bgra->data[0], _bgra->linesize[0]))
                    {
                        _overlays(sk);
                    }
                }

                ffmpeg.sws_scale(_toTarget, _bgra->data, _bgra->linesize, 0, _bgra->height, target->data, target->linesize);
            }
            else
            {
                ffmpeg.sws_scale(_toTarget, captured->data, captured->linesize, 0, captured->height, target->data, target->linesize);
            }
        }

        private void SetUp(AVPixelFormat srcFmt, int srcW, int srcH)
        {
            _sourceFormat = srcFmt;
            _sourceWidth = srcW;
            _sourceHeight = srcH;

            if (_overlays != null)
            {
                _toBgra = ffmpeg.sws_getContext(
                    srcW, srcH, srcFmt,
                    srcW, srcH, AVPixelFormat.AV_PIX_FMT_BGRA,
                    (int)SwsFlags.SWS_FAST_BILINEAR, null, null, null);
                _toTarget = ffmpeg.sws_getContext(
                    srcW, srcH, AVPixelFormat.AV_PIX_FMT_BGRA,
                    _targetWidth, _targetHeight, _targetFormat,
                    (int)SwsFlags.SWS_FAST_BILINEAR, null, null, null);
                if (_toBgra == null || _toTarget == null)
                {
                    throw new InvalidOperationException("sws_getContext failed for BGRA composite path.");
                }

                LibavColorMatrix.WriteAs(_toTarget, _targetSpace, _targetRange);

                _bgra = ffmpeg.av_frame_alloc();
                _bgra->format = (int)AVPixelFormat.AV_PIX_FMT_BGRA;
                _bgra->width = srcW;
                _bgra->height = srcH;
                ThrowIfErr(ffmpeg.av_frame_get_buffer(_bgra, 32), "frame_get_buffer(bgra)");
            }
            else
            {
                _toTarget = ffmpeg.sws_getContext(
                    srcW, srcH, srcFmt,
                    _targetWidth, _targetHeight, _targetFormat,
                    (int)SwsFlags.SWS_FAST_BILINEAR, null, null, null);
                if (_toTarget == null)
                {
                    throw new InvalidOperationException($"sws_getContext failed for src={srcFmt} {srcW}x{srcH} -> dst={_targetFormat} {_targetWidth}x{_targetHeight}");
                }

                LibavColorMatrix.WriteAs(_toTarget, _targetSpace, _targetRange);
            }
        }

        public void Dispose() => Release();

        private void Release()
        {
            if (_toTarget != null)
            {
                ffmpeg.sws_freeContext(_toTarget);
                _toTarget = null;
            }

            if (_toBgra != null)
            {
                ffmpeg.sws_freeContext(_toBgra);
                _toBgra = null;
            }

            if (_bgra != null)
            {
                AVFrame* bgra = _bgra;
                ffmpeg.av_frame_free(&bgra);
                _bgra = null;
            }
        }
    }

    /// <summary>
    /// Stamps frames by when they are captured rather than by count (see <see cref="UseWallClockPts"/>): the time since
    /// the first frame times fps, in the encoder's 1/fps time base. The clock starts at that first frame, so it is pts 0
    /// however long capture took to start, and a frame landing in the same tick as the one before is moved one tick on,
    /// so timestamps only increase. Both paths stamp on the capture thread, so it needs no locking.
    /// </summary>
    private sealed class WallClockPts
    {
        private readonly Stopwatch _clock = new();
        private readonly double _fps;
        private long _last = -1;

        public WallClockPts(AVRational timeBase)
        {
            _fps = timeBase.num != 0 ? timeBase.den / (double)timeBase.num : 30.0;
        }

        public long Next()
        {
            if (!_clock.IsRunning)
            {
                _clock.Start();
            }

            long pts = (long)(_clock.Elapsed.TotalSeconds * _fps);
            if (pts <= _last)
            {
                pts = _last + 1;
            }

            _last = pts;
            return pts;
        }
    }
}
