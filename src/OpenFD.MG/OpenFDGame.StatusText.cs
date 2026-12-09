using OpenFD.Game;
using System.Text.RegularExpressions;

namespace OpenFD.MG;

// Textes du panneau en haut à droite dans la langue choisie : états des unités (écrits en français par le jeu, qui s'en
// sert aussi pour décider), lignes du panneau, aide (H) et débogage (Ctrl + D). Traductions : languages\<langue>.ini,
// section [HUD] ; absentes : le texte français ci-dessous
public sealed partial class OpenFDGame
{
    private static readonly Dictionary<string, string> HudTexts = new()
    {
        ["HudPaused"] = "en pause",
        ["HudBattery"] = "Batterie : {0}%",
        ["HudSpeed"] = "vitesse ×{0}",
        ["HudFires"] = "{0} foyers en feu · fumée {1}",
        ["HudSpraying"] = "Arrosage : {0} - réserve {1}",
        ["HudCivilians"] = "Civils : {0} sauvé(s) sur {1} · {2} inconscient(s)",
        ["HudUnits"] = "{0} unités · {1} sélectionnée(s)",
        ["HudLinked"] = "relié à un camion",
        ["HudNoTruck"] = "aucun camion à portée",
        ["HudTank"] = "citerne {0} {1}/{2}",
        ["HudAboard"] = "à bord {0}/{1}",
        ["GameSaved"] = "Partie sauvegardée",
        ["FpsView"] = "Vue FPS (F : 3e personne)",
        ["FpsThirdView"] = "Vue 3e personne (F : vue normale)",
        ["ReplayMenu"] = "Revoir une partie",
        ["NoReplay"] = "Aucun replay (une partie terminée est gardée ici)",
        ["ReplayWon"] = "gagnée",
        ["ReplayLost"] = "perdue",
        ["HelpReplay"] = "Haut / Bas · Entrée : revoir · Suppr : effacer · Échap : retour",
        ["ReplayLabel"] = "Replay",
        ["ReplayEnd"] = "Fin du replay",
        ["ReplayNet"] = "réseau, {0} joueurs",
        ["HudNoHose"] = "pas de tuyau",
        ["MsgNozzleDropped"] = "Un pompier a posé sa lance",
        ["DeleteSaveAsk"] = "Effacer cette sauvegarde ?",
        ["DeleteReplayAsk"] = "Effacer ce replay ?",
        ["DeleteYes"] = "Effacer",
        ["DeleteNo"] = "Annuler",
        ["DeleteKeys"] = "Gauche / Droite : choisir · Entrée : valider · Échap : annuler",
        ["FpsChoose"] = "Choisissez d'abord une unité",
        ["FpsEmpty"] = "Réserve vide",
        ["AgentWater"] = "eau",
        ["AgentFoam"] = "mousse",
        ["AgentMetal"] = "anti-métal",
        ["AgentPowder"] = "poudre",
        ["AgentHalon"] = "halon",
        ["UnitMedic"] = "Médecin",
        ["UnitAmbulance"] = "Ambulance",
        ["UnitPumper"] = "Autopompe",
        ["UnitAerial"] = "Grande échelle",
        ["UnitChief"] = "Chef d'équipe",
        ["UnitFireman"] = "Pompier",
        ["HelpKeys1"] = "Espace : pause",
        ["HelpKeys2"] = "Tab : carte / 3D · M : mini-carte · V : manche à air · I : objectifs · Ctrl + D : débogage",
        ["HelpKeys3"] = "S : couper / remettre le son",
        ["HelpKeys4"] = "P : caméra aperçu · Alt : suivi caméra · F : vue FPS",
        ["HelpKeys5"] = "Ctrl + A : choisir tous les pompiers · D : mode défense · A : comportement normal",
        ["HelpKeys6"] = "F5 : sauvegarder · F9 : charger la dernière sauvegarde",
        ["HelpKeys7"] = "H : masquer l'aide · Échap : menu des missions",
        ["DebugTitle"] = "Débogage (Ctrl + D)",
        ["DebugSpeed"] = "1 2 3 4 : vitesse ×1 ×4 ×16 ×64",
        ["DebugF1"] = "F1 : change la difficulté (relance la mission)",
        ["DebugF2"] = "F2 : soigne à 100 % les unités choisies",
        ["DebugF3"] = "F3 : remplit l'agent à 100 % des unités choisies",
        ["DebugF4"] = "F4 : éteint le prochain feu cliqué",
        ["DebugF5"] = "F5 : téléporte les unités choisies au prochain clic",
        ["DebugF6"] = "F6 : sauve le prochain civil cliqué",
        ["DebugView"] = "T : toits · O : objets · Maj + F : fumée",
    };

