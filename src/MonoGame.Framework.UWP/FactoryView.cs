using System;
using Microsoft.Xna.Framework;
using Windows.ApplicationModel.Activation;
using Windows.ApplicationModel.Core;
using Windows.UI.Core;

namespace MonoGame.Framework;

/// <summary>
/// Lancement d'un jeu MonoGame sous UWP avec un jeu construit par une fonction (GameFrameworkViewSource de MonoGame exige
/// un constructeur sans paramètre). Fichier d'OpenFD, compilé dans MonoGame pour accéder à sa fenêtre UWP.
/// Utilisation : CoreApplication.Run(new FactoryViewSource(() => new MonJeu(…))).
/// </summary>
public sealed class FactoryViewSource : IFrameworkViewSource
{
    private readonly Func<Game> _make;

    public FactoryViewSource(Func<Game> make) => _make = make;

    public IFrameworkView CreateView() => new FactoryView(_make);
}

/// <summary>Comme UAPFrameworkView de MonoGame, mais le jeu est construit par la fonction donnée.</summary>
internal sealed class FactoryView : IFrameworkView
{
    private readonly Func<Game> _make;
    private CoreApplicationView? _view;
    private Game? _game;

    public FactoryView(Func<Game> make) => _make = make;

    public void Initialize(CoreApplicationView applicationView)
    {
        _view = applicationView;
        _view.Activated += Activated;
    }

    private void Activated(CoreApplicationView sender, IActivatedEventArgs args)
    {
        if (args is LaunchActivatedEventArgs launch)
        {
            UAPGamePlatform.LaunchParameters = launch.Arguments;
            UAPGamePlatform.PreviousExecutionState = launch.PreviousExecutionState;
        }
        _game ??= _make();
    }

    public void Load(string entryPoint)
    {
    }

    public void Run() => _game?.Run();

    public void SetWindow(CoreWindow window) => UAPGameWindow.Instance.Initialize(window, null, UAPGamePlatform.TouchQueue);

    public void Uninitialize()
    {
    }
}
