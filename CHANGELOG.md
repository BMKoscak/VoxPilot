# Changelog

## 4.0.0

VoxPilot was rebuilt for laptops, with a new interface.

**New interface**
- A small pill at the edge of the screen replaces the 96-pixel bar. It grows while you speak, shows what was heard and done, and offers **Undo**. It takes no space from your windows.
- Windows 11 look that follows your light or dark theme and accent colour. Sharp on every screen scale.
- New settings window with a searchable command list, live microphone level, and a short welcome tour. English and Slovenian.

**Listening**
- Wake phrase by default: "Hey Pilot" or "Zbudi se", with the command in the same breath if you like. Push-to-talk and always listening are still there.
- New trained detector for the wake phrase. Full speech recognition no longer runs while VoxPilot waits.
- Keeps working after sleep, docking and headset changes. Can avoid the poor sound of Bluetooth headset microphones.
- NVIDIA Parakeet v3 as an optional speech model.

**Laptops**
- Adapts to memory, processor, charger and battery saver, and gives memory back when idle.
- Animations stop when nothing happens.

**Commands that used to fail**
- "Lock the computer" and "Ustvari nov Google dokument" did nothing.
- "Ustvari mapo Slike" created a folder with the wrong name.
- Numbers above 10, and most Slovenian numbers, could not be clicked.

**Privacy**
- What you say is no longer written to a log file. A log for troubleshooting can be turned on.
- Microsoft's online voices are off until you turn them on.

**Installing**
- .NET and Node.js no longer have to be installed first, and the default speech model is included.
- Settings, nicknames and your own commands from version 3 are kept.

Removed: the recogniser built into Windows, which has no Slovenian and barely understood commands.
