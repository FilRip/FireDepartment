using System.Numerics;
using OpenFD.Formats;

namespace OpenFD.Game;

/// <summary>
/// Triangles exactement superposés dans un même modèle (panneau du cinéma de London : l'affiche posée sur sa plaque, et
/// les deux faces d'une même plaque). Le jeu les dessine sans écarter les faces vues de dos ; à la même profondeur, la carte
/// graphique ne sait pas lequel est devant et en montre des morceaux qui changent avec la caméra (« z-fighting »).
/// Correction au chargement : un triangle tourné dans l'autre sens que celui qu'il recouvre (recto / verso) est écarté de
/// Offset de son côté ; un calque posé dans le même sens (le dernier du modèle, celui que le jeu dessinait par-dessus) est
/// écarté de Offset vers l'avant. Les sommets partagés avec d'autres triangles ne bougent pas : le triangle écarté reçoit
/// ses propres sommets.
/// </summary>
public static class CoplanarFix
{
    /// <summary>Écart donné à un triangle superposé (cm) : invisible, mais assez pour la profondeur de la carte graphique.</summary>
    public const float Offset = 1f;

    /// <summary>Écart en dessous duquel deux triangles parallèles sont dits superposés (cm).</summary>
    private const float Coplanar = 0.05f;

    /// <summary>Au-delà, un plan a trop de triangles pour les comparer deux à deux (grand sol plat) : laissé tel quel.</summary>
    private const int MaxPerPlane = 1500;

    /// <summary>Écarte les triangles superposés de <paramref name="m"/>. Rend le nombre de triangles écartés.</summary>
    public static int Separate(Mesh m)
    {
        int tris = m.Indices.Length / 3;
        if (tris < 2 || m.Positions.Length < m.VertexCount * 3)
            return 0;
        Vector3[] n = new Vector3[tris], c = new Vector3[tris];
        float[] d = new float[tris];
        bool[] ok = new bool[tris];
        Dictionary<(int, int, int, int), List<int>> planes = new Dictionary<(int, int, int, int), List<int>>();
        for (int t = 0; t < tris; t++)
        {
            Vector3 p0 = Pos(m, m.Indices[t * 3]), p1 = Pos(m, m.Indices[t * 3 + 1]), p2 = Pos(m, m.Indices[t * 3 + 2]);
            Vector3 cr = Vector3.Cross(p1 - p0, p2 - p0);
            if (cr.LengthSquared() < 1e-6f)
                continue;
            ok[t] = true;
            n[t] = Vector3.Normalize(cr);
            d[t] = Vector3.Dot(n[t], p0);
            c[t] = (p0 + p1 + p2) / 3;
            // même plan quel que soit le sens : normale ramenée d'un seul côté
            (Vector3 cn, float cd) = Canonical(n[t], d[t]);
            (int, int, int, int) key = ((int)MathF.Round(cn.X * 100), (int)MathF.Round(cn.Y * 100), (int)MathF.Round(cn.Z * 100), (int)MathF.Floor(cd));
            if (!planes.TryGetValue(key, out List<int>? l))
                planes[key] = l = new List<int>();
            l.Add(t);
        }
        // pour chaque triangle : l'écart à lui donner (le long de sa normale), 0 si aucun ; un calque est écarté d'autant
        // de fois Offset qu'il a de triangles dessous (trois couches : 0, 1, 2 cm)
        float[] push = new float[tris];
        int[] below = new int[tris];
        bool[] verso = new bool[tris];
        // petit modèle (objet posé) : tous les triangles comparés deux à deux ; grand : par plan (arrondi), le voisin compris
        List<(List<int> list, List<int> others)> sets = new List<(List<int> list, List<int> others)>();
        if (tris <= MaxPerPlane * 2)
        {
            List<int> all = Enumerable.Range(0, tris).Where(t => ok[t]).ToList();
            sets.Add((all, all));
        }
        else
            foreach (((int a, int b, int e, int f) key, List<int> list) in planes)
            {
                // le plan voisin (arrondi de la distance) peut porter le même plan à 1 cm près
                List<int> others = planes.TryGetValue((key.a, key.b, key.e, key.f + 1), out List<int>? next) ? list.Concat(next).ToList() : list;
                if (others.Count <= MaxPerPlane)
                    sets.Add((list, others));
            }
        foreach ((List<int> list, List<int> others) in sets)
        {
            HashSet<int> inList = list.ToHashSet();
            foreach (int i in list)
                foreach (int j in others)
                {
                    if (j <= i && inList.Contains(j))
                        continue;
                    float dot = Vector3.Dot(n[i], n[j]);
                    if (MathF.Abs(dot) < 0.999f || MathF.Abs(Vector3.Dot(n[i], c[j]) - d[i]) > Coplanar || !Overlap(m, i, j, c))
                        continue;
                    if (dot < 0)
                    {
                        // recto / verso : chaque face de son côté
                        verso[i] = true;
                        verso[j] = true;
                    }
                    else
                        below[Math.Max(i, j)]++;   // calque : le dernier dessiné passe devant
                }
        }
        for (int t = 0; t < tris; t++)
            push[t] = Offset * (below[t] + (verso[t] ? 1 : 0));
        int moved = 0;
        List<float> pos = new List<float>(m.Positions), nrm = new List<float>(m.Normals);
        List<float>?[] uv = m.Uv.Select(u => u != null ? new List<float>(u) : null).ToArray();
        List<byte>? col = m.Colors != null ? new List<byte>(m.Colors) : null;
        int count = m.VertexCount;
        for (int t = 0; t < tris; t++)
        {
            if (push[t] == 0 || !ok[t])
                continue;
            moved++;
            for (int k = 0; k < 3; k++)
            {
                uint v = m.Indices[t * 3 + k];
                Vector3 p = Pos(m, v) + n[t] * push[t];
                pos.Add(p.X);
                pos.Add(p.Y);
                pos.Add(p.Z);
                for (int q = 0; q < 3; q++)
                    nrm.Add(v * 3 + q < m.Normals.Length ? m.Normals[v * 3 + q] : 0);
                for (int s = 0; s < uv.Length; s++)
                    if (uv[s] is { } list && m.Uv[s] is { } src)
                    {
                        list.Add(v * 2 < src.Length ? src[v * 2] : 0);
                        list.Add(v * 2 + 1 < src.Length ? src[v * 2 + 1] : 0);
                    }
                if (col != null && m.Colors != null)
                    for (int q = 0; q < 4; q++)
                        col.Add(v * 4 + q < m.Colors.Length ? m.Colors[v * 4 + q] : (byte)255);
                m.Indices[t * 3 + k] = (uint)count++;
            }
        }
        if (moved == 0)
            return 0;
        m.Positions = pos.ToArray();
        m.Normals = nrm.ToArray();
        for (int s = 0; s < uv.Length; s++)
            if (uv[s] is { } list)
                m.Uv[s] = list.ToArray();
        if (col != null)
            m.Colors = col.ToArray();
        m.VertexCount = count;
        return moved;
    }

