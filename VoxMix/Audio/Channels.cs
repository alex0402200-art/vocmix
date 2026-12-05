using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace VoxMix.Audio;

public static class Fmt
{
    public const int Rate = 48000;
    public static WaveFormat Mix => WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2);
}

public sealed class PeakMeter
{
    float peak;
    public void Track(float v) { if (v > peak) peak = v; }
    public float Take() { float p = peak; peak = 0f; return p; }
}

public static class Conv
{
    /// <summary>Ubah sumber apa pun menjadi stereo float 48 kHz.</summary>
    public static ISampleProvider ToStereo(ISampleProvider s)
    {
        if (s.WaveFormat.Channels == 1)
        {
            s = new MonoToStereoSampleProvider(s);
        }
        else if (s.WaveFormat.Channels > 2)
        {
            var m = new MultiplexingSampleProvider(new[] { s }, 2);
            m.ConnectInputToOutput(0, 0);
            m.ConnectInputToOutput(1, 1);
            s = m;
        }
        if (s.WaveFormat.SampleRate != Fmt.Rate)
            s = new WdlResamplingSampleProvider(s, Fmt.Rate);
        return s;
    }
}

/// <summary>Menangkap audio dari mic atau loopback ke buffer kecil.</summary>
public sealed class CaptureSource : IDisposable
{
    readonly IWaveIn cap;
    readonly BufferedWaveProvider buf;
    bool disposed;
    public ISampleProvider Chain { get; }
    public event Action<string> Error;

    public CaptureSource(IWaveIn capture)
    {
        cap = capture;
        var f = cap.WaveFormat;
        if (f.BitsPerSample != 32)
            throw new NotSupportedException("Format audio perangkat belum didukung (butuh 32-bit float).");
        var std = WaveFormat.CreateIeeeFloatWaveFormat(f.SampleRate, f.Channels);
        buf = new BufferedWaveProvider(std)
        {
            BufferDuration = TimeSpan.FromMilliseconds(150),
            DiscardOnBufferOverflow = true,
            ReadFully = true
        };
        Chain = Conv.ToStereo(new WaveToSampleProvider(buf));
        cap.DataAvailable += (s, e) => buf.AddSamples(e.Buffer, 0, e.BytesRecorded);
        cap.RecordingStopped += (s, e) =>
        {
            if (e.Exception != null && !disposed) Error?.Invoke(e.Exception.Message);
        };
        cap.StartRecording();
    }

    public void Dispose()
    {
        disposed = true;
        try { cap.StopRecording(); } catch { }
        try { cap.Dispose(); } catch { }
    }
}

/// <summary>Jalur musik: file lokal atau audio YouTube (loopback), dengan EQ dan volume.</summary>
public sealed class MusicChannel : ISampleProvider
{
    public WaveFormat WaveFormat { get; } = Fmt.Mix;
    public readonly Eq3 Eq = new(Fmt.Rate);
    public readonly PeakMeter Meter = new();
    public volatile float Volume = 0.6f;
    public volatile bool Mute;
    public volatile int Source;          // 0 = file, 1 = loopback
    public volatile bool Ended;

    readonly object sync = new();
    AudioFileReader reader;
    ISampleProvider chain;
    volatile bool playing;
    volatile ISampleProvider loop;
    float cur;

    public bool Playing => playing;
    public string FileName { get; private set; } = "";
    public bool HasFile => chain != null;

    public string TimeText
    {
        get
        {
            lock (sync)
            {
                if (reader == null) return "--:-- / --:--";
                return reader.CurrentTime.ToString(@"m\:ss") + " / " + reader.TotalTime.ToString(@"m\:ss");
            }
        }
    }

    public void Open(string path)
    {
        lock (sync)
        {
            playing = false;
            reader?.Dispose();
            reader = new AudioFileReader(path);
            chain = Conv.ToStereo(reader);
            FileName = System.IO.Path.GetFileName(path);
            Ended = false;
        }
    }

    void Rewind()
    {
        reader.Position = 0;
        chain = Conv.ToStereo(reader);
        Ended = false;
    }

    public void Play()
    {
        lock (sync)
        {
            if (reader == null) return;
            if (Ended) Rewind();
            playing = true;
        }
    }

    public void Pause() => playing = false;

    public void StopFile()
    {
        lock (sync)
        {
            playing = false;
            if (reader != null) Rewind();
        }
    }

