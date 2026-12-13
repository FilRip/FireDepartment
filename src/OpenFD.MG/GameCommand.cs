namespace OpenFD.MG;

/// <summary>
/// Commandes du jeu qu'on peut redéfinir (écran « Redéfinir les touches », KeyBindings), dans l'ordre de la liste. Celles
/// qui commencent par Fps ne servent qu'en vue FPS (elles peuvent avoir les mêmes touches que celles de la vue normale) ;
/// FpsView (changer de vue), Pause, QuickSave et QuickLoad servent dans les deux.
/// Restent fixes : Échap (pause, en plus de la touche choisie), Ctrl + D et les touches du débogage, Start de la manette
/// (pause), Maj (courir, en vue FPS), les touches des menus et du replay.
/// </summary>
public enum GameCommand
{
    CamLeft,
    CamRight,
    CamForward,
    CamBack,
    RotLeft,
    RotRight,
    RotUp,
    RotDown,
    Select,
    Action,
    Deselect,
    ZoomIn,
    ZoomOut,
    PrevUnit,
    NextUnit,
    Defense,
    Attack,
    Mute,
    Minimap,
    Objectives,
    CamUp,
    CamDown,
    TopView,
    FpsView,
    Preview,
    Follow,
    SelectAllOnFoot,
    SelectAll,
    PutDown,
    Refill,
    HomeView,
    WindSock,
    Help,
    Pause,
    QuickSave,
    QuickLoad,
    FpsForward,
    FpsBack,
    FpsLeft,
    FpsRight,
    FpsLookLeft,
    FpsLookRight,
    FpsLookUp,
    FpsLookDown,
    FpsSpray,
    FpsAction,
}
