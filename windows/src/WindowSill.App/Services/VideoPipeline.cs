using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Dispatching;
using Windows.Media.Core;
using Windows.Media.MediaProperties;
using Windows.Media.Playback;
using WindowSill.Core.Video;
using WindowSill.Core.Wire;

namespace WindowSill.App.Services;

/// <summary>
/// The stream's picture: HEVC access units from the session, as Annex B samples into a live
/// MediaStreamSource that Media Foundation's hardware decoder plays with real-time playback (no
/// buffering, no clock wait). Latency beats quality: when samples pile up (the decoder or the UI
/// fell behind), everything waiting is dropped up to the next keyframe, and the Mac is asked for one
/// (kind 44) rather than playing late frames.
///
/// A new picture size (a new SPS) builds a new source, since a MediaStreamSource's encoding
/// properties are fixed. Thread-safe: frames arrive on the session's read thread, samples are taken
/// on Media Foundation's.
/// </summary>
public sealed class VideoPipeline : IDisposable
{
    const int MaxQueued = 3;

    readonly DispatcherQueue ui;
    readonly object gate = new();
    readonly Queue<(byte[] Data, bool Key, double Timestamp)> queue = new();
    MediaStreamSource? source;
    MediaStreamSourceSampleRequest? waitingRequest;
    MediaStreamSourceSampleRequestDeferral? waitingDeferral;
    ParameterSets? parameterSets;
    double? firstTimestamp;
    TimeSpan lastSampleTime = TimeSpan.Zero;
    bool waitForKeyframe = true;

    public MediaPlayer Player { get; }
    /// <summary>The picture's size in pixels, from the SPS; zero until the first parameter sets.</summary>
    public (int Width, int Height) VideoSize { get; private set; }

    /// <summary>The picture needs a keyframe (dropped frames, a new source): the session sends kind 44.</summary>
    public event Action? KeyframeNeeded;
    /// <summary>The size changed (UI thread).</summary>
    public event Action? SizeChanged;
    /// <summary>The decoder failed: usually no HEVC decoder on this PC (UI thread).</summary>
    public event Action<string>? Failed;
    /// <summary>A frame was handed to the decoder: the cover over the picture can go (UI thread, at most once per source).</summary>
    public event Action? FirstFrame;

    public VideoPipeline(DispatcherQueue ui)
    {
        this.ui = ui;
        Player = new MediaPlayer
        {
            RealTimePlayback = true,
            IsMuted = true,
            AutoPlay = true,
            AudioCategory = MediaPlayerAudioCategory.Media,
        };
        Player.MediaFailed += (_, e) => ui.TryEnqueue(() => Failed?.Invoke(e.ErrorMessage is { Length: > 0 } m ? m : e.Error.ToString()));
    }

    public void OnParameterSets(ParameterSets ps)
    {
        var sps = ps.Sets.FirstOrDefault(s => Hevc.NalType(s) == 33);
        var size = sps is null ? null : Hevc.SpsSize(sps);
        bool rebuild;
        lock (gate)
        {
            rebuild = source is null || size is { } s && s != VideoSize;
            parameterSets = ps;
            if (size is { } sz) VideoSize = sz;
            if (rebuild) { queue.Clear(); waitForKeyframe = true; }
        }
        if (rebuild && VideoSize.Width > 0) ui.TryEnqueue(BuildSource);
    }

    void BuildSource()
    {
        var (w, h) = VideoSize;
        var props = VideoEncodingProperties.CreateHevc();
        props.Width = (uint)w;
        props.Height = (uint)h;
        var mss = new MediaStreamSource(new VideoStreamDescriptor(props))
        {
            IsLive = true,
            BufferTime = TimeSpan.Zero,
            CanSeek = false,
        };
        mss.Starting += (_, e) => e.Request.SetActualStartPosition(TimeSpan.Zero);
        mss.SampleRequested += OnSampleRequested;
        mss.Closed += (s, _) =>
        {
            lock (gate)
            {
                if (source == s) { waitingDeferral?.Complete(); waitingDeferral = null; waitingRequest = null; }
            }
        };
        lock (gate)
        {
            waitingDeferral?.Complete();
            waitingDeferral = null;
            waitingRequest = null;
            source = mss;
            firstTimestamp = null;
            lastSampleTime = TimeSpan.Zero;
            firstFrameSent = false;
        }
        Player.Source = MediaSource.CreateFromMediaStreamSource(mss);
        Player.Play();
        SizeChanged?.Invoke();
        KeyframeNeeded?.Invoke();
    }

