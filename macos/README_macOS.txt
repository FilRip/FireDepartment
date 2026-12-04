OpenFD for macOS
=================

Two versions:
- OpenFD-macOS-osx-arm64: Macs with Apple silicon (M1, M2, M3, M4, etc.)
- OpenFD-macOS-osx-x64: Macs with Intel processors
(Check the Apple menu > "About This Mac"—the "Chip" or "Processor" line will indicate which one you have.)
No additional installation required: .NET is included. Requires macOS 11 (Big Sur) or later.

1. Decompress the archive (double-click the .tar.gz file).

2. The first time only, you must authorize the program (as it is not signed by Apple):
Open Terminal (Applications > Utilities), type:
	xattr -dr com.apple.quarantine 
(ensure there is a space at the end), drag the OpenFD-macOS-… folder into the Terminal window, and press Enter.

3. For the demo version: no further action is needed; it is provided (in the "demo" folder). 
For the full game: copy the *Fire Department 3* (or 2) game folder—the one containing the "Data" directory—onto your Mac.

4. Double-click "Launch_OpenFD.command". The first time you run it, select either "Demo" or "Full game..." (and then choose the corresponding game folder). Use "Launch_editor.command" to launch the mission editor. 
If launched without specifying a folder (i.e., running `./OpenFD`), the program will default to the demo.

You can also launch the program directly from the Terminal:
./OpenFD "/path/to/Fire Department 3"
./OpenFD --fd3 "/path/to/Fire Department 3" --fd2 "/path/to/Fire Department 2"
To change your selection (demo vs. game folder), delete the file: `~/Library/Application Support/OpenFD/dossier_jeu.txt`