using Microsoft.Xna.Framework.Graphics;

using OpenFD.Game;

namespace OpenFD.MG;

// tenue de Noël (XmasLook) : textures des pompiers transformées pendant le chargement de la mission
public sealed partial class OpenFDGame
{
    /// <summary>
    /// Tenue de Noël : chaque texture de pompier (par son chemin dans les banques) transformée sur un autre fil, dès le
    /// chargement de la mission ; gardée d'une mission à l'autre (la suivante n'a plus qu'à l'envoyer à la carte graphique).
    /// </summary>
    private readonly Dictionary<string, Task<(int w, int h, byte[] rgba)?>> _xmasPrep = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>« Nationalité des unités » : Noël.</summary>
    private static bool XmasActive => string.Equals(UnitManager.Nationality, XmasLook.Nationality, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Chargement de la mission (de from à to dans la barre) : toutes les tenues de Noël (unités de départ et renforts)
    /// sont faites en parallèle, sur tous les cœurs du processeur, et attendues avant la fin du chargement : la partie ne
    /// se fige plus à la première image. Gardées pour les missions suivantes. Pas de tenue de Noël : elles sont oubliées.
    /// </summary>
    private void PrepareXmas(float from, float to)
    {
        if (!XmasActive)
        {
            _xmasPrep.Clear();
            return;
        }
        Status("Tenue de Noël...", from);
        foreach (string leaf in XmasLook.Leaves)
        {
            string? path = _assets.ResolveTex(_mission, leaf);
            if (path == null || _xmasPrep.ContainsKey(path))
                continue;
            byte[]? dds = _files.TryRead(path);
            if (dds == null)
                continue;
            float[]? helmet = XmasLook.HelmetTriangles(_files, leaf);
            string name = leaf;
            _xmasPrep[path] = Task.Run(() => XmasImage(name, dds, helmet));
        }
        // attendues, la barre avance à chaque tenue finie
        List<Task<(int w, int h, byte[] rgba)?>> all = [.. _xmasPrep.Values];
        int done;
        while ((done = all.Count(t => t.IsCompleted)) < all.Count)
        {
            Status("Tenue de Noël...", from + (to - from) * done / all.Count);
            Task.WaitAny([.. all.Where(t => !t.IsCompleted)], 100);
        }
    }

    /// <summary>Image de la tenue de Noël d'une texture (sur n'importe quel fil) ; null : image illisible ou erreur.</summary>
    private static (int w, int h, byte[] rgba)? XmasImage(string name, byte[] dds, float[]? helmet)
    {
        try
        {
            if (Tex.DecodeDdsRgba(dds) is not { } img)
                return null;
            XmasLook.Apply(name, img.w, img.h, img.rgba, helmet);
            return img;
        }
        catch (Exception e)
        {
            Console.WriteLine($"Tenue de Noël, {name} : {e.Message}");
            return null;
        }
    }

    /// <summary>
    /// Texture de la tenue de Noël d'un pompier : préparée pendant le chargement (attendue si elle n'est pas finie), ou
    /// faite tout de suite ; null : la texture d'origine sera prise.
    /// </summary>
    private Texture2D? XmasTexture(string name)
    {
        string? path = _assets.ResolveTex(_mission, name);
        if (path == null)
            return null;
        if (!_xmasPrep.TryGetValue(path, out Task<(int w, int h, byte[] rgba)?>? prep))
        {
            byte[]? dds = _files.TryRead(path);
            if (dds == null)
                return null;
            float[]? helmet = XmasLook.HelmetTriangles(_files, Path.GetFileNameWithoutExtension(name.Replace('\\', '/')));
            prep = _xmasPrep[path] = Task.FromResult(XmasImage(name, dds, helmet));
        }
        return prep.Result is { } img ? Tex.FromRgba(GraphicsDevice, img.w, img.h, img.rgba) : null;
    }
}