    bool firstFrameSent;

    public void OnFrame(byte[] accessUnit, bool keyframe, double timestamp)
    {
        lock (gate)
        {
            if (source is null || parameterSets is null) return;
            if (waitForKeyframe && !keyframe) return;
            waitForKeyframe = false;
            if (queue.Count >= MaxQueued)
            {
                // Behind: drop what waits and play from the next keyframe.
                queue.Clear();
                if (!keyframe)
                {
                    waitForKeyframe = true;
                    ui.TryEnqueue(() => KeyframeNeeded?.Invoke());
                    return;
                }
            }
            queue.Enqueue((accessUnit, keyframe, timestamp));
            if (waitingRequest is not null) Serve();
        }
    }

    void OnSampleRequested(MediaStreamSource sender, MediaStreamSourceSampleRequestedEventArgs args)
    {
        lock (gate)
        {
            if (sender != source) return;
            // Always deferred: a request answered without a sample would end the stream.
            waitingRequest = args.Request;
            waitingDeferral = args.Request.GetDeferral();
            if (queue.Count > 0) Serve();
        }
    }

    /// <summary>Hands the oldest frame to the waiting request. Under <see cref="gate"/>.</summary>
    void Serve()
    {
        var request = waitingRequest!;
        byte[]? annexB = null;
        bool key = false;
        double timestamp = 0;
        while (annexB is null && queue.Count > 0)
        {
            (var data, key, timestamp) = queue.Dequeue();
            annexB = Hevc.ToAnnexB(data, parameterSets!.NalUnitHeaderLength, key ? parameterSets.Sets : null);
        }
        if (annexB is null) return;   // only malformed frames: the request keeps waiting
        firstTimestamp ??= timestamp;
        var time = TimeSpan.FromSeconds(Math.Max(0, timestamp - firstTimestamp.Value));
        // Timestamps must rise; the host clock can step.
        if (time <= lastSampleTime && lastSampleTime != TimeSpan.Zero) time = lastSampleTime + TimeSpan.FromMilliseconds(1);
        lastSampleTime = time;
        var sample = MediaStreamSample.CreateFromBuffer(annexB.AsBuffer(), time);
        sample.KeyFrame = key;
        sample.Duration = TimeSpan.FromMilliseconds(16);
        request.Sample = sample;
        waitingRequest = null;
        waitingDeferral?.Complete();
        waitingDeferral = null;
        if (!firstFrameSent)
        {
            firstFrameSent = true;
            ui.TryEnqueue(() => FirstFrame?.Invoke());
        }
    }

    /// <summary>Nothing to show (a Mac switched to another user): the picture clears until the next keyframe.</summary>
    public void Blank()
    {
        lock (gate) { queue.Clear(); waitForKeyframe = true; }
    }

    /// <summary>Whether this PC has an HEVC decoder (HEVC Video Extensions, or a GPU vendor's).</summary>
    public static async Task<bool> HasHevcDecoderAsync()
    {
        try
        {
            var codecs = await new CodecQuery().FindAllAsync(CodecKind.Video, CodecCategory.Decoder, CodecSubtypes.VideoFormatHevc);
            return codecs.Count > 0;
        }
        catch (Exception) { return true; }   // cannot tell: try and let a failure say so
    }

    public void Dispose()
    {
        lock (gate)
        {
            waitingDeferral?.Complete();
            waitingDeferral = null;
            source = null;
        }
        Player.Source = null;
        Player.Dispose();
    }
}
