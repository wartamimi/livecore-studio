namespace LiveCore.Core;

/// <summary>Chroma key settings: key colour and how wide/soft the cut is (saved with the layer).</summary>
public sealed class ChromaKey
{
    public string Color { get; set; } = "#00B140";
    /// <summary>0..1: chroma distance that is fully transparent.</summary>
    public double Similarity { get; set; } = 0.18;
    /// <summary>0..1: width of the soft edge above <see cref="Similarity"/>.</summary>
    public double Smoothness { get; set; } = 0.08;
    /// <summary>0..1: how much key-colour spill is removed from the edges.</summary>
    public double Spill { get; set; } = 0.5;

    /// <summary>Writes <paramref name="src"/> (opaque BGRA) into <paramref name="dst"/> with alpha from the key.</summary>
    public void Apply(byte[] src, byte[] dst)
    {
        var (kb, kr) = Chroma(Convert.ToInt32(Color[5..7], 16), Convert.ToInt32(Color[3..5], 16), Convert.ToInt32(Color[1..3], 16));
        double sim = Similarity * 128, soft = Math.Max(Smoothness * 128, 0.5), spill = Spill;
        var greenKey = Convert.ToInt32(Color[3..5], 16) >= Convert.ToInt32(Color[5..7], 16);
        Parallel.For(0, 8, stripe =>
        {
            int pixels = src.Length / 4, per = pixels / 8, end = stripe == 7 ? pixels : (stripe + 1) * per;
            for (var p = stripe * per; p < end; p++)
            {
                var i = p * 4;
                int b = src[i], g = src[i + 1], r = src[i + 2];
                var (cb, cr) = Chroma(b, g, r);
                var d = Math.Sqrt((cb - kb) * (cb - kb) + (cr - kr) * (cr - kr));
                var a = Math.Clamp((d - sim) / soft, 0, 1);
                if (a < 1 && spill > 0)
                {
                    if (greenKey) g = (int)(g - (g - Math.Min(g, Math.Max(r, b))) * spill);
                    else b = (int)(b - (b - Math.Min(b, Math.Max(r, g))) * spill);
                }
                dst[i] = (byte)b; dst[i + 1] = (byte)g; dst[i + 2] = (byte)r; dst[i + 3] = (byte)(a * 255);
            }
        });
    }

    static (double Cb, double Cr) Chroma(int b, int g, int r) =>
        (-0.1146 * r - 0.3854 * g + 0.5 * b, 0.5 * r - 0.4542 * g - 0.0458 * b);
}
