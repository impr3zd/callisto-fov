CALLISTO FOV  -  a simple field-of-view slider for The Callisto Protocol
========================================================================

WHAT IT IS
----------
A tiny app with a slider and four hotkeys that widen the field of view
(FOV) in The Callisto Protocol, which ships without an FOV setting. It
adjusts the FOV live, from a small window, while you play.

The slider is an "extra width" knob:
   +0  = the game's normal FOV
   +15 = fifteen degrees wider everywhere   (default the FIRST time only)
   +50 = maximum

It is "extra width" rather than an exact FOV number because the game
changes its own base FOV depending on what you're doing (walking, aiming,
cutscenes), so adding a fixed amount on top is the part that behaves.

Your setting is remembered. After the first run it reopens at whatever you
last set, not +15. (Saved to %APPDATA%\CallistoFOV\settings.txt.)

HOW TO USE IT
-------------
1. Start CallistoFOV.exe   (double-click it).
   A small window appears and says "Waiting for the game..."
2. Start The Callisto Protocol normally through Steam.
3. The tool detects the game on its own, attaches, and turns the FOV mod
   ON at your last-used amount (+15 the very first time). Move the slider
   or use the hotkeys to taste - your choice is saved automatically.
4. To go back to the game's normal FOV, press F5 (or untick the box).

HOTKEYS  (work while the game window is focused)
------------------------------------------------
   F5  =  turn the FOV mod on / off
   F6  =  jump to +20
   F7  =  narrower  (-5)
   F8  =  wider     (+5)

GOOD TO KNOW
------------
* No anti-cheat. The Callisto Protocol single-player has no EAC/BattlEye/
  Denuvo, so nothing needs to be disabled and nothing is being "cheated"
  against - it's single-player quality-of-life only.

* Your antivirus might flag it. Any app that reaches into another program's
  memory looks, to antivirus software, structurally like what malware does.
  This is a FALSE POSITIVE. The full source code is right here in Program.cs
  for you (or anyone) to read. If Windows Defender quarantines the .exe:
     - Open Windows Security > Virus & threat protection > Protection history
     - Find the CallistoFOV item and choose "Allow on device" / Restore.

* If it ever says "Pattern not found", the game probably updated and moved
  its code. The search pattern in the source would then need refreshing.

* If it says it can't open/read the game, right-click CallistoFOV.exe and
  choose "Run as administrator".

TO REBUILD FROM SOURCE
----------------------
Double-click build.bat. It uses the C# compiler already built into Windows
(no downloads). The result is CallistoFOV.exe in this same folder.

FILES
-----
   Program.cs    - the entire source code (one file)
   build.bat     - rebuilds the .exe
   CallistoFOV.exe - the app you run
   README.txt    - this file
