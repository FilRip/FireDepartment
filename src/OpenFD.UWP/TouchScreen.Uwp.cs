using System.Collections.Concurrent;
using Microsoft.Xna.Framework.Input.Touch;

namespace OpenFD.MG;

/// <summary>
/// Écran tactile de la version UWP (copie de TouchScreen.Android.cs) : lu dans le TouchPanel de MonoGame. Positions :
/// de 0 à 1 sur la largeur et la hauteur de l'écran. Xbox : pas d'écran tactile.
/// </summary>
public static class TouchScreen
{
    public enum Kind { Down, Up, Move }

    public readonly record struct Event(Kind Kind, long Finger, float X, float Y);

    private static readonly ConcurrentQueue<Event> Queue = new();

    /// <summary>Rien à préparer : MonoGame lit déjà l'écran tactile.</summary>
    public static void Start()
    {
    }

    /// <summary>Un écran tactile est branché (PC Windows tactile) ; jamais sur Xbox.</summary>
    public static bool Available()
    {
        try
        {
            return TouchPanel.GetCapabilities().IsConnected;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Sans objet ici (pas de souris imitée).</summary>
    public static void MouseFromTouch(bool on)
    {
    }

    /// <summary>Doigts posés, déplacés et levés depuis l'image précédente (appelé une fois par image).</summary>
    public static List<Event> Drain()
    {
        List<Event> list = new List<Event>();
        try
        {
            TouchCollection touches = TouchPanel.GetState();
            float w = Math.Max(1, TouchPanel.DisplayWidth), h = Math.Max(1, TouchPanel.DisplayHeight);
            foreach (TouchLocation t in touches)
            {
                Kind? kind = t.State switch
                {
                    TouchLocationState.Pressed => Kind.Down,
                    TouchLocationState.Moved => Kind.Move,
                    TouchLocationState.Released => Kind.Up,
                    _ => null,
                };
                if (kind is { } k)
                    list.Add(new Event(k, t.Id, t.Position.X / w, t.Position.Y / h));
            }
        }
        catch (Exception e)
        {
            Console.WriteLine("Écran tactile : " + e.Message);
        }
        while (Queue.TryDequeue(out Event e))
            list.Add(e);
        return list;
    }

    /// <summary>Essais : ajoute un événement comme s'il venait de l'écran.</summary>
    public static void Inject(Event e) => Queue.Enqueue(e);
}
