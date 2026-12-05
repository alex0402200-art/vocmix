using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace VoxMix.Audio;

public sealed class AudioEngine : IDisposable
{
    public readonly MusicChannel Music = new();
    public readonly VoiceChannel Voice = new();

    WasapiOut output;
    CaptureSource micSrc, loopSrc;
    SoftClip clip;
    bool disposed;

    public bool Running => output != null;
    public bool TakeClip() { if (clip == null) return false; bool c = clip.ClipFlag; clip.ClipFlag = false; return c; }
    public event Action<string> Error;

    public void Start(MMDevice micDev, MMDevice outDev)
    {
        Stop();
        try
        {
            if (Music.Source == 1)
            {
                var def = new MMDeviceEnumerator().GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                if (def.ID == outDev.ID)
                    throw new InvalidOperationException(
                        "Mode Audio YouTube (loopback): output aplikasi harus BEDA dari output default Windows, " +
                        "kalau sama akan berdengung. Ubah salah satunya.");
                loopSrc = new CaptureSource(new WasapiLoopbackCapture(def));
                loopSrc.Error += m => Error?.Invoke(m);
                Music.SetLoop(loopSrc.Chain);
            }

            micSrc = new CaptureSource(new WasapiCapture(micDev, true, 20));
            micSrc.Error += m => Error?.Invoke(m);
            Voice.SetSource(micSrc.Chain);

            var mix = new MixingSampleProvider(Fmt.Mix) { ReadFully = true };
            mix.AddMixerInput(Music);
            mix.AddMixerInput(Voice);
            clip = new SoftClip(mix);

            output = new WasapiOut(outDev, AudioClientShareMode.Shared, true, 50);
            output.Init(new SampleToWaveProvider(clip));
            output.Play();
        }
        catch
        {
            Stop();
            throw;
        }
    }

    public void Stop()
    {
        try { output?.Stop(); } catch { }
        try { output?.Dispose(); } catch { }
        output = null;
        Voice.SetSource(null);
        Music.SetLoop(null);
        micSrc?.Dispose(); micSrc = null;
        loopSrc?.Dispose(); loopSrc = null;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Stop();
        Music.Close();
    }
}
