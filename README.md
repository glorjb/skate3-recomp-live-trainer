# Skate 3 Recompiled+ External Live Trainer

<p align="center">
  <img src="docs/images/hero-ui-preview.svg" alt="Skate 3 Recompiled+ External Live Trainer Dashboard" width="900"/>
</p>

<p align="center">
  <strong>A standalone, reversible, external Windows trainer for Skate 3 Recompiled+ (TU3) offline Free Skate.</strong><br/>
  Genuine 0.1×–10× skating speed without touching game clock, FPS, timestep, or animation speed.
</p>

<p align="center">
  <a href="https://glorjb.github.io/skate3-recomp-live-trainer/"><strong>🌐 Live GitHub Page</strong></a> ·
  <a href="#features">Features</a> ·
  <a href="#how-it-works">How It Works</a> ·
  <a href="#quick-start">Quick Start</a> ·
  <a href="TRAINER_GUIDE.md">Full Guide</a>
</p>

---

## Features

- **Genuine Skating Speed Engine (Verified Working):**
  - Speed multiplier from **0.1× to 10.0×** with presets (`0.5x`, `1x Vanilla`, `1.5x`, `2x`, `3x`, `4x`, `5x`, `Custom`)
  - Adjustable **Push Acceleration**, **Rolling Friction**, **Momentum Retention**, **Continuous Acceleration**, **Max Speed Limiter**, and **Instant Board Boost (`F5`)**
  - Live world-position speedometer (`km/h` & `m/s`) and peak speed tracker
  - **Zero clock / FPS / timestep / animation speed modifications**
- **Right-Click Pin Lock (Cyan Tick):**
  - Right-click any modifier checkbox or slider to **pin** it with an electric cyan tick & `[PINNED]` badge
  - Pinned settings are **protected when you press Restore All Vanilla (`F9`)**, while still cleanly restoring all RAM when you exit the trainer
- **Physics & Tricks:**
  - World Gravity multiplier, Ollie Height & Mega Ollie, Spin Speed, Grind Friction, Pump Strength, Off-Board Run Speed, Automatic Landing Assist, No Fall Damage, No Bail, Infinite Air Timer
- **Hall of Meat & Ragdoll:**
  - Manual Hall of Meat / Ragdoll trigger (`F8`), Launch Ragdoll impulse, Infinite Hall of Meat Duration, Ragdoll Gravity, Directional Control & Spin Torque, Stiffness, Skate 2 Inverse-Mass Ragdoll
- **Movement & Exploration:**
  - Multiple Session Markers / Teleport slots (persisted to JSON), Instant Stop (`F6`), Vertical Jump Impulse (`F7`), Experimental Fly Mode
- **60 Hz DualSense / PlayStation & Xbox Controller Overlay:**
  - Supports **Xbox (XInput)** and **PlayStation DualSense / DualShock 4 (WinMM HID)** natively with zero extra drivers
  - Detachable, draggable, always-on-top transparent overlay with live analog sticks, glowing Flickit trick trail, triggers, buttons, and input history
- **Modern External WPF UI:**
  - Dark charcoal + lime-green design, smooth animated tab transitions, **Always on Top** mode, auto-attach / reattach after game restarts, JSON presets, and exportable diagnostic logs

<p align="center">
  <img src="docs/images/controller-overlay.svg" alt="DualSense & Xbox Live Controller Overlay" width="520"/>
</p>

---

## How It Works

<p align="center">
  <img src="docs/images/physics-pipeline.svg" alt="Skate 3 Recompiled+ Authoritative Physics Pipeline" width="880"/>
</p>

Previous external trainers failed for two reasons:
1. Writing `body + 0x50` only edited a read-only velocity snapshot overwritten on the next physics tick. The **authoritative physics velocity** lives in a contiguous **8-particle array** at `[body + 0xDC]` (stride `0xB0`, position `+0x10`, velocity `+0x20`).
2. Editing `physics_push/default` alone missed the skater component's **local cached push caps** at `[component + 0x74C]` (`+0x00 = 8.0`, `+0x10 = 8.5`) and the **`physics_surfaces` `FrictionVsSpeedNew`** rolling-friction wall above `12.8 m/s`.

This trainer resolves the TU3 pointer chain safely (no blind memory scanning, no code injection, no `skate3.exe` edits, no admin required), unlocks the cached caps and surface friction curve, and runs a 100 Hz push amplifier on the 8 authoritative particles while grounded on the board (`state 100/103`).

---

## Quick Start

### Build from Source (.NET 10 SDK on Windows x64)
```powershell
git clone https://github.com/glorjb/skate3-recomp-live-trainer.git
cd skate3-recomp-live-trainer
dotnet publish app\Skate3LiveTrainer.csproj -c Release -r win-x64 --self-contained false -o dist
.\Launch_Skate3_Live_Trainer.bat
```

### Global Hotkeys
| Hotkey | Action |
|---|---|
| **F5** | Instant Board Boost |
| **F6** | Instant Stop / Reset Velocity |
| **F7** | Vertical Jump Impulse |
| **F8** | Trigger Hall of Meat / Ragdoll |
| **F9** | Restore All Unpinned Settings to Vanilla |

### CLI Verification Tools
Read-only diagnostics and world-displacement speed testing scripts are included:
- `python diag_physics.py` — Read-only `db.big` schema parser + live pointer chain & tuning inspector
- `python test_speed_live.py measure --seconds 8` — Measure actual world-position speed (`holder + 0x70`)
- `python test_speed_live.py speed 3.0 --seconds 15` — Test 3× speed with automatic vanilla restoration

---

## Safety
- Intended for **offline single-player Free Skate** only.
- Never modifies `skate3.exe`, game assets, or save files.
- All runtime memory edits are backed up and automatically restored when you close the trainer.
