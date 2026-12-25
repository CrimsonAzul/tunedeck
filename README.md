# TuneDeck

Fan curves, CPU and GPU tuning, keyboard light and hotkeys for ASUS laptops, in one small program.

![TuneDeck on a simulated laptop](docs/tunedeck.png)

> **Early version, tested on one laptop only:** an ASUS TUF Dash F15 FX516PM with an RTX 3060. Changing clocks and fans is at your own risk.

## What it does

A profile holds everything together:

- the ASUS mode (Silent, Balanced, Turbo)
- a curve for each fan
- CPU boost, priority and speed limit
- GPU clock, memory and speed limit, up or down
- a temperature limit for the CPU and GPU

Pick a profile to turn it on. Changes apply by themselves. For one steady fan speed, click a percentage next to the fan curve. The two dots in the graph always show the real temperature and fan speed, also when your curve is off. **Off** puts your CPU and GPU settings back, sets the ASUS mode to Balanced, and lets the laptop run its own fans.

Profiles can also turn on when you plug in, go on battery, or start a program. The one you picked last comes back the next time TuneDeck starts.

### Keyboard light and screen

Two sliders under the profiles set the keyboard light and the brightness of the screen. They're the same for every profile and come back when TuneDeck starts or the laptop wakes up. The small palette button has effects, and colours on keyboards that have them.

Tried on the FX516PM, whose keyboard has one colour. Colours, and the USB keyboards of ROG laptops, have not been tried on a real laptop yet.

### Hotkeys

Settings has a list of things a hotkey can do: mute the microphone or the sound, play or pause, switch profiles, open TuneDeck, and change the keyboard light or the screen. Click a box and press the keys you want. They work in every program, and a small message shows what happened.

When ASUS's own service is off, the special keys of the laptop stop working. TuneDeck then looks after them: the microphone key, the Armoury Crate key, Fn + F5 and the keyboard light keys. You can also give them another job.

### No fan control on your laptop?

Many laptops don't let programs control their fans. TuneDeck then keeps the heat down instead: pick a temperature, and it slows the CPU or GPU just enough to stay under it. The speed comes back when the chip has cooled.

This doesn't need an ASUS laptop. Without ASUS modes, TuneDeck uses Windows' own power modes. So far it has only been tried on a simulated laptop of that kind.

### Programs that interfere

Armoury Crate, G-Helper, ThrottleStop, MSI Afterburner and a few others change the same settings. TuneDeck tells you when one is running and can close them all with one click. ASUS's services are switched off so they stay off, and Settings has a button to turn them back on. Settings also shows the ones that are already off. Only services that get in the way are touched. It can also close interfering programs by itself while a profile is on.

## Safety

- TuneDeck does what you set and nothing else, however hot it gets. The CPU and GPU slow themselves down when they get too hot, so a low fan curve costs speed under heavy load.
- A new GPU overclock is undone after 15 seconds unless you press Keep. Lower clocks and speed limits don't need that.
- If the temperature sensors stop answering, or a fan stops accepting speeds, the laptop gets its fans back.
- While the laptop sleeps, it controls its own fans.
- A small helper process watches TuneDeck. If TuneDeck crashes, freezes or is ended in Task Manager, the helper restores the original settings.
- After a crash or a power cut, your profile comes back without its GPU overclock until you say yes to it again.

## Install

1. Download `TuneDeck.exe` from [Releases](../../releases).
2. Put it in a folder of its own. It keeps its settings next to itself.
3. Run it. If a program that interferes is running, TuneDeck offers to close it.

The program isn't signed, so Windows may warn you the first time. You can also [build it yourself](#build-and-test).

## Good to know

- GPU settings need administrator rights and an NVIDIA GPU, and switching off services needs your permission once. The rest needs neither.
- Some ASUS models accept a whole fan curve. Others, like the FX516PM, only accept a speed, so TuneDeck follows the curve itself while it runs. Only the second kind has been tried on a real laptop.
- Not included: power limits in watts, and CPU voltage (undervolting).

## Updates

Once a day it asks GitHub whether there is a newer version, and shows a small window if there is. You choose: update now, later, or skip that version. Nothing is downloaded before you say yes, the download is checked, and nothing about you or your PC is sent. It waits while a full-screen game is running. You can switch it off in Settings.

## Build and test

Needs only Windows 10 or 11: `build.ps1` uses the C# compiler that comes with Windows.

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

`TuneDeck.exe --demo` runs on a simulated laptop and changes nothing real. The tests use the same simulation:

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1 -Out .\test.exe -Extra .\SelfTest.cs
.\test.exe test-output
```

The results are written to `test-output\result.txt`. They include thousands of random actions with random hardware failures. Add `engine`, `random`, `window`, `lights`, `dots` or `monkey` to run only one part. `keys` tries a real hotkey and mutes the real microphones for a moment.

`tools\crash.ps1` starts the demo, then kills it, ends it with everything it started, or freezes it, and checks that everything is put back.
