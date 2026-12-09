namespace OpenFD.Bik;

/// <summary>
/// DCT-III de taille N (puissance de 2) par une transformée de Fourier complexe de même taille :
/// y[m] = Scale · (x[0] / 2 + Σ_{k=1}^{N-1} x[k] · cos(π k (2m + 1) / 2N)).
/// Les sorties d'indice pair sont les N/2 premières valeurs de la transformée, celles d'indice impair les N/2 dernières
/// (dans l'ordre inverse).
/// </summary>
internal sealed class BikDct
{
    private readonly int _n;
    private readonly float[] _preRe, _preIm;   // e^{iπk/2N}
    private readonly float[] _twRe, _twIm;     // e^{2iπk/N}
    private readonly int[] _rev;
    private readonly float[] _re, _im;

    /// <summary>Facteur de toute la transformée (2/N : comme la DCT-III de FFmpeg utilisée par Bink Audio).</summary>
    public float Scale { get; set; }

    public BikDct(int n)
    {
        _n = n;
        Scale = 2f / n;
        _preRe = new float[n];
        _preIm = new float[n];
        _twRe = new float[n / 2];
        _twIm = new float[n / 2];
        for (int k = 0; k < n; k++)
        {
            double a = Math.PI * k / (2.0 * n);
            _preRe[k] = (float)Math.Cos(a);
            _preIm[k] = (float)Math.Sin(a);
        }
        for (int k = 0; k < n / 2; k++)
        {
            double a = 2 * Math.PI * k / n;
            _twRe[k] = (float)Math.Cos(a);
            _twIm[k] = (float)Math.Sin(a);
        }
        int bits = System.Numerics.BitOperations.Log2((uint)n);
        _rev = new int[n];
        for (int i = 0; i < n; i++)
        {
            int r = 0;
            for (int b = 0; b < bits; b++)
                if ((i & (1 << b)) != 0)
                    r |= 1 << (bits - 1 - b);
            _rev[i] = r;
        }
        _re = new float[n];
        _im = new float[n];
    }

    /// <summary>DCT-III de x (N valeurs) dans y (N valeurs).</summary>
    public void Inverse(float[] x, float[] y)
    {
        int n = _n;
        float[] re = _re, im = _im;
        for (int k = 0; k < n; k++)
        {
            float v = k == 0 ? x[0] * 0.5f : x[k];
            int r = _rev[k];
            re[r] = v * _preRe[k];
            im[r] = v * _preIm[k];
        }
        // transformée de Fourier inverse (exposant positif), sans normalisation
        for (int size = 2; size <= n; size <<= 1)
        {
            int half = size >> 1, step = n / size;
            for (int start = 0; start < n; start += size)
                for (int j = 0; j < half; j++)
                {
                    float wr = _twRe[j * step], wi = _twIm[j * step];
                    int a = start + j, b = a + half;
                    float tr = re[b] * wr - im[b] * wi;
                    float ti = re[b] * wi + im[b] * wr;
                    re[b] = re[a] - tr;
                    im[b] = im[a] - ti;
                    re[a] += tr;
                    im[a] += ti;
                }
        }
        float s = Scale;
        int h = n / 2;
        for (int i = 0; i < h; i++)
        {
            y[2 * i] = re[i] * s;
            y[2 * (n - 1 - (i + h)) + 1] = re[i + h] * s;
        }
    }
}
