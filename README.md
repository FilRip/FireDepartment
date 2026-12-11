<p align="center"><img src="./docs/logo.png"></p>
<p aigne="left">For who don't know the games : you control some firefighters and a large variety of vehicles of them (including canadair) to reach the mission
  
Extinguish fire, save all civilians, and much more...
</p>

-----------
## OpenFD

OpenFD — C# re-implementation of Fire Department 2 and 3 and a mission editor (and missions of Fire Department 1 with a converter included) (Original game from MonteCristo game studio)

A new engine that reads files from an original installation of Fire Department 2 and 3. For Windows (x64 and arm64) and Linux (x64 and arm64), MacOS (x64 and arm64), Android and iPhone/iPad since build 400. Xbox One since build 417.

A converter is now included to convert missions/files of Fire Department 1, to be played in Fire Department 3 and OpenFD.

This engine support multiplayers

Support save/load game

Support save/reload/watch replay

Support multi-languages (French, English, German, Italian, Spanish)

No game data is included in this repository but demo version is included (3 missions, 1 for each game)

Nb : Since build 344, now implement pipes/hoses between firefighters and vehicles

-----------
## The game

Simply launch exe, without command lines, will launch the game with demo version of games

Launch exe with in argument the path where Fire Department 2 or 3 is installed, like that :

OpenFD.exe "C:\Games\Fire Department 3"

You can specify two path, to set the two games, like that :

OpenFD.exe "C:\Games\Fire Department 3" "C:\Games\Fire Department 2"

---------------------
## The mission editor

You can make your own missions and share it

----------------
## The converter

The converter is a tool that convert mission of Fire Department 1 to a format of Fire Department 3 and so, for OpenFD.

Command line :

OpenFD.ConvFD1 <Path root of Fire Department 1> <Path of "Data" of Fire Department 3/OpenFD> NameOfMissionToConvert

----------------
Go to wiki https://github.com/FilRip/FireDepartment/wiki
To know more

-------------------------
Thank you to support me please :

[![Donate with PayPal](https://raw.githubusercontent.com/stefan-niedermann/paypal-donate-button/master/paypal-donate-button.png)](https://www.paypal.com/donate/?hosted_button_id=ZFAW8GC4FZMXW)

![Preview](./docs/demo.png)

Missions Editor :
![Missions Editor](./docs/editor.png)

Scripts Editor :
![Scripts Editor](./docs/script.png)

Fire Department 1 included mission : Fuel station
![Fuel Station](./docs/fuelstation.png)

Fire Department 2 included mission : The mall
![The Mall](./docs/mall.png)

Fire Department 3 included mission : Dusseldorf Airport
![Dusseldorf Airport](./docs/dusseldorf.png)