    /// <summary>États des unités : (clé dans les .ini, texte français du jeu ; {0}, {1}… : noms ou nombres).</summary>
    private static readonly (string key, string fr)[] StatusTexts =
    {
        ("StAPoseSonTuyau", "a posé son tuyau"),
        ("StAPrisUnTuyau", "a pris un tuyau"),
        ("StARembobineSonTuyau", "a rembobiné son tuyau"),
        ("StARepriseLeTuyau", "a repris le tuyau"),
        ("StPasDeTuyau", "pas de tuyau : à envoyer au camion"),
        ("StRembobineSonTuyau", "rembobine son tuyau"),
        ("StTuyauAuBout", "tuyau au bout de sa longueur"),
        ("StVaReprendreLeTuyau", "va reprendre le tuyau"),
        ("StVaPrendreUnTuyau", "va prendre un tuyau"),
        ("StVaRembobinerSonTuyau", "va rembobiner son tuyau"),
        ("StVaBrancherLaBouche", "va brancher la bouche d'incendie"),
        ("StVaDebrancherLaBouche", "va débrancher la bouche d'incendie"),
        ("StADebrancheLaBouche", "a débranché la bouche d'incendie"),
        ("StArroseX", "arrose {0}"),
        ("StAttendLesOrdres", "attend les ordres"),
        ("StAttendQueLEchelleSoitDressee", "attend que l'échelle soit dressée"),
        ("StAttendQueLEchelleSoitLibre", "attend que l'échelle soit libre"),
        ("StAttendSonTourPourLEchelle", "attend son tour pour l'échelle"),
        ("StAtterrit", "atterrit"),
        ("StAvance", "avance"),
        ("StBlesseAuSol", "blessé, au sol"),
        ("StCasseXY", "casse {0} ({1})"),
        ("StCeVehiculeEstDetruit", "ce véhicule est détruit"),
        ("StCeVehiculeNAPasDePlace", "ce véhicule n'a pas de place"),
        ("StCetteOuvertureNePeutEtreNiOuverte", "cette ouverture ne peut être ni ouverte ni cassée"),
        ("StCivilHorsDAtteinte", "civil hors d'atteinte"),
        ("StCollegueHorsDAtteinte", "collègue hors d'atteinte"),
        ("StDescendDeLEchelle", "descend de l'échelle"),
        ("StDescendDuCamion", "descend du camion"),
        ("StDescendParLEchelle", "descend par l'échelle"),
        ("StDresseLEchelle", "dresse l'échelle"),
        ("StDeblaieXY", "déblaie {0} ({1})"),
        ("StDecolle", "décolle"),
        ("StDecoupeXY", "découpe {0} ({1})"),
        ("StDegagezDAbordLesGravats", "dégagez d'abord les gravats"),
        ("StDeposeXALAmbulance", "dépose {0} à l'ambulance"),
        ("StEnHautDeLEchelle", "en haut de l'échelle"),
        ("StEnRoute", "en route"),
        ("StEntreParLaFenetre", "entre par la fenêtre"),
        ("StEscalierFerme", "escalier fermé"),
        ("StFenetreFermeeImpossibleDePasser", "fenêtre fermée : impossible de passer"),
        ("StFermeX", "ferme {0}"),
        ("StFeuHorsDePortee", "feu hors de portée"),
        ("StFeuElectriqueCoupezDAbordLeCourant", "feu électrique : coupez d'abord le courant"),
        ("StFlaireLesDecombres", "flaire les décombres"),
        ("StGare", "garé"),
        ("StGrimpe", "grimpe"),
        ("StHorsServiceDetruit", "hors service (détruit)"),
        ("StImpossibleDYAcceder", "impossible d'y accéder"),
        ("StInconscientUnCollegueDoitLeRanimer", "inconscient : un collègue doit le ranimer"),
        ("StLEchelleNeSertPasIci", "l'échelle ne sert pas ici"),
        ("StLanceLeGrappin", "lance le grappin"),
        ("StLeCamionEstVideRechargezLeA", "le camion est vide : rechargez-le à une bouche d'incendie"),
        ("StLeCamionNAPlusDEau", "le camion n'a plus d'eau"),
        ("StManoeuvrePourViserX", "manœuvre pour viser {0}"),
        ("StMonteALEchelle", "monte à l'échelle"),
        ("StMort", "mort"),
        ("StNePeutPasAtteindreLObjet", "ne peut pas atteindre l'objet"),
        ("StNePeutPasCasserIlFautUn", "ne peut pas casser (il faut un pompier avec une hache)"),
        ("StNePeutPasSecourir", "ne peut pas secourir"),
        ("StNePeutPasUtiliserCetObjet", "ne peut pas utiliser cet objet"),
        ("StNePeutPasEteindre", "ne peut pas éteindre"),
        ("StNeRoulePasPoseParLeScript", "ne roule pas (posé par le script)"),
        ("StOnNePeutPasPrendreCeVehicule", "on ne peut pas prendre ce véhicule"),
        ("StOuvreX", "ouvre {0}"),
        ("StParti", "parti"),
        ("StPasDeCamionAProximite", "pas de camion à proximité"),
        ("StPasDeChemin", "pas de chemin"),
        ("StPasDeGrappin", "pas de grappin"),
        ("StPasseLeBord", "passe le bord"),
        ("StPersonneAuVolant", "personne au volant"),
        ("StPersonneHorsDAtteinte", "personne hors d'atteinte"),
        ("StPorteDejaX", "porte déjà {0}"),
        ("StPorteQuelquUnNePeutPasArroser", "porte quelqu'un : ne peut pas arroser"),
        ("StPorteX", "porte {0}"),
        ("StPorteXPasDeCheminVersUne", "porte {0} : pas de chemin vers une ambulance"),
        ("StPorteXVersLAmbulance", "porte {0} vers l'ambulance"),
        ("StPorteXVersLaSalleDeSecours", "porte {0} vers la salle de secours"),
        ("StPoseXAuSol", "pose {0} au sol"),
        ("StPoseXDansLaSalleDeSecours", "pose {0} dans la salle de secours"),
        ("StPoseraXEnBas", "posera {0} en bas"),
        ("StPose", "posé"),
        ("StPrendLEscalier", "prend l'escalier"),
        ("StRanimeSonCollegueX", "ranime son collègue ({0})"),
        ("StRedescend", "redescend"),
        ("StRemplitSaReserveX", "remplit sa réserve ({0})"),
        ("StRemplitSaReserveXY", "remplit sa réserve ({0}/{1})"),
        ("StReplieLEchelle", "replie l'échelle"),
        ("StRoule", "roule"),
        ("StReanimeXY", "réanime {0} ({1})"),
        ("StRepareX", "répare ({0} %)"),
        ("StReservePleine", "réserve pleine"),
        ("StReserveVideARamenerAuCamion", "réserve vide : à ramener au camion"),
        ("StSApprocheDeX", "s'approche de {0}"),
        ("StSApprocheDuBord", "s'approche du bord"),
        ("StSeDeplace", "se déplace"),
        ("StSeHisseSurLeMur", "se hisse sur le mur"),
        ("StSeRecharge", "se recharge"),
        ("StSeRechargeXYZ", "se recharge ({0} {1}/{2})"),
        ("StSeRechargeXY", "se recharge ({0}/{1})"),
        ("StSeRetourne", "se retourne"),
        ("StSeSoigne", "se soigne"),
        ("StSeSoigneX", "se soigne ({0} %)"),
        ("StSeulUnTechnicienPeutReparerCela", "seul un technicien peut réparer cela"),
        ("StSoigneXY", "soigne {0} ({1})"),
        ("StSouleveX", "soulève {0}"),
        ("StToucheLeSol", "touche le sol"),
        ("StTropLoinDeLObjet", "trop loin de l'objet"),
        ("StUtiliseLObjet", "utilise l'objet"),
        ("StVaArroserX", "va arroser {0}"),
        ("StVaAuGrappin", "va au grappin"),
        ("StVaCasserX", "va casser {0}"),
        ("StVaCasserXDepuisLEchelle", "va casser {0} depuis l'échelle"),
        ("StVaChercherSonCollegue", "va chercher son collègue"),
        ("StVaChercherX", "va chercher {0}"),
        ("StVaDresserLEchelleDevantX", "va dresser l'échelle devant {0}"),
        ("StVaDeblayerX", "va déblayer {0}"),
        ("StVaDecouperX", "va découper {0}"),
        ("StVaFermerX", "va fermer {0}"),
        ("StVaMonterDansLeVehicule", "va monter dans le véhicule"),
        ("StVaMonterALEchelle", "va monter à l'échelle"),
        ("StVaOuvrirX", "va ouvrir {0}"),
        ("StVaOuvrirXDepuisLEchelle", "va ouvrir {0} depuis l'échelle"),
        ("StVaRanimerSonCollegue", "va ranimer son collègue"),
        ("StVaRedescendreParLEchelle", "va redescendre par l'échelle"),
        ("StVaRemplirSaReserve", "va remplir sa réserve"),
        ("StVaReparer", "va réparer"),
        ("StVaSoignerX", "va soigner {0}"),
        ("StVaUtiliserLObjet", "va utiliser l'objet"),
        ("StVaALAmbulance", "va à l'ambulance"),
        ("StVaEteindreX", "va éteindre {0}"),
        ("StVideSonAgentXYZ", "vide son agent ({0} : {1}/{2})"),
        ("StVehiculeHorsDAtteinte", "véhicule hors d'atteinte"),
        ("StVehiculePlein", "véhicule plein"),
        ("StXIlFautUnBulldozer", "{0} : il faut un bulldozer"),
        ("StXIlFautUnDesincarcerateur", "{0} : il faut un désincarcérateur"),
        ("StXLEchelleNeSertPasIci", "{0} : l'échelle ne sert pas ici"),
        ("StXNeSeDecoupeQueDeL", "{0} : ne se découpe que de l'autre côté"),
        ("StXTropLoinPourLEchelle", "{0} : trop loin pour l'échelle"),
        ("StXEstDejaCassee", "{0} est déjà cassée"),
        ("StXEstDejaPorte", "{0} est déjà porté"),
        ("StXEstALEtageDressezL", "{0} est à l'étage : dressez l'échelle du camion échelle"),
        ("StXEstALEtageHorsD", "{0} est à l'étage : hors d'atteinte d'ici"),
        ("StXEstAUnAutreEtageInaccessible", "{0} est à un autre étage : inaccessible"),
        ("StXHorsDAtteinte", "{0} hors d'atteinte"),
        ("StXLeSuit", "{0} le suit"),
        ("StABordX", "à bord ({0})"),
        ("StEchelleDresseeDevantX", "échelle dressée devant {0}"),
        ("StEnHaut", "en haut"),
    };

