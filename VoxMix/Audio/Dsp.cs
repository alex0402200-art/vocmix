using NAudio.Dsp;

namespace VoxMix.Audio;

/// <summary>Equalizer 3 pita (Bass / Mid / Treble) untuk audio stereo interleaved.</summary>
public sealed class Eq3
{
    const float LoF = 200f, MidF = 1200f, HiF = 3500f;
    readonly int sr;
    readonly BiQuadFilter[] lo = new BiQuadFilter[2];
    readonly BiQuadFilter[] mi = new BiQuadFilter[2];
    readonly BiQuadFilter[] hi = new BiQuadFilter[2];
    float aL = float.NaN, aM = float.NaN, aH = float.NaN;

    public volatile float LowDb, MidDb, HighDb;

    public Eq3(int sampleRate)
    {
        sr = sampleRate;
        for (int c = 0; c < 2; c++)
        {
            lo[c] = BiQuadFilter.LowShelf(sr, LoF, 1f, 0f);
            mi[c] = BiQuadFilter.PeakingEQ(sr, MidF, 0.8f, 0f);
            hi[c] = BiQuadFilter.HighShelf(sr, HiF, 1f, 0f);
        }
    }

    public void Process(float[] b, int o, int n)
    {
        float l = LowDb, m = MidDb, h = HighDb;
        if (l != aL || m != aM || h != aH)
        {
            for (int c = 0; c < 2; c++)
            {
                lo[c] = BiQuadFilter.LowShelf(sr, LoF, 1f, l);
                mi[c] = BiQuadFilter.PeakingEQ(sr, MidF, 0.8f, m);
                hi[c] = BiQuadFilter.HighShelf(sr, HiF, 1f, h);
            }
            aL = l; aM = m; aH = h;
        }
        for (int i = 0; i < n; i++)
        {
            int c = i & 1;
            float x = b[o + i];
            x = lo[c].Transform(x);
            x = mi[c].Transform(x);
            x = hi[c].Transform(x);
            b[o + i] = x;
        }
    }
}

/// <summary>Kompresor sederhana. Amount 0..1 (0 = mati).</summary>
public sealed class Compressor
{
    public volatile float Amount;
    readonly float att, rel;
    float env;

    public Compressor(int sr)
    {
        att = MathF.Exp(-1f / (0.003f * sr));
        rel = MathF.Exp(-1f / (0.15f * sr));
    }

    public void Process(float[] b, int o, int n)
    {
        float a = Amount;
        if (a < 0.02f) { env = 0f; return; }
        float th = -12f - a * 30f;
        float ratio = 1f + a * 7f;
        float makeup = a * 9f;
        for (int i = 0; i + 1 < n; i += 2)
        {
            float pk = MathF.Max(MathF.Abs(b[o + i]), MathF.Abs(b[o + i + 1]));
            env = pk > env ? att * env + (1f - att) * pk : rel * env + (1f - rel) * pk;
            float db = 20f * MathF.Log10(env + 1e-9f);
            float gr = db > th ? (th - db) * (1f - 1f / ratio) : 0f;
            float g = MathF.Pow(10f, (gr + makeup) / 20f);
            b[o + i] *= g;
            b[o + i + 1] *= g;
        }
    }
}

/// <summary>Efek vokal: 0 = Studio, 1 = Gema (echo), 2 = Hall.</summary>
public sealed class VoiceFx
{
    public volatile int Mode;
    readonly Reverb studio, hall;
    readonly float[] dl, dr;
    readonly int dlen;
    int dp;

    public VoiceFx(int sr)
    {
        studio = new Reverb(sr, 0.80f, 0.35f);
        hall = new Reverb(sr, 0.90f, 0.25f);
        dlen = (int)(sr * 0.30f);
        dl = new float[dlen];
        dr = new float[dlen];
    }

    public void Process(float l, float r, out float wl, out float wr)
    {
        int m = Mode;
        if (m == 1)
        {
            float xl = dl[dp], xr = dr[dp];
            dl[dp] = l + xl * 0.45f;
            dr[dp] = r + xr * 0.45f;
            if (++dp >= dlen) dp = 0;
            wl = xl; wr = xr;
        }
        else
        {
            (m == 2 ? hall : studio).Process((l + r) * 0.5f, out wl, out wr);
        }
    }

    sealed class Comb
    {
        readonly float[] buf; int idx; readonly float fb, damp; float store;
        public Comb(int len, float fb, float damp) { buf = new float[Math.Max(1, len)]; this.fb = fb; this.damp = damp; }
        public float P(float x)
        {
            float o = buf[idx];
            store = o * (1f - damp) + store * damp;
            buf[idx] = x + store * fb;
            if (++idx >= buf.Length) idx = 0;
            return o;
        }
    }

    sealed class Allp
    {
        readonly float[] buf; int idx;
        public Allp(int len) { buf = new float[Math.Max(1, len)]; }
        public float P(float x)
        {
            float b = buf[idx];
            float o = -x + b;
            buf[idx] = x + b * 0.5f;
            if (++idx >= buf.Length) idx = 0;
            return o;
        }
    }

    sealed class Reverb
    {
        static readonly int[] CT = { 1116, 1188, 1277, 1356 };
        static readonly int[] AT = { 556, 441 };
        readonly Comb[] cl = new Comb[4], cr = new Comb[4];
        readonly Allp[] al = new Allp[2], ar = new Allp[2];

        public Reverb(int sr, float fb, float damp)
        {
            float k = sr / 44100f;
            for (int i = 0; i < 4; i++)
            {
                cl[i] = new Comb((int)(CT[i] * k), fb, damp);
                cr[i] = new Comb((int)((CT[i] + 23) * k), fb, damp);
            }
            for (int i = 0; i < 2; i++)
            {
                al[i] = new Allp((int)(AT[i] * k));
                ar[i] = new Allp((int)((AT[i] + 23) * k));
            }
        }

        public void Process(float x, out float l, out float r)
        {
            float inp = x * 0.015f, sl = 0f, sr2 = 0f;
            for (int i = 0; i < 4; i++) { sl += cl[i].P(inp); sr2 += cr[i].P(inp); }
            for (int i = 0; i < 2; i++) { sl = al[i].P(sl); sr2 = ar[i].P(sr2); }
            l = sl * 4f; r = sr2 * 4f;
        }
    }
}
