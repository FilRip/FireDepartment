using System.Runtime.InteropServices;

namespace OpenFD.MG;

/// <summary>
/// Charge de la batterie, en % (option « Afficher la batterie ») : Android, iOS, Windows (PC portable), Linux. Null : pas de
/// batterie (PC de bureau) ou pas de moyen de la lire. Relue toutes les 20 secondes au plus.
/// </summary>
public static class Battery
{
    private const int RefreshMs = 20000;
    private static long _readAt;
    private static bool _everRead;
    private static int? _percent;
    private static bool _errorLogged, _firstLogged;

    public static int? Percent()
    {
        // essai : FD3_BATTERIE=n → cette charge
        if (int.TryParse(Environment.GetEnvironmentVariable("FD3_BATTERIE"), out int test))
            return test;
        long now = Environment.TickCount64;
        // (pas de « now - long.MinValue » : la soustraction déborderait et la charge ne serait jamais lue)
        if (_everRead && now - _readAt < RefreshMs)
            return _percent;
        _everRead = true;
        _readAt = now;
        try
        {
            _percent = Read();
            if (!_firstLogged)
                Console.WriteLine(_percent is { } p ? $"Batterie : {p} %" : "Batterie : pas de batterie");
            _firstLogged = true;
        }
        catch (Exception e)
        {
            _percent = null;
            if (!_errorLogged)
                Console.WriteLine("Batterie : " + e.Message);
            _errorLogged = true;
        }
        return _percent;
    }

    private static int? Read()
    {
#if ANDROID
        // le service de la batterie (converti par JavaCast : « as » ne reconnaît pas toujours l'objet Java)
        Java.Lang.Object? svc = Android.App.Application.Context.GetSystemService(Android.Content.Context.BatteryService);
        Android.OS.BatteryManager? bm = svc == null ? null : Android.Runtime.Extensions.JavaCast<Android.OS.BatteryManager>(svc);
        int p = bm?.GetIntProperty((int)Android.OS.BatteryProperty.Capacity) ?? -1;
        if (p is >= 0 and <= 100)
            return p;
        // sinon : le dernier état annoncé par le système (niveau / échelle)
        Android.Content.Intent? st = Android.App.Application.Context.RegisterReceiver(null, new Android.Content.IntentFilter(Android.Content.Intent.ActionBatteryChanged));
        int level = st?.GetIntExtra(Android.OS.BatteryManager.ExtraLevel, -1) ?? -1, scale = st?.GetIntExtra(Android.OS.BatteryManager.ExtraScale, -1) ?? -1;
        if (level < 0 || scale <= 0)
        {
            if (!_errorLogged)
                Console.WriteLine("Batterie : charge inconnue");
            _errorLogged = true;
            return null;
        }
        return Math.Clamp(level * 100 / scale, 0, 100);
#elif IOS
        // iOS : la charge n'est connue qu'une fois la surveillance de la batterie demandée (-1 : inconnue, simulateur)
        UIKit.UIDevice d = UIKit.UIDevice.CurrentDevice;
        d.BatteryMonitoringEnabled = true;
        float level = d.BatteryLevel;
        return level >= 0 ? Math.Clamp((int)MathF.Round(level * 100), 0, 100) : null;
#else
        if (OperatingSystem.IsWindows())
            return ReadWindows();
        if (OperatingSystem.IsLinux())
            return ReadLinux();
        return null;
#endif
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus
    {
        public byte AcLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out PowerStatus status);

    private static int? ReadWindows()
    {
        if (!GetSystemPowerStatus(out PowerStatus s))
            return null;
        // 128 : pas de batterie ; 255 : inconnu
        if ((s.BatteryFlag & 128) != 0 || s.BatteryFlag == 255 || s.BatteryLifePercent > 100)
            return null;
        return s.BatteryLifePercent;
    }

    private static int? ReadLinux()
    {
        const string root = "/sys/class/power_supply";
        if (!Directory.Exists(root))
            return null;
        foreach (string d in Directory.GetDirectories(root))
        {
            string type = Path.Combine(d, "type"), cap = Path.Combine(d, "capacity");
            if (File.Exists(type) && File.ReadAllText(type).Trim() == "Battery" && File.Exists(cap) && int.TryParse(File.ReadAllText(cap).Trim(), out int p))
                return Math.Clamp(p, 0, 100);
        }
        return null;
    }
}
