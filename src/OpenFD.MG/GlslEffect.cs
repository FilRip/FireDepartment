using System.Text;
using Microsoft.Xna.Framework.Graphics;

namespace OpenFD.MG;

/// <summary>
/// Fabrique un effet MonoGame (format MGFX version 10, profil OpenGL) à partir de code GLSL écrit à la main,
/// sans outil de compilation de shaders. Version DirectX (UWP, Xbox : symbole DIRECTX) : le même effet, avec le code
/// des shaders HLSL de Shaders\&lt;nom&gt;.hlsl (mêmes constantes, mêmes calculs), compilé à l'avance par fxc dans le
/// projet OpenFD.UWP et rangé dans l'application (« OpenFD.Shaders.&lt;nom&gt;_vs.dxbc » et « _ps.dxbc »). Conventions (celles des effets compilés par MonoGame pour OpenGL) :
///  • constantes des sommets : <c>uniform vec4 vs_uniforms_vec4[n]</c>, des pixels : <c>ps_uniforms_vec4[n]</c> ;
///    une matrice occupe 4 vec4 (colonnes de la matrice XNA : <c>dot(p, u[i])</c> donne la coordonnée i) ;
///  • attributs <c>vs_v0</c>, <c>vs_v1</c>… ; textures <c>ps_s0</c>, <c>ps_s1</c>… ; <c>uniform vec4 posFixup</c> à appliquer en fin de shader de sommets.
/// </summary>
public static class GlslEffect
{
    public sealed record Param(string Name, int Vec4Count, bool Vertex);   // 4 = matrice, 1 = vecteur

    /// <summary>
    /// OpenGL ES (Android, iOS) : la précision des nombres doit être donnée dans chaque shader (GLSL ES 1.00) ; haute
    /// précision partout (ombres, nuit, profondeur). Sans effet sur OpenGL (PC), où GL_ES n'est pas défini.
    /// </summary>
    private const string EsPrecision = "#ifdef GL_ES\nprecision highp float;\nprecision highp int;\n#endif\n";

    /// <summary>Shaders de pixels sous OpenGL ES : en plus, dFdx / dFdy (cartes de normales), à demander avant tout le reste.</summary>
    private const string EsPixel = "#ifdef GL_ES\n#extension GL_OES_standard_derivatives : enable\n#endif\n" + EsPrecision;

