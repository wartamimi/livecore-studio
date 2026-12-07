namespace LiveCore.Core;

/// <summary>Per-input audio processing settings (saved in projects).</summary>
public sealed class AudioFx
{
    public double DelayMs { get; set; }
    public bool GateOn { get; set; }
    public double GateDb { get; set; } = -50;
    public double LowDb { get; set; }
    public double MidDb { get; set; }
    public double HighDb { get; set; }
    public bool CompOn { get; set; }
    public double CompThresholdDb { get; set; } = -18;
    public double CompRatio { get; set; } = 3;
    public double CompMakeupDb { get; set; }
    /// <summary>Audible only while this input's video is on Program.</summary>
    public bool FollowVideo { get; set; }
}

/// <summary>Second-order IIR filter (RBJ cookbook), stereo, transposed direct form II.</summary>
public sealed class Biquad
{
    double _b0 = 1, _b1, _b2, _a1, _a2;
    readonly double[] _z1 = new double[2], _z2 = new double[2];

    public float Process(float x, int ch)
    {
        var y = _b0 * x + _z1[ch];
        _z1[ch] = _b1 * x - _a1 * y + _z2[ch];
        _z2[ch] = _b2 * x - _a2 * y;
        return (float)y;
    }

    void Set(double b0, double b1, double b2, double a0, double a1, double a2) =>
        (_b0, _b1, _b2, _a1, _a2) = (b0 / a0, b1 / a0, b2 / a0, a1 / a0, a2 / a0);

    public Biquad Peak(double f, double q, double db)
    {
        double a = Math.Pow(10, db / 40), w = 2 * Math.PI * f / AudioSource.Rate, al = Math.Sin(w) / (2 * q), c = Math.Cos(w);
        Set(1 + al * a, -2 * c, 1 - al * a, 1 + al / a, -2 * c, 1 - al / a);
        return this;
    }

    public Biquad Shelf(double f, double db, bool high)
    {
        double a = Math.Pow(10, db / 40), w = 2 * Math.PI * f / AudioSource.Rate, c = Math.Cos(w), al = Math.Sin(w) / Math.Sqrt(2), s = 2 * Math.Sqrt(a) * al;
        var k = high ? 1 : -1;
        Set(a * ((a + 1) + k * (a - 1) * c + s), -2 * k * a * ((a - 1) + k * (a + 1) * c), a * ((a + 1) + k * (a - 1) * c - s),
            (a + 1) - k * (a - 1) * c + s, 2 * k * ((a - 1) - k * (a + 1) * c), (a + 1) - k * (a - 1) * c - s);
        return this;
    }

    public Biquad HighPass(double f, double q)
    {
        double w = 2 * Math.PI * f / AudioSource.Rate, al = Math.Sin(w) / (2 * q), c = Math.Cos(w);
        Set((1 + c) / 2, -(1 + c), (1 + c) / 2, 1 + al, -2 * c, 1 - al);
        return this;
    }
}

/// <summary>Runs delay → gate → 3-band EQ → compressor on interleaved stereo float samples.</summary>
public sealed class FxChain(AudioFx fx)
{
    const int Ch = AudioSource.Channels;
    static double Coef(double ms) => Math.Exp(-1.0 / (AudioSource.Rate * ms / 1000));
    static readonly double Fast = Coef(1), Open = Coef(5), Close = Coef(80), GateRelease = Coef(100), CompAttack = Coef(10), CompRelease = Coef(150);

    readonly float[] _delay = new float[AudioSource.Rate * Ch]; // up to 1 s
    readonly Biquad _low = new(), _mid = new(), _high = new();
    int _delayPos;
    double _gateEnv, _gateGain = 1, _compEnvDb = -120;

    public AudioFx Settings { get; } = fx;