    private static Vector3 Pos(Mesh m, uint i) => new Vector3(m.Positions[i * 3], m.Positions[i * 3 + 1], m.Positions[i * 3 + 2]);

    /// <summary>Normale et distance d'un plan, la normale toujours du même côté (premier axe non nul positif).</summary>
    private static (Vector3 n, float d) Canonical(Vector3 n, float d)
    {
        bool flip = MathF.Abs(n.X) > 1e-3f ? n.X < 0 : MathF.Abs(n.Y) > 1e-3f ? n.Y < 0 : n.Z < 0;
        return flip ? (-n, -d) : (n, d);
    }

    /// <summary>Deux triangles d'un même plan se recouvrent : le centre de l'un est dans l'autre.</summary>
    private static bool Overlap(Mesh m, int i, int j, Vector3[] c) => Inside(m, i, c[j]) || Inside(m, j, c[i]);

    private static bool Inside(Mesh m, int t, Vector3 p)
    {
        Vector3 a = Pos(m, m.Indices[t * 3]), b = Pos(m, m.Indices[t * 3 + 1]), e = Pos(m, m.Indices[t * 3 + 2]);
        Vector3 v0 = b - a, v1 = e - a, v2 = p - a;
        float d00 = Vector3.Dot(v0, v0), d01 = Vector3.Dot(v0, v1), d11 = Vector3.Dot(v1, v1), d20 = Vector3.Dot(v2, v0), d21 = Vector3.Dot(v2, v1);
        float den = d00 * d11 - d01 * d01;
        if (MathF.Abs(den) < 1e-9f)
            return false;
        float v = (d11 * d20 - d01 * d21) / den, w = (d00 * d21 - d01 * d20) / den;
        return v >= -1e-3f && w >= -1e-3f && v + w <= 1 + 1e-3f;
    }
}