    /// <param name="hlsl">nom du fichier Shaders\&lt;nom&gt;.hlsl de la version DirectX de l'effet</param>
    public static Effect Create(GraphicsDevice gd, string vs, string ps, Param[] parameters, string[] textures,
        (string name, VertexElementUsage usage, int index)[] attributes, string hlsl)
    {
#if DIRECTX
        const byte Profile = 1;   // MGFX : DirectX 11
        byte[] vsCode = DxCode(hlsl, "vs");
        byte[] psCode = DxCode(hlsl, "ps");
#else
        const byte Profile = 0;   // MGFX : OpenGL
#endif
        vs = EsPrecision + vs;
        ps = EsPixel + ps;
        // essais : FD3_SHADERS=<dossier> → les shaders y sont écrits (pour les vérifier avec un compilateur GLSL ES)
        if (Environment.GetEnvironmentVariable("FD3_SHADERS") is { Length: > 0 } dump)
        {
            Directory.CreateDirectory(dump);
            string id = ((vs + ps).GetHashCode() & 0x7FFFFFFF).ToString("X8");
            File.WriteAllText(Path.Combine(dump, id + ".vert"), vs);
            File.WriteAllText(Path.Combine(dump, id + ".frag"), ps);
        }
        MemoryStream ms = new MemoryStream();
        BinaryWriter w = new BinaryWriter(ms);
        const int Signature = 0x5846474D;   // « MGFX »
        w.Write(Signature);
        w.Write((byte)10);
        w.Write(Profile);
        w.Write((vs + ps).GetHashCode() ^ 0x0FD3);

        // tampons de constantes : 0 = sommets, 1 = pixels
        List<(Param p, int i)> vsParams = parameters.Select((p, i) => (p, i)).Where(x => x.p.Vertex).ToList();
        List<(Param p, int i)> psParams = parameters.Select((p, i) => (p, i)).Where(x => !x.p.Vertex).ToList();
        w.Write(2);
        foreach ((string? name, List<(Param p, int i)>? list) in new[] { ("vs_uniforms_vec4", vsParams), ("ps_uniforms_vec4", psParams) })
        {
            w.Write(name);
            w.Write((short)(16 * Math.Max(1, list.Sum(x => x.p.Vec4Count))));
            w.Write(list.Count);
            int off = 0;
            foreach ((Param? p, int i) in list)
            {
                w.Write(i);
                w.Write((ushort)off);
                off += 16 * p.Vec4Count;
            }
        }

        // shaders : 0 = sommets, 1 = pixels
        w.Write(2);
#if !DIRECTX
        byte[] vsCode = Encoding.ASCII.GetBytes(vs);
        byte[] psCode = Encoding.ASCII.GetBytes(ps);
#endif
        WriteShader(w, true, vsCode, Array.Empty<(string, int, int, bool)>(), 0, attributes);
        // « Nom@8 » : texture liée à l'unité 8 (sinon : son rang dans la liste)
        WriteShader(w, false, psCode, textures.Select((t, k) => ($"ps_s{k}", Slot(t, k), parameters.Length + k, t.Contains("Cube"))).ToArray(), 1, Array.Empty<(string, VertexElementUsage, int)>());

        // paramètres : flottants puis textures
        w.Write(parameters.Length + textures.Length);
        foreach (Param p in parameters)
        {
            bool m = p.Vec4Count == 4;
            w.Write((byte)(m ? 2 : 1));
            w.Write((byte)3);
            w.Write(p.Name);
            w.Write("");
            w.Write(0);
            w.Write((byte)(m ? 4 : 1));
            w.Write((byte)4);
            w.Write(0);
            w.Write(0);
            for (int i = 0; i < 4 * p.Vec4Count; i++)
                w.Write(0f);
        }
        foreach (string t in textures)
        {
            w.Write((byte)3);
            w.Write((byte)6);
            w.Write(t.Contains('@') ? t[..t.IndexOf('@')] : t);
            w.Write("");
            w.Write(0);
            w.Write((byte)0);
            w.Write((byte)0);
            w.Write(0);
            w.Write(0);
        }

        w.Write(1);
        w.Write("T0");
        w.Write(0);
        w.Write(1);
        w.Write("P0");
        w.Write(0);
        w.Write(0);
        w.Write(1);
        w.Write(false);
        w.Write(false);
        w.Write(false);
        w.Write(Signature);
        return new Effect(gd, ms.ToArray());
    }

#if DIRECTX
    /// <summary>Code DirectX (DXBC) d'un shader de Shaders\&lt;nom&gt;.hlsl, compilé par fxc et rangé dans l'application.</summary>
    private static byte[] DxCode(string hlsl, string stage)
    {
        string res = $"OpenFD.Shaders.{hlsl}_{stage}.dxbc";
        System.Reflection.Assembly asm = typeof(GlslEffect).Assembly;
        using Stream? s = asm.GetManifestResourceStream(res);
        if (s == null)
        {
            // pour comprendre : les ressources vraiment rangées dans l'application
            string found = string.Join(", ", asm.GetManifestResourceNames());
            throw new InvalidOperationException($"Shader DirectX introuvable dans l'application : {res} (compilé par fxc, projet OpenFD.UWP). Ressources présentes : {found}");
        }
        MemoryStream m = new MemoryStream();
        s.CopyTo(m);
        return m.ToArray();
    }
#endif

    /// <summary>Unité de texture : celle écrite après « @ » dans le nom, sinon le rang k.</summary>
    private static int Slot(string name, int k) => name.Contains('@') && int.TryParse(name[(name.IndexOf('@') + 1)..], out int s) ? s : k;

    // textures dont le nom contient « Cube » : décor en 6 faces (samplerCube)
    private static void WriteShader(BinaryWriter w, bool vertex, byte[] code, (string name, int slot, int param, bool cube)[] samplers, byte cbuffer,
        (string name, VertexElementUsage usage, int index)[] attributes)
    {
        w.Write(vertex);
        w.Write(code.Length);
        w.Write(code);
        w.Write((byte)samplers.Length);
        foreach ((string? name, int slot, int param, bool cube) in samplers)
        {
            w.Write((byte)(cube ? 1 : 0));
            w.Write((byte)slot);
            w.Write((byte)slot);
            w.Write(false);
            w.Write(name);
            w.Write((byte)param);
        }
        w.Write((byte)1);
        w.Write(cbuffer);
        w.Write((byte)attributes.Length);
        foreach ((string? name, VertexElementUsage usage, int index) in attributes)
        {
            w.Write(name);
            w.Write((byte)usage);
            w.Write((byte)index);
            w.Write((short)-1);
        }
    }

    /// <summary>Fin commune des shaders de sommets : passage aux conventions d'OpenGL (comme les effets de MonoGame).</summary>
    public const string PosFixup = @"
    gl_Position.y = gl_Position.y * posFixup.y;
    gl_Position.xy += posFixup.zw * gl_Position.ww;
    gl_Position.z = gl_Position.z * 2.0 - gl_Position.w;";
}