    private List<(string key, string fr, Regex? rx)>? _statusRx;
    private readonly Dictionary<string, string> _statusShown = new();
    private string _statusLang = "";

    /// <summary>Texte du panneau dans la langue choisie (languages\&lt;langue&gt;.ini, puis FRA.ini, puis le français prévu).</summary>
    private string Hud(string key)
    {
        string lang = CurrentLanguage();
        if (IniTexts(lang).TryGetValue(key, out string? v))
            return v;
        if (IniTexts(DefaultLanguage).TryGetValue(key, out v))
            return v;
        return HudTexts.TryGetValue(key, out v) ? v : key;
    }

    private string Hud(string key, params object?[] args)
    {
        string t = Hud(key);
        try
        {
            return string.Format(t, args);
        }
        catch (FormatException)
        {
            return string.Format(HudTexts.GetValueOrDefault(key, key), args);
        }
    }

    private string CurrentLanguage()
    {
        _loc ??= Localization.Load(_files.DataDir);
        return string.IsNullOrEmpty(_settings.Language) ? _loc.Language : _settings.Language;
    }

    /// <summary>Nom de l'agent extincteur (eau, mousse…) dans la langue choisie.</summary>
    private string AgentShown(string frName) => frName switch
    {
        "eau" => Hud("AgentWater"),
        "mousse" => Hud("AgentFoam"),
        "anti-métal" => Hud("AgentMetal"),
        "poudre" => Hud("AgentPowder"),
        "halon" => Hud("AgentHalon"),
        _ => frName,
    };

