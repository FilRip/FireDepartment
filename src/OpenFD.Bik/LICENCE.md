# OpenFD.Bik : licence

OpenFD.Bik est une traduction en C# du décodeur Bink de FFmpeg :

- libavformat/bink.c (conteneur) ;
- libavcodec/bink.c, binkdsp.c, binkdata.h (image) ;
- libavcodec/binkaudio.c (son).

Ces fichiers de FFmpeg sont publiés sous la licence GNU Lesser General Public License, version 2.1 ou plus
(LGPL 2.1+). OpenFD.Bik, travail dérivé, est donc publié sous la même licence : LGPL 2.1 ou toute version
ultérieure. Texte complet : https://www.gnu.org/licenses/old-licenses/lgpl-2.1.html

Auteurs du décodeur d'origine : Konstantin Shishkov, Peter Ross, Daniel Verkamp et les
contributeurs de FFmpeg (https://ffmpeg.org).

Le reste d'OpenFD n'est pas concerné : OpenFD.Bik est une bibliothèque séparée (OpenFD.Bik.dll), que l'on peut
remplacer par une version modifiée, comme le demande la LGPL.
