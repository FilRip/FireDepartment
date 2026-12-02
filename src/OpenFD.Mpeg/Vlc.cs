namespace OpenFD.Mpeg;

/// <summary>
/// Table de codes à longueur variable : chaque code (chaîne de « 0 » et « 1 ») donne une valeur. Lecture par une table
/// indexée par les MaxBits bits suivants (longueur et valeur du code qui commence là).
/// </summary>
internal sealed class Vlc
{
    private readonly int _maxBits;
    private readonly short[] _len;
    private readonly int[] _value;

    public Vlc(IEnumerable<(string code, int value)> codes)
    {
        List<(string code, int value)> list = codes.Select(c => (c.code.Replace(" ", ""), c.value)).ToList();
        _maxBits = list.Max(c => c.code.Length);
        _len = new short[1 << _maxBits];
        _value = new int[1 << _maxBits];
        foreach ((string code, int value) in list)
        {
            int prefix = Convert.ToInt32(code, 2);
            int free = _maxBits - code.Length;
            for (int tail = 0; tail < 1 << free; tail++)
            {
                int index = (prefix << free) | tail;
                _len[index] = (short)code.Length;
                _value[index] = value;
            }
        }
    }

    /// <summary>Lit un code ; <paramref name="ok"/> faux si les bits ne forment aucun code connu.</summary>
    public int Read(BitReader br, out bool ok)
    {
        int index = br.Peek(_maxBits);
        int len = _len[index];
        ok = len > 0;
        if (!ok)
            return 0;
        br.Skip(len);
        return _value[index];
    }
}
