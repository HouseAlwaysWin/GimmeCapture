using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using ReactiveUI;
using ReactiveUI.Reactive;
using GimmeCapture.Models;
using GimmeCapture.Services.Core.Media.NativeFFmpeg;
using NAudio.Wave;

namespace GimmeCapture.Services.Core.Media;

public enum RecordingState { Idle, Recording, Paused }

public partial class RecordingService : ReactiveObject
{
    private readonly FFmpegDownloaderService _downloader;
    private readonly IAppSettingsService? _settingsService;
    private RecordingState _state = RecordingState.Idle;
    private readonly List<string> _segments = new();
    private readonly List<string> _audioSegments = new();
    private string _outputFile = string.Empty;
    private string _targetFormat = "mp4";
    private Rect _region;
    private bool _includeCursor = true;
    private PixelPoint _screenOffset;
    private double _visualScaling = 1.0;
    // HWND of the window to record via Windows Graphics Capture; IntPtr.Zero means desktop-region (gdigrab)
    // or multi-window. _windowHandles is the source of truth: 0 = region/monitor, 1 = single window,
    // 2+ = multi-window (composite or separate per _multiWindowMode).
    private IntPtr _windowHandle;
    private readonly List<IntPtr> _windowHandles = new();
    private MultiWindowMode _multiWindowMode = MultiWindowMode.Composite;

    // Separate-files mode: one track per window, each with its own segment list + output file, all sharing
    // the single audio capture. Empty unless recording multiple windows in Separate mode.
    private sealed class VideoTrack
    {
        public IntPtr Hwnd;
        public string OutputFile = string.Empty;
        public readonly List<string> Segments = new();
        public NativeFFmpeg.LibavWgcMkvSession? Session;

        // Set instead of <see cref="Session"/> when WGC produced no frames and the track fell back to capturing
        // the window's screen rectangle via gdigrab (separate-files mode). Finalize is session-agnostic (it works
        // off <see cref="Segments"/>), so only start/stop/dispose need to handle both kinds.
        public NativeFFmpeg.LibavGdigrabMkvSession? GdigrabSession;
    }
    private readonly List<VideoTrack> _tracks = new();

    /// <summary>Final output files produced in separate-files mode (one per window). Empty otherwise.</summary>
    public IReadOnlyList<string> SeparateOutputFiles =>
        _tracks.AsValueEnumerable()
            .Select(t => t.OutputFile)
            .Where(p => !string.IsNullOrEmpty(p) && File.Exists(p))
            .ToList();

    private bool IsSeparateMultiWindow =>
        _windowHandles.Count >= 2 && _multiWindowMode == MultiWindowMode.Separate;
    private int _fps = 30;
    private bool _recordSystemAudio;
    private bool _recordMicrophone;
    private string _micDeviceId = string.Empty;
    private double _micVolume = 1.0;
    private readonly List<string> _micSegments = new();
    private bool _isFinalizing;
    private double _finalizationProgress;
    // Encodes the sound to AAC as the recording goes, so the stop does not (RecordingSoundEncoder). Null without sound, for
    // GIF and WebM, and once the finalize took it.
    private RecordingSoundEncoder? _soundEncoder;
    private string _tempDir = string.Empty;
    private IWaveIn? _audioCapture;
    private WaveFileWriter? _audioWriter;
    private NAudio.CoreAudioApi.WasapiCapture? _micCapture;
    private WaveFileWriter? _micWriter;
    // Audio is written only for the stretch this segment's video captures: from its first frame until stop is
    // requested, cut inside each capture's bursts. See StartSegmentAsync and RecordingAudioGate.
    private readonly RecordingAudioGate _audioGate = new();
    private NAudio.CoreAudioApi.MMDevice? _micDevice;
    private int _startInProgress;
    private string _lastSelectedVideoEncoderName = string.Empty;
    private TimeSpan? _lastEncoderOpenTime;

    // Starts and resumes this run, numbered in the start timings: n=1 is the cold one.
    private static int _starts;

    // Live mute toggles for the active recording. When set, the corresponding audio capture writes silence
    // (zeros) instead of real samples, so the recorded WAV stays the same length and A/V stays in sync.
    // Reset to false at the start of each recording.
    public bool MuteSystemAudio { get; set; }
    public bool MuteMicrophone { get; set; }

    public RecordingState State
    {
        get => _state;
        private set => this.RaiseAndSetIfChanged(ref _state, value);
    }

