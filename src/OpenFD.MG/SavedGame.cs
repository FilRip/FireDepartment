using System.Text.Json;
using OpenFD.Game;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using SN = System.Numerics;

namespace OpenFD.MG;

/// <summary>Partie sauvegardée (Save\FD3_CSharp_parties\*.json).</summary>
public sealed class SavedGame
{
    public int Version { get; set; } = 1;
    public string Mission { get; set; } = "";
    public string Difficulty { get; set; } = "";
    public string Nationality { get; set; } = "";
    public DateTime Date { get; set; }
    public int Steps { get; set; }
    public List<JournalEntry> Journal { get; set; } = new();
    public float[] Camera { get; set; } = Array.Empty<float>();   // cible x y z, cap, inclinaison, distance
    public bool? Won { get; set; }   // replay : mission gagnée ou perdue (null : une sauvegarde)
    public string? Gameplay { get; set; }   // sauvegarde et replay : réglages de jeu de la partie (GameplaySettings en JSON ; en réseau, ceux du serveur) ; absent dans les anciens fichiers : ceux du joueur
    public int Players { get; set; }   // replay d'une partie en réseau : nombre de joueurs (0 : partie seul)
    public bool? Night { get; set; }   // sauvegarde et replay : mission jouée de nuit (choix « Nuit ») ; absent dans les anciens fichiers : le choix actuel
    public string? Build { get; set; }   // sauvegarde et replay : numéro de build d'OpenFD qui l'a écrit (test et débogage) ; absent dans les anciens fichiers
}
