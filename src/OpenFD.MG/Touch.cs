using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace OpenFD.MG;

/// <summary>
/// Écran tactile sous Windows et Linux. MonoGame DesktopGL ne transmet pas le tactile au jeu (son TouchPanel ne marche que
/// sur Android et iOS) : les événements « doigt posé / déplacé / levé » sont lus directement dans SDL (la bibliothèque de
/// fenêtres de MonoGame), par un « observateur d'événements », et gardés dans une file que le jeu vide à chaque image.
/// Positions : de 0 à 1 sur la largeur et la hauteur de la fenêtre.
/// </summary>
public static class TouchScreen
{
    public enum Kind { Down, Up, Move }

    public readonly record struct Event(Kind Kind, long Finger, float X, float Y);

    private const uint FingerDown = 0x700, FingerUp = 0x701, FingerMotion = 0x702;

    private static readonly ConcurrentQueue<Event> Queue = new();
    private static SdlEventFilter? _watch;   // gardé : SDL appelle ce délégué tant que le jeu tourne
    private static bool _started;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SdlEventFilter(IntPtr userdata, IntPtr sdlEvent);

    [DllImport("SDL2", CallingConvention = CallingConvention.Cdecl)] private static extern void SDL_AddEventWatch(SdlEventFilter filter, IntPtr userdata);
    [DllImport("SDL2", CallingConvention = CallingConvention.Cdecl)] private static extern int SDL_GetNumTouchDevices();
    [DllImport("SDL2", CallingConvention = CallingConvention.Cdecl)] private static extern int SDL_SetHint(byte[] name, byte[] value);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);

    private const int SmMaximumTouches = 95;   // Windows : nombre de doigts que l'écran tactile sait suivre (0 : pas d'écran tactile)

    /// <summary>Commence à lire le tactile (une seule fois, après la création de la fenêtre).</summary>
    public static void Start()
    {
        if (_started)
            return;
        _started = true;
        Display.Init();   // le chemin de SDL2 est trouvé par Display
        try
        {
            _watch = OnEvent;
            SDL_AddEventWatch(_watch, IntPtr.Zero);
        }
        catch (Exception e)
        {
            Console.WriteLine("Écran tactile : " + e.Message);
        }
    }

    /// <summary>Un écran tactile est branché (Windows : d'après le système ; Linux : d'après SDL).</summary>
    public static bool Available()
    {
        try
        {
            if (OperatingSystem.IsWindows())
                return GetSystemMetrics(SmMaximumTouches) > 0;
            Display.Init();
            return SDL_GetNumTouchDevices() > 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Mode tactile : SDL ne transforme plus un doigt en souris (le jeu lit les doigts lui-même). Hors mode tactile, le
    /// doigt redevient une souris, comme avant.
    /// </summary>
    public static void MouseFromTouch(bool on)
    {
        try
        {
            Display.Init();
            SDL_SetHint(System.Text.Encoding.ASCII.GetBytes("SDL_TOUCH_MOUSE_EVENTS\0"), System.Text.Encoding.ASCII.GetBytes(on ? "1\0" : "0\0"));
        }
        catch (Exception)
        {
        }
    }

    /// <summary>Les événements reçus depuis le dernier appel.</summary>
    public static List<Event> Drain()
    {
        List<Event> list = new List<Event>();
        while (Queue.TryDequeue(out Event e))
            list.Add(e);
        return list;
    }

    /// <summary>Essais : ajoute un événement comme s'il venait de l'écran (variable FD3_TOUCHER).</summary>
    public static void Inject(Event e) => Queue.Enqueue(e);

    // SDL_TouchFingerEvent : type (0), horodatage (4), écran (8), doigt (16), x (24), y (28), dx, dy, pression, fenêtre
    private static int OnEvent(IntPtr userdata, IntPtr ev)
    {
        try
        {
            uint type = (uint)Marshal.ReadInt32(ev, 0);
            if (type is not (FingerDown or FingerUp or FingerMotion))
                return 1;
            long finger = Marshal.ReadInt64(ev, 16);
            float x = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(ev, 24));
            float y = BitConverter.Int32BitsToSingle(Marshal.ReadInt32(ev, 28));
            Queue.Enqueue(new Event(type == FingerDown ? Kind.Down : type == FingerUp ? Kind.Up : Kind.Move, finger, x, y));
        }
        catch (Exception)
        {
        }
        return 1;
    }
}
