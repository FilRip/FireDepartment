using Microsoft.Xna.Framework.Graphics;

namespace OpenFD.MG;

/// <summary>
/// Sommets recalculés à chaque image (fumée, flammes, jets d'eau, cercles au sol…) : copiés dans un tampon de la carte
/// graphique (renouvelé à chaque envoi), puis dessinés depuis lui. Remplace DrawUserPrimitives, qui laisse les sommets
/// dans la mémoire du programme : les pilotes des téléphones (OpenGL ES) les recopient très lentement.
/// </summary>
public sealed class StreamVertices<T> : IDisposable where T : struct, IVertexType
{
    private DynamicVertexBuffer? _vb;

    /// <summary>Triangles (primCount) à partir du sommet start de v ; à appeler dans la passe de l'effet (après Apply).</summary>
    public void Draw(GraphicsDevice gd, T[] v, int start, int primCount)
    {
        int n = primCount * 3;
        if (n <= 0 || start < 0 || start + n > v.Length)
            return;
        if (_vb == null || _vb.VertexCount < n || _vb.IsContentLost)
        {
            _vb?.Dispose();
            int size = 4096;
            while (size < n)
                size *= 2;
            _vb = new DynamicVertexBuffer(gd, typeof(T), size, BufferUsage.WriteOnly);
        }
        _vb.SetData(v, start, n, SetDataOptions.Discard);
        gd.SetVertexBuffer(_vb);
        gd.DrawPrimitives(PrimitiveType.TriangleList, 0, primCount);
    }

    public void Dispose()
    {
        _vb?.Dispose();
        _vb = null;
    }
}