    public string? OutputFilePath => _outputFile;
    // For a GIF recording (which can't hold audio), the audio-bearing mp4 the pin should use instead of the
    // silent .gif, so pin playback + non-gif re-exports keep sound. Null for other formats (their output has
    // the audio already) and when the gif recording captured no audio.
    public string? PinSourceFilePath { get; private set; }
    // Set by the pin handler before StopAsync so gif finalize builds the audio sidecar ONLY when the recording
    // will actually be pinned — Save/Copy (which use the .gif directly) don't pay the transcode/mux for a file
    // they'd ignore. Reset at StartAsync.
    public bool BuildPinAudioSidecar { get; set; }
    public string? LastRecordingPath => string.IsNullOrEmpty(_outputFile) ? null : _outputFile;
    public string LastStartError { get; private set; } = string.Empty;
    public string LastStartWarning { get; private set; } = string.Empty;
    /// <summary>True when the user requested system-audio / microphone capture but it was unavailable and the
    /// recording fell back to none — surfaced to the user as a toast so the loss isn't silent.</summary>
    public bool RequestedSystemAudioUnavailable { get; private set; }
    public bool RequestedMicrophoneUnavailable { get; private set; }
    public string LastSelectedVideoEncoderName => _lastSelectedVideoEncoderName;

    /// <summary>The <c>Recording.StartTimings</c> line of the last start or resume (see <see cref="RecordingStartTimings"/>).</summary>
    internal string? LastStartTimings { get; private set; }

    /// <summary>The <c>Recording.FinalizeTimings</c> line of the last single-output stop: how long each step took.</summary>
    internal string? LastFinalizeTimings { get; private set; }

    /// <summary>The <c>Recording.AudioGate</c> line of the last pause or stop (see <see cref="StopAudioAtVideoEndAsync"/>).</summary>
    internal string? LastAudioGate { get; private set; }

    public void ClearLastRecording() { _outputFile = string.Empty; }
    
