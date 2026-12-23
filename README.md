# TuneDeck

Fan curves, CPU and GPU tuning for ASUS laptops, in one small program.

![TuneDeck on a simulated laptop](docs/tunedeck.png)

> **Early version, tested on one laptop only:** an ASUS TUF Dash F15 FX516PM with an RTX 3060. Changing clocks and fans is at your own risk.

## What it does

A profile holds everything together:

- the ASUS mode (Silent, Balanced, Turbo)
- a curve for each fan
- CPU boost, priority and speed limit
- GPU clock, memory and speed limit, up or down

Pick a profile to turn it on. Changes apply by themselves. **Off** puts your CPU and GPU settings back, sets the ASUS mode to Balanced, and lets the laptop run its own fans.

Profiles can also turn on when you plug in, go on battery, or start a program. The one you picked last comes back the next time TuneDeck starts.

## Safety

- The fans never go below a minimum that rises with temperature (25% at 75°C, 80% at 90°C, 100% at 95°C), whatever the curve says.
- New GPU clocks are undone after 15 seconds unless you press Keep.
- A GPU that stays at 90°C or more loses its overclock.
- If the temperature sensors stop answering, or the laptop stops accepting fan speeds, the laptop gets its fans back.
- A small helper process watches TuneDeck. If TuneDeck crashes or freezes, the helper restores the original settings.
- After a crash or a power cut, your profile comes back without its GPU clocks until you say yes to them again.

## Install

1. Download `TuneDeck.exe` from [Releases](../../releases).
2. Put it in a folder of its own. It keeps its settings next to itself.
3. Close G-Helper, Armoury Crate or ThrottleStop first. Two programs changing the same settings will fight.
4. Run it.

The program isn't signed, so Windows may warn you the first time. You can also [build it yourself](#build-and-test).

## Good to know

- Changing GPU clocks needs administrator rights and an NVIDIA GPU. The rest doesn't. TuneDeck offers a restart button when it needs them.
- Some ASUS models accept a whole fan curve. Others, like the FX516PM, only accept a speed, so TuneDeck follows the curve itself while it runs. Only the second kind has been tried on a real laptop.
- Not included: power limits in watts, and CPU voltage (undervolting).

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

The results are written to `test-output\result.txt`.