    public void SetLoop(ISampleProvider p) => loop = p;

    public void Close()
    {
        lock (sync) { playing = false; reader?.Dispose(); reader = null; chain = null; }
    }

    public int Read(float[] b, int o, int n)
    {
        Array.Clear(b, o, n);
        if (Source == 1)
        {
            var lc = loop;
            if (lc != null) lc.Read(b, o, n);
        }
        else
        {
            lock (sync)
            {
                if (playing && chain != null)
                {
                    int got = chain.Read(b, o, n);
                    if (got < n) { playing = false; Ended = true; }
                }
            }
        }

        Eq.Process(b, o, n);
        float t = Mute ? 0f : Volume * Volume * 1.2f;
        float pk = 0f;
        for (int i = 0; i + 1 < n; i += 2)
        {
            cur += (t - cur) * 0.002f;
            float l = b[o + i] * cur, r = b[o + i + 1] * cur;
            b[o + i] = l; b[o + i + 1] = r;
            pk = MathF.Max(pk, MathF.Max(MathF.Abs(l), MathF.Abs(r)));
        }
        Meter.Track(pk);
        return n;
    }
}

/// <summary>Jalur vokal: mic -> EQ -> kompresor -> volume, plus efek (Studio/Gema/Hall).</summary>
public sealed class VoiceChannel : ISampleProvider
{
    public WaveFormat WaveFormat { get; } = Fmt.Mix;
    public readonly Eq3 Eq = new(Fmt.Rate);
    public readonly Compressor Comp = new(Fmt.Rate);
    public readonly VoiceFx Fx = new(Fmt.Rate);
    public readonly PeakMeter MicMeter = new();
    public readonly PeakMeter FxMeter = new();
    public volatile float MicVol = 0.75f, FxVol = 0.5f;
    public volatile bool MicMute, FxMute;
    public volatile bool Mono = true;

    volatile ISampleProvider mic;
    float curMic, curFx;

    public void SetSource(ISampleProvider s) => mic = s;

    public int Read(float[] b, int o, int n)
    {
        Array.Clear(b, o, n);
        var src = mic;
        if (src == null) return n;
        src.Read(b, o, n);

        if (Mono)
        {
            for (int i = 0; i + 1 < n; i += 2)
            {
                float s = b[o + i] + b[o + i + 1];
                b[o + i] = s; b[o + i + 1] = s;
            }
        }

        Eq.Process(b, o, n);
        Comp.Process(b, o, n);

        float tm = MicMute ? 0f : MicVol * MicVol * 1.5f;
        float tf = FxMute ? 0f : FxVol * FxVol * 2f;
        float pm = 0f, pf = 0f;
        for (int i = 0; i + 1 < n; i += 2)
        {
            curMic += (tm - curMic) * 0.002f;
            curFx += (tf - curFx) * 0.002f;
            float dl = b[o + i] * curMic, dr = b[o + i + 1] * curMic;
            Fx.Process(dl, dr, out float wl, out float wr);
            wl *= curFx; wr *= curFx;
            b[o + i] = dl + wl;
            b[o + i + 1] = dr + wr;
            pm = MathF.Max(pm, MathF.Max(MathF.Abs(dl), MathF.Abs(dr)));
            pf = MathF.Max(pf, MathF.Max(MathF.Abs(wl), MathF.Abs(wr)));
        }
        MicMeter.Track(pm);
        FxMeter.Track(pf);
        return n;
    }
}

/// <summary>Pembatas lembut di keluaran akhir supaya tidak pecah.</summary>
public sealed class SoftClip : ISampleProvider
{
    readonly ISampleProvider src;
    public volatile bool ClipFlag;
    public WaveFormat WaveFormat => src.WaveFormat;
    public SoftClip(ISampleProvider s) { src = s; }

    public int Read(float[] b, int o, int n)
    {
        int got = src.Read(b, o, n);
        for (int i = 0; i < got; i++)
        {
            float x = b[o + i];
            float a = MathF.Abs(x);
            if (a > 1f) ClipFlag = true;
            if (a > 0.9f)
            {
                float y = 0.9f + 0.1f * MathF.Tanh((a - 0.9f) / 0.1f);
                b[o + i] = x < 0 ? -y : y;
            }
        }
        return got;
    }
}
