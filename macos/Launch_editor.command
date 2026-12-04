#!/bin/sh
# Lance OpenFD (l'éditeur de missions) sur macOS (double-clic dans le Finder).
# La première fois : s'il y a la version de démonstration (dossier « demo » à côté), une fenêtre propose « Démo » ou
# « Jeu complet… » ; pour le jeu complet, choisir son dossier (celui qui contient « Data » de Fire Department 2 ou 3).
# Le choix est retenu ; pour en changer : supprimer ~/Library/Application Support/OpenFD/dossier_jeu.txt.
cd "$(dirname "$0")"
CONF="$HOME/Library/Application Support/OpenFD/dossier_jeu.txt"
JEU=""
[ -f "$CONF" ] && JEU=$(cat "$CONF")
if [ "$JEU" != "demo" ] && { [ -z "$JEU" ] || [ ! -d "$JEU" ]; }; then
  JEU=""
  if [ -d demo ]; then
    R=$(osascript -e 'button returned of (display dialog "Quel jeu lancer ?" buttons {"Jeu complet…", "Démo"} default button "Démo")') || exit 1
    [ "$R" = "Démo" ] && JEU=demo
  fi
  if [ -z "$JEU" ]; then
    JEU=$(osascript -e 'POSIX path of (choose folder with prompt "Dossier du jeu Fire Department (celui qui contient « Data »)")') || exit 1
    JEU=${JEU%/}
  fi
  mkdir -p "$(dirname "$CONF")"
  printf '%s\n' "$JEU" > "$CONF"
fi
# démo : sans dossier, le programme prend le dossier « demo » à côté de lui
if [ "$JEU" = "demo" ]; then
  exec ./OpenFD.Editor
fi
exec ./OpenFD.Editor "$JEU"
