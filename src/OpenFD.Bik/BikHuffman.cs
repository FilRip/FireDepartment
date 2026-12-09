namespace OpenFD.Bik;

/// <summary>
/// Les 16 arbres de Huffman fixes du codec Bink (16 symboles de 4 bits chacun), décodés par une table : les bits à venir
/// (lus poids faible d'abord) donnent directement le symbole et la longueur de son code.
/// </summary>
internal static class BikHuffman
{
    private static readonly int[][] Tables = Build();
    private static readonly int[] MaxBits = Enumerable.Range(0, 16).Select(t => (int)BikTables.TreeLens[t * 16 + 15]).ToArray();

    private static int[][] Build()
    {
        int[][] tables = new int[16][];
        for (int t = 0; t < 16; t++)
        {
            int max = BikTables.TreeLens[t * 16 + 15];
            int[] table = new int[1 << max];
            for (int s = 0; s < 16; s++)
            {
                int len = BikTables.TreeLens[t * 16 + s];
                int code = BikTables.TreeBits[t * 16 + s];
                // le code occupe les « len » premiers bits lus (poids faibles de l'index) ; les suivants sont libres
                for (int hi = 0; hi < 1 << (max - len); hi++)
                    table[code | (hi << len)] = (s << 8) | len;
            }
            tables[t] = table;
        }
        return tables;
    }

    /// <summary>Un symbole (0 à 15) de l'arbre <paramref name="tree"/>.</summary>
    public static int Decode(BikBits gb, int tree)
    {
        int e = Tables[tree][gb.Peek(MaxBits[tree])];
        gb.Skip(e & 0xFF);
        return e >> 8;
    }
}
