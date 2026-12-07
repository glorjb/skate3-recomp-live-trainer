# Skate 3 Recompiled+ External Live Trainer

A standalone, reversible, external Windows desktop trainer built specifically for **Skate 3 Recompiled+ (TU3)** offline Free Skate.

## Quick Start
1. Launch **Skate 3 Recompiled+** (`skate3.exe`) and enter **offline Free Skate** on your skateboard.
2. Double-click **`Launch_Skate3_Live_Trainer.bat`** (or run `dist\Skate3LiveTrainer.exe` directly — no administrator privileges required).
3. Wait for the sidebar indicator to turn lime green (`CONNECTED (PID ...)`).
4. Use the **Dashboard** or **Speed** tab to select a speed multiplier (`0.5x` – `5x` or custom `0.1x` – `10x`) and skate normally!
5. Click **Restore All Vanilla (F9)** or close the trainer window to automatically restore all modified memory ranges back to stock values.

---

## Why Previous Trainers Failed (Reverse Engineering Summary)

1. **Attempt C (writing `body + 0x50`)**: `body + 0x50` is only an aggregated read-only velocity snapshot overwritten on every physics tick. The authoritative skater + skateboard velocity lives in a contiguous **8-particle physics array** pointed to by `[body + 0xDC]` (stride `0xB0`, position at `+0x10`, linear velocity at `+0x20`).
2. **Attempt A & D (writing `physics_push` alone)**:
   - First, the local skater physics component caches its own copy of the push caps at **`[component + 0x74C]`** (`+0x00 = 8.0`, `+0x10 = 8.5`). Updating `physics_push/default` alone leaves `[component + 0x74C]` stuck at `8.5 m/s`.
   - Second, `physics_surfaces` (`smooth`, `slippery`, `rough`) defines a `FrictionVsSpeedNew` curve that ramps rolling drag from `0.0` (up to `8.1 m/s`) to `0.60–1.20` above `12.8 m/s`, acting as a rolling-friction wall.
   - Third, the game's internal push-impulse curve tapers off at higher speeds.

### How This Trainer Solves It (Zero Clock / FPS / Timestep Changes)
- Scales `physics_push`, `[component + 0x74C]` local cache, active `physics_mode` push DV (`+0x30/+0x34/+0x38`), and `physics_surfaces` `FrictionVsSpeedNew` speed axis (`X[0..7]` and `xmax`) relative to `bin_base = push_rec - 0xC8178`.
- Runs a **100 Hz authoritative 8-particle push amplifier** on `[body + 0xDC] + i*0xB0 + 0x20` that only engages while grounded on the board (`state 100/103`) and accelerating forward—leaving standing still, steering, braking (`state 101`), jumping (`state 200/201`), grinding, and global game speed completely untouched.

---

## Feature Validation Matrix

| Category | Feature | Status | Mechanism |
|---|---|---|---|
| **Speed** | Skating Speed Multiplier (`0.1x–10x`, presets) | **Verified Working** | Push caps + `[comp+0x74C]` + `FrictionVsSpeedNew` + 8-particle push amplifier |
| **Speed** | Push Accel / Rolling Friction / Momentum Retention | **Verified Working** | `physics_mode` DV + `FrictionVsSpeedNew` Y-scale + 8-particle coast assist |
| **Speed** | Continuous Accel / Max Speed Limiter / Instant Boost | **Verified Working** | 8 authoritative physics particle nodes (`[body+0xDC]`) |
| **Speed** | Live World-Displacement Speedometer (`km/h`) & Peak | **Verified Working** | `holder + 0x70` `ds/dt` over 200 ms rolling window |
| **Physics** | World Gravity Multiplier | **Verified Working** | `[0x83085428] + 0x24` (`-9.8` stock) |
| **Physics** | Ollie Height / Mega Ollie | **Verified Working** | Active `physics_mode` jump height fields |
| **Physics** | Spin Speed / Grind Friction / Pump / Run Speed | **Verified Working** | Verified `skatercollections.bin` layout offsets |
| **Physics** | No Fall Damage / No Bail / Infinite Air Timer / Landing Assist | **Verified Working** | `physics_wipeout`, `actor+0x770` latch, `state+0x2C`, `physics_surfaces`/`airstates` |
| **Hall of Meat** | Trigger HoM / Launch Ragdoll / Infinite HoM / Gravity / Control / Skate 2 Ragdoll | **Verified Working** | `actor+0x770`, 8-particle impulse, `physics_wipeout` & `physics_wipeout_control` |
| **Movement** | Multi-Slot Session Markers / Teleport / Instant Stop / Jump Impulse | **Verified Working** | 8-particle position/velocity + `holder + 0x70` |
| **Movement** | Fly Mode (Arrow keys + Space/Ctrl) | **Experimental** | Zero gravity + direct 8-particle velocity control |
| **Overlay** | Real-Time Xbox/PlayStation Controller Overlay + Flickit Trail + Input History | **Verified Working** | Native `xinput1_4.dll` poller + detachable transparent window |
| **Camera** | FOV / Free Cam / Camera Shake / HUD Toggle | **Host-Managed** | Handled natively by Recompiled+ `RB + Start` menu (`settings.toml` cvars) |

---

## Global Hotkeys
- **F5** — Instant Board Boost
- **F6** — Instant Stop / Reset Velocity
- **F7** — Vertical Jump Impulse
- **F8** — Trigger Hall of Meat / Ragdoll
- **F9** — Restore All Vanilla Values

---

## Troubleshooting
- **Shows "Attached — waiting for offline Free Skate physics..."**: Make sure you are past the main menu and standing/skating in offline Free Skate (not a loading screen).
- **Game restarted**: The trainer automatically detects when `skate3.exe` closes, clears stale pointers, and reattaches automatically when you relaunch.
- **Want to verify without GUI**: Run `python test_speed_live.py measure --seconds 8` or `python test_speed_live.py speed 3.0 --seconds 15` from `Skate3_Live_Trainer\`.
- **Something feels stuck after a crash**: Simply restart `skate3.exe` — this trainer never modifies `skate3.exe` or any game files on disk.