    public void Process(Span<float> buf)
    {
        var fx = Settings;
        var delay = (int)Math.Clamp(fx.DelayMs * AudioSource.Rate / 1000, 0, AudioSource.Rate - 1) * Ch;
        var eq = fx.LowDb != 0 || fx.MidDb != 0 || fx.HighDb != 0;
        if (eq) { _low.Shelf(120, fx.LowDb, false); _mid.Peak(1000, 0.9, fx.MidDb); _high.Shelf(8000, fx.HighDb, true); }
        double gateLin = Math.Pow(10, fx.GateDb / 20), makeup = fx.CompMakeupDb, ratio = Math.Max(1, fx.CompRatio);

        for (var i = 0; i < buf.Length; i += Ch)
        {
            double peak = 0;
            for (var c = 0; c < Ch; c++)
            {
                var x = buf[i + c];
                if (delay > 0)
                {
                    _delay[_delayPos + c] = x;
                    x = _delay[(_delayPos + c - delay + _delay.Length) % _delay.Length];
                }
                if (eq) x = _high.Process(_mid.Process(_low.Process(x, c), c), c);
                buf[i + c] = x;
                peak = Math.Max(peak, Math.Abs(x));
            }
            _delayPos = (_delayPos + Ch) % _delay.Length;

            var gain = 1.0;
            if (fx.GateOn)
            {
                _gateEnv = peak > _gateEnv ? peak + Fast * (_gateEnv - peak) : peak + GateRelease * (_gateEnv - peak);
                var target = _gateEnv >= gateLin ? 1 : 0;
                _gateGain = target + (target > _gateGain ? Open : Close) * (_gateGain - target);
                gain *= _gateGain;
            }
            if (fx.CompOn)
            {
                var db = 20 * Math.Log10(Math.Max(peak, 1e-6));
                _compEnvDb = db + (db > _compEnvDb ? CompAttack : CompRelease) * (_compEnvDb - db);
                var over = Math.Max(0, _compEnvDb - fx.CompThresholdDb);
                gain *= Math.Pow(10, (makeup - over * (1 - 1 / ratio)) / 20);
            }
            if (gain != 1) for (var c = 0; c < Ch; c++) buf[i + c] = (float)(buf[i + c] * gain);
        }
    }
}

/// <summary>Peak limiter with instant attack and 50 ms release; keeps the master under the ceiling.</summary>
public sealed class Limiter(double ceilingDb = -1)
{
    static readonly double Release = Math.Exp(-1.0 / (AudioSource.Rate * 0.05));
    readonly float _ceiling = (float)Math.Pow(10, ceilingDb / 20);
    double _gain = 1;

    public void Process(Span<float> buf)
    {
        for (var i = 0; i < buf.Length; i += 2)
        {
            var peak = Math.Max(Math.Abs(buf[i]), Math.Abs(buf[i + 1]));
            _gain = 1 + Release * (_gain - 1);
            if (peak * _gain > _ceiling) _gain = _ceiling / peak;
            buf[i] = (float)(buf[i] * _gain);
            buf[i + 1] = (float)(buf[i + 1] * _gain);
        }
    }
}

/// <summary>ITU-R BS.1770 loudness: momentary (400 ms) and short-term (3 s) LUFS of the master.</summary>
public sealed class LoudnessMeter
{
    const int BlockSamples = AudioSource.Rate / 10; // 100 ms per channel
    readonly Biquad _shelf = new Biquad().Shelf(1681.97, 4.0, true), _hp = new Biquad().HighPass(38.13, 0.5);
    readonly Queue<double> _blocks = new();
    double _sum;
    int _count;

    public double Momentary { get; private set; } = double.NegativeInfinity;
    public double ShortTerm { get; private set; } = double.NegativeInfinity;

    public void Process(ReadOnlySpan<float> buf)
    {
        for (var i = 0; i < buf.Length; i += 2)
        {
            for (var c = 0; c < 2; c++)
            {
                double k = _hp.Process(_shelf.Process(buf[i + c], c), c);
                _sum += k * k;
            }
            if (++_count < BlockSamples) continue;
            _blocks.Enqueue(_sum / BlockSamples);
            if (_blocks.Count > 30) _blocks.Dequeue();
            (_sum, _count) = (0, 0);
            Momentary = Lufs(_blocks.Skip(Math.Max(0, _blocks.Count - 4)));
            ShortTerm = Lufs(_blocks);
        }
    }

    static double Lufs(IEnumerable<double> blocks) => -0.691 + 10 * Math.Log10(Math.Max(blocks.Average(), 1e-12));
}