    /// <summary>État d'une unité (texte français du jeu) dans la langue choisie : retrouve sa phrase, garde les noms et nombres.</summary>
    private string StatusShown(string status)
    {
        string lang = CurrentLanguage();
        if (lang != _statusLang || _statusShown.Count > 500)
        {
            _statusShown.Clear();
            _statusLang = lang;
        }
        if (_statusShown.TryGetValue(status, out string? done))
            return done;
        // phrases avec des noms ou des nombres : les plus longues d'abord (« porte déjà {0} » avant « porte {0} »)
        _statusRx ??= StatusTexts
            .Select(s => (s.key, s.fr, s.fr.Contains('{') ? new Regex("^" + Regex.Replace(Regex.Escape(s.fr), @"\\\{(\d)}", "(?<a$1>.+?)") + "$", RegexOptions.Compiled) : null))
            .OrderBy(s => s.Item3 == null ? 0 : 1)
            .ThenByDescending(s => Regex.Replace(s.fr, @"\{\d\}", "").Length)
            .ToList();
        string shown = status;
        foreach ((string key, string fr, Regex? rx) in _statusRx)
        {
            if (rx == null)
            {
                if (status != fr)
                    continue;
                shown = Hud(key);
                break;
            }
            Match m = rx.Match(status);
            if (!m.Success)
                continue;
            List<object?> args = new List<object?>();
            for (int i = 0; m.Groups["a" + i].Success; i++)
                args.Add(AgentShown(m.Groups["a" + i].Value));
            string t = Hud(key);
            try
            {
                shown = string.Format(t, args.ToArray());
            }
            catch (FormatException)
            {
                shown = status;
            }
            break;
        }
        return _statusShown[status] = shown;
    }
}