    public long GetCurrentRecordingSizeBytes()
    {
        if (State == RecordingState.Idle) return 0;
        long totalSize = 0;
        try
        {
            foreach (var file in _segments)
            {
                if (File.Exists(file)) totalSize += new FileInfo(file).Length;
            }
            foreach (var file in _audioSegments)
            {
                if (File.Exists(file)) totalSize += new FileInfo(file).Length;
            }
            foreach (var file in _micSegments)
            {
                if (File.Exists(file)) totalSize += new FileInfo(file).Length;
            }
            foreach (var track in _tracks)
            {
                foreach (var file in track.Segments)
                {
                    if (File.Exists(file)) totalSize += new FileInfo(file).Length;
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Debug("Recording.SegmentSize", ex);
        }

        // Apply estimation multiplier because intermediate MKV H.264 segments
        // are much more compressed than the finalized GIF format.
        if (_targetFormat == "gif")
        {
            var quality = _settingsService?.Settings.VideoQuality ?? VideoQuality.Medium;
            double multiplier = quality switch
            {
                VideoQuality.High => 4.5,
                VideoQuality.Medium => 3.0,
                VideoQuality.Low => 1.8,
                _ => 3.0
            };
            totalSize = (long)(totalSize * multiplier);
        }

        return totalSize;
    }

    /// <summary>
    /// Free space (bytes) on the drive holding the active recording's temp directory. Returns
    /// <see cref="long.MaxValue"/> on any error so the disk-space guard never stops a recording spuriously.
    /// </summary>
    public long GetTempDriveAvailableBytes()
    {
        try
        {
            string dir = string.IsNullOrEmpty(_tempDir) ? BaseTempDir : _tempDir;
            string? root = Path.GetPathRoot(Path.GetFullPath(dir));
            if (string.IsNullOrEmpty(root))
            {
                return long.MaxValue;
            }

            return new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception ex)
        {
            // Can't determine free space (e.g. a UNC/removable path where DriveInfo throws): log it and fail
            // open so a legitimate recording isn't stopped spuriously. The finalize-time write error is the
            // backstop if the drive then fills. Previously this was a Debug.WriteLine — silent in Release.
            AppLog.Warning("RecordingService.DiskSpaceCheck", ex);
            return long.MaxValue;
        }
    }

    public FFmpegDownloaderService Downloader => _downloader;

    public bool IsFinalizing
    {
        get => _isFinalizing;
        private set => this.RaiseAndSetIfChanged(ref _isFinalizing, value);
    }

    public double FinalizationProgress
    {
        get => _finalizationProgress;
        private set => this.RaiseAndSetIfChanged(ref _finalizationProgress, value);
    }

    public string BaseTempDir => Path.Combine(RecordingTempDirectory.For(_settingsService?.BaseDataDirectory ?? AppDomain.CurrentDomain.BaseDirectory), "Recordings");

    public RecordingService(FFmpegDownloaderService downloader, IAppSettingsService? settingsService = null)
    {
        _downloader = downloader;
        _settingsService = settingsService;
    }

    /// <summary>
    /// Start recording with specified target format for final output.
    /// Recording is done in MKV format internally for fast pause/resume.
    /// </summary>
    public async Task<bool> StartAsync(Rect region, string outputFile, string targetFormat = "mp4", bool includeCursor = true, PixelPoint screenOffset = default, double visualScaling = 1.0, int fps = 30, bool recordSystemAudio = false, bool recordMicrophone = false, string micDeviceId = "", double micVolume = 1.0, IntPtr windowHandle = default, IReadOnlyList<IntPtr>? windowHandles = null, MultiWindowMode multiWindowMode = MultiWindowMode.Composite, IReadOnlyList<string>? separateOutputFiles = null)
    {
        if (Interlocked.Exchange(ref _startInProgress, 1) == 1) return false;
        try
        {
        LastStartError = string.Empty;
        LastStartWarning = string.Empty;
        RequestedSystemAudioUnavailable = false;
        RequestedMicrophoneUnavailable = false;
        _lastSelectedVideoEncoderName = string.Empty;
        MuteSystemAudio = false;
        MuteMicrophone = false;
        if (State != RecordingState.Idle) return false;

        _region = region;
        _outputFile = outputFile;
        PinSourceFilePath = null;
        BuildPinAudioSidecar = false; // the pin handler opts in before StopAsync
        _targetFormat = targetFormat.ToLowerInvariant();
        _includeCursor = includeCursor;
        _screenOffset = screenOffset;
        _visualScaling = visualScaling;

        // Build the window-handle list (source of truth). Multi-list wins; otherwise fall back to the
        // single handle. _windowHandle stays set only for the single-window WGC path.
        _windowHandles.Clear();
        if (windowHandles is { Count: > 0 })
        {
            _windowHandles.AddRange(windowHandles);
        }
        else if (windowHandle != IntPtr.Zero)
        {
            _windowHandles.Add(windowHandle);
        }
        _multiWindowMode = multiWindowMode;
        _windowHandle = _windowHandles.Count == 1 ? _windowHandles[0] : IntPtr.Zero;

        // Separate-files mode: set up one output track per window. The caller supplies one output path per
        // window (parallel to windowHandles); missing entries get a numbered fallback next to outputFile.
        _tracks.Clear();
        if (_windowHandles.Count >= 2 && multiWindowMode == MultiWindowMode.Separate)
        {
            for (int i = 0; i < _windowHandles.Count; i++)
            {
                string trackOut = separateOutputFiles is not null && i < separateOutputFiles.Count
                    ? separateOutputFiles[i]
                    : BuildNumberedOutputPath(outputFile, i + 1);
                _tracks.Add(new VideoTrack { Hwnd = _windowHandles[i], OutputFile = trackOut });
            }
        }
        _fps = fps;
        _recordSystemAudio = RecordingAudioPolicy.ShouldRecordSystemAudio(recordSystemAudio, _targetFormat);
        _recordMicrophone = RecordingAudioPolicy.ShouldRecordMicrophone(recordMicrophone, _targetFormat);
        _micDeviceId = micDeviceId ?? string.Empty;
        _micVolume = micVolume;
        _segments.Clear();
        _audioSegments.Clear();
        _micSegments.Clear();

        // Everything from here opens native resources — the FFmpeg libraries if nothing has loaded them yet, the
        // audio endpoints, the capture source — and parts of it block: opening the loopback endpoint alone takes
        // ~60 ms, and a start once held the overlay's UI thread for 1.8 s. Callers await this on the UI thread,
        // so it runs on the thread pool; the result still comes back on the caller's context.
        return await Task.Run(StartSessionAsync);
        }
        finally
        {
            Interlocked.Exchange(ref _startInProgress, 0);
        }
    }

    private static RecordingStartTimings NewStartTimings(string kind) =>
        new($"n={Interlocked.Increment(ref _starts).ToString(System.Globalization.CultureInfo.InvariantCulture)} kind={kind}");

    private async Task<bool> StartSessionAsync()
    {
        var timings = NewStartTimings("start");
        if (!FFmpegRuntime.IsInitialized)
        {
            FFmpegRuntime.TryInitialize(out var initError);
            if (!FFmpegRuntime.IsInitialized)
            {
                LastStartError = initError ?? "FFmpeg native runtime not initialized.";
                return false;
            }
        }

        timings.Mark("ffmpeg");

        // Use a unique temp directory for THIS session to avoid conflicts with zombie processes
        var baseDataDir = _settingsService?.BaseDataDirectory ?? AppDomain.CurrentDomain.BaseDirectory;
        _tempDir = Path.Combine(RecordingTempDirectory.For(baseDataDir), RecordingTempDirectory.NewSessionDirectoryName());

        // Ensure temp dir is clean (it's new so it should be, but just in case)
        try
        {
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true);
        }
        catch (Exception ex)
        {
            AppLog.Warning("Recording.ClearTempDir", ex);
        }
        Directory.CreateDirectory(_tempDir);
        timings.Mark("tempDir");

        bool started = await StartSegmentAsync(timings).ConfigureAwait(false);
        if (!started)
        {
            // Nothing was recorded, so nothing in the session folder is worth keeping. Every failed start used to
            // leave one behind.
            CleanupTempDirectory();
        }

        return started;
    }

    // Opening an endpoint, ahead of other programs' work: the user has pressed record. Only that, as what follows is
    // awaited and may go on on another thread.
    private static bool TryStartAudioCaptureAhead(Func<bool> tryStart)
    {
        using var raised = Infrastructure.UiPriority.RaiseFor();
        return tryStart();
    }

    /// <summary>Opens the audio captures and the video session for one segment. Blocks on native initialization
    /// for tens to hundreds of ms, so run it off the UI thread (see <see cref="StartAsync"/>).</summary>
    private async Task<bool> StartSegmentAsync(RecordingStartTimings timings)
    {
        // Record segments in MKV format for pause/resume workflow.
        string segmentFile = Path.Combine(_tempDir, $"segment_{_segments.Count}.mkv");
        _segments.Add(segmentFile);
        bool firstSegment = _segments.Count == 1;
        string? systemWav = null;
        string? micWav = null;

        // The audio endpoints open before the video, so they are already delivering when the first frame arrives
        // (opening the loopback alone takes ~60 ms), but nothing is written until that frame: whatever they hand over
        // during the video's start-up — encoder set-up, the capture source opening, the wait for the first frame —
        // has no picture to go with. Finalize lines both tracks up at 0, so that audio used to play behind the picture
        // by the whole start-up: 2.2 s on a first recording after launch.
        _audioGate.Reset();

        // Calculate physical pixels for high-DPI
        // Keep coordinate conversion consistent with screen capture services:
        // scale logical region first, then apply physical screen offset.
        if (_recordSystemAudio)
        {
            string audioSegment = Path.Combine(_tempDir, $"segment_{_segments.Count - 1}.wav");
            if (TryStartAudioCaptureAhead(() => TryStartAudioCapture(audioSegment)))
            {
                _audioSegments.Add(audioSegment);
                systemWav = audioSegment;
            }
            else
            {
                AppLog.Warning("RecordingService.Audio", "System-audio (loopback) capture unavailable — recording video-only.");
                RequestedSystemAudioUnavailable = true;
                _recordSystemAudio = false;
            }

            timings.Mark("systemAudio");
        }

        if (_recordMicrophone)
        {
            string micSegment = Path.Combine(_tempDir, $"mic_{_segments.Count - 1}.wav");
            if (TryStartAudioCaptureAhead(() => TryStartMicCapture(micSegment)))
            {
                _micSegments.Add(micSegment);
                micWav = micSegment;
            }
            else
            {
                AppLog.Warning("RecordingService.Audio", "Microphone capture unavailable — continuing without mic.");
                RequestedMicrophoneUnavailable = true;
                _recordMicrophone = false;
            }

            timings.Mark("mic");
        }

        // A resume's WAVs go to the encoder before the video starts, so a failed start's stop ends them there too.
        if (!firstSegment)
        {
            HandSegmentToSoundEncoder(systemWav, micWav);
        }

        _lastEncoderOpenTime = null;
        var started = await StartFfmpegSegmentAsync(segmentFile, timings);
        if (started)
        {
            // The session's start-up gate has seen the first frame by now (or timed out and started anyway).
            _audioGate.Open(Stopwatch.GetTimestamp());
            if (firstSegment)
            {
                StartSoundEncoder(systemWav, micWav);
            }
        }
        else
        {
            StopAudioCapture();
            StopMicCapture();
        }

        timings.Mark("video");
        timings.Note("windows", _windowHandles.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (!string.IsNullOrEmpty(_lastSelectedVideoEncoderName))
        {
            timings.Note("encoder", _lastSelectedVideoEncoderName);
        }

        if (_lastEncoderOpenTime is { } encoderOpenTime)
        {
            timings.Note("encoderOpen", encoderOpenTime);
        }

        timings.Note("started", started ? "yes" : "no");
        LastStartTimings = timings.Finish();
        AppLog.Information("Recording.StartTimings", LastStartTimings);
        return started;
    }

    public async Task PauseAsync()
    {
        if (State != RecordingState.Recording) return;

        await StopCurrentSegmentAsync();
        State = RecordingState.Paused;
    }

    public async Task ResumeAsync()
    {
        if (State != RecordingState.Paused) return;

        // A resume reopens the audio endpoints and the capture source, just like a start.
        await Task.Run(() => StartSegmentAsync(NewStartTimings("resume")));
    }

    public async Task StopAsync()
    {
        if (State == RecordingState.Idle) return;

        if (State == RecordingState.Recording)
        {
            await StopCurrentSegmentAsync();
        }

        IsFinalizing = true;
        FinalizationProgress = 0;
        try
        {
            if (_tracks.Count > 0)
            {
                await FinalizeSeparateRecordingsAsync();
            }
            else
            {
                await FinalizeRecordingAsync();
            }
        }
        finally
        {
            // The finalize takes the encoder; this stops one it did not.
            StopSoundEncoder();
            IsFinalizing = false;
            FinalizationProgress = 100;
            State = RecordingState.Idle;
        }
    }

    private const string RecordedSoundFileName = "recorded_sound.m4a";

    // GIF has no sound to mux, and WebM's is Opus, both made from the WAV; every other format muxes the AAC.
    private bool StartsSoundEncoder() => _targetFormat is not ("gif" or "webm");

    private long RecordingSoundBitRate =>
        LibavAacTranscoder.BitRate(_settingsService?.Settings.VideoQuality ?? VideoQuality.Medium);

    // With the recording's first segment: its WAVs start the encoder that turns the sound into AAC as it records.
    // Without one, the stop encodes the sound as it always did.
    private void StartSoundEncoder(string? systemSegment, string? micSegment)
    {
        StopSoundEncoder();
        if (!StartsSoundEncoder() || (systemSegment == null && micSegment == null))
        {
            return;
        }

        try
        {
            _soundEncoder = RecordingSoundEncoder.Start(
                Path.Combine(_tempDir, RecordedSoundFileName), systemSegment, micSegment, _micVolume, RecordingSoundBitRate);
        }
        catch (Exception ex)
        {
            AppLog.Warning("Recording.SoundEncoderStart", ex);
        }
    }

    // Stops an encoder the finalize did not take, deleting what it wrote.
    private void StopSoundEncoder() => Interlocked.Exchange(ref _soundEncoder, null)?.Dispose();

    // A resumed recording's WAVs. A track whose capture did not start again has no more segments.
    private void HandSegmentToSoundEncoder(string? systemSegment, string? micSegment)
    {
        if (_soundEncoder is not { } encoder)
        {
            return;
        }

        if (systemSegment != null)
        {
            encoder.AddSegment(RecordedSoundTrack.System, systemSegment);
        }
        else
        {
            encoder.EndTrack(RecordedSoundTrack.System);
        }

        if (micSegment != null)
        {
            encoder.AddSegment(RecordedSoundTrack.Microphone, micSegment);
        }
        else
        {
            encoder.EndTrack(RecordedSoundTrack.Microphone);
        }
    }

    // The sound encoder's side of a recording, for a test: a segment's WAVs as the captures start writing them, the
    // recording's first starting the encoder, in tempDir for targetFormat; then the captures' stop, which closes them.
    internal void SegmentSoundStartedForTest(
        bool firstSegment, string tempDir, string targetFormat, double micVolume, string? systemSegment, string? micSegment)
    {
        _tempDir = tempDir;
        _targetFormat = targetFormat;
        _micVolume = micVolume;
        if (firstSegment)
        {
            StartSoundEncoder(systemSegment, micSegment);
        }
        else
        {
            HandSegmentToSoundEncoder(systemSegment, micSegment);
        }
    }

    internal void SegmentSoundStoppedForTest()
    {
        StopAudioCapture();
        StopMicCapture();
    }

    // Inserts "_N" before the extension, e.g. clip.mp4 -> clip_2.mp4 (used as a per-window fallback name).
    private static string BuildNumberedOutputPath(string outputFile, int index)
    {
        string dir = Path.GetDirectoryName(outputFile) ?? string.Empty;
        string name = Path.GetFileNameWithoutExtension(outputFile);
        string ext = Path.GetExtension(outputFile);
        return Path.Combine(dir, $"{name}_{index}{ext}");
    }

}
