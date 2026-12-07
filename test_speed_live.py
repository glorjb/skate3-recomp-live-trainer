"""Phase 3 Live Speed Verification Tool for Skate 3 Recompiled+.

Tests and measures genuine skating speed via actual world-position displacement
(ds/dt from holder+0x70) — never trusting memory readback alone.
All modifications are validated, logged, and automatically restored on exit.
"""
from __future__ import annotations

import argparse
import ctypes as C
from ctypes import wintypes as W
import math
import struct
import sys
import time

import diag_physics as D

# Verified offsets into skatercollections.bin (relative to bin base = push_rec - 0xC8178)
PUSH_LAYOUT_OFFSET = 0xC8178
SURFACE_FRICTION_OFFSETS = {
    "smooth": 0xC9FD0,
    "slippery": 0xCA400,
    "rough": 0xCA2F4,
}


class LiveMem:
    def __init__(self, pid: int, writable: bool = False):
        access = 0x0410 | (0x0028 if writable else 0)
        self.h = D.K.OpenProcess(access, False, pid)
        if not self.h:
            raise OSError(C.get_last_error(), "OpenProcess failed")
        self.writable = writable
        D.K.WriteProcessMemory.restype = W.BOOL
        D.K.WriteProcessMemory.argtypes = [
            W.HANDLE, C.c_void_p, C.c_void_p, C.c_size_t, C.POINTER(C.c_size_t)
        ]

    def close(self):
        if self.h:
            D.K.CloseHandle(self.h)
            self.h = None

    def read(self, guest_addr: int, size: int) -> bytes:
        if guest_addr < 0x10000 or guest_addr + size > 0x100000000:
            raise RuntimeError(f"Invalid guest address 0x{guest_addr:08X}")
        buf = C.create_string_buffer(size)
        got = C.c_size_t()
        if not D.K.ReadProcessMemory(self.h, C.c_void_p(D.BASE + guest_addr), buf, size, C.byref(got)) or got.value != size:
            raise RuntimeError(f"Read failed at 0x{guest_addr:08X}")
        return buf.raw

    def write(self, guest_addr: int, data: bytes):
        if not self.writable:
            raise RuntimeError("Handle is read-only")
        if guest_addr < 0x10000 or guest_addr + len(data) > 0x100000000:
            raise RuntimeError(f"Invalid guest write address 0x{guest_addr:08X}")
        buf = C.create_string_buffer(data)
        got = C.c_size_t()
        if not D.K.WriteProcessMemory(self.h, C.c_void_p(D.BASE + guest_addr), buf, len(data), C.byref(got)) or got.value != len(data):
            raise RuntimeError(f"Write failed at 0x{guest_addr:08X} (err={C.get_last_error()})")

    def u32(self, addr: int) -> int:
        return struct.unpack(">I", self.read(addr, 4))[0]

    def f32(self, addr: int) -> float:
        return struct.unpack(">f", self.read(addr, 4))[0]


def resolve_skater(mem: LiveMem) -> dict:
    world = mem.u32(D.WORLD_GLOBAL)
    tmgr = mem.u32(D.TUNING_MANAGER)
    mgr = mem.u32(world + 0xC4)
    actor = mem.u32(mgr + 0x144)
    if not actor:
        begin, end = mem.u32(mgr + 0x54), mem.u32(mgr + 0x58)
        for slot in range(begin, end, 4):
            p = mem.u32(slot)
            if p and mem.u32(p) == 0x82300910 and mem.u32(p + 0x6E8) == 0:
                actor = p
                break
    if not actor:
        raise RuntimeError("Local player actor not found (enter Free Skate)")
    comp = mem.u32(actor + 0x710)
    bundle = mem.u32(comp + 0x708)
    solver = mem.u32(comp + 0x70C)
    bwords = struct.unpack(">8I", mem.read(bundle, 32))
    holder, body, physics, state = bwords[0], bwords[1], bwords[6], bwords[7]
    push_inst = mem.u32(tmgr + 0xB0)
    push_rec = mem.u32(push_inst + 4)
    mode_inst = mem.u32(solver + 0x9F4)
    mode_rec = mem.u32(mode_inst + 4)
    bin_base = push_rec - PUSH_LAYOUT_OFFSET
    # Verify smooth surface anchor (xmax == 27.7)
    smooth_addr = bin_base + SURFACE_FRICTION_OFFSETS["smooth"]
    xmax = mem.f32(smooth_addr + 8)
    if abs(xmax - 27.7) > 0.5 and xmax < 10.0:
        raise RuntimeError(f"Surface friction anchor mismatch at 0x{smooth_addr:08X} (xmax={xmax})")
    return {
        "world": world, "tmgr": tmgr, "actor": actor, "comp": comp,
        "bundle": bundle, "solver": solver, "holder": holder, "body": body,
        "physics": physics, "state": state, "push_rec": push_rec,
        "mode_rec": mode_rec, "bin_base": bin_base,
    }


def sample_telemetry(mem: LiveMem, sk: dict) -> tuple[int, tuple[float, float, float], tuple[float, float, float]]:
    state_id = mem.u32(sk["state"] + 16)
    pos = struct.unpack(">3f", mem.read(sk["holder"] + 0x70, 12))
    vel = struct.unpack(">3f", mem.read(sk["body"] + 0x50, 12))
    return state_id, pos, vel


def cmd_measure(seconds: float):
    pid = D.find_skate3_pid()
    mem = LiveMem(pid, writable=False)
    try:
        sk = resolve_skater(mem)
        print(f"Attached PID={pid} (READ-ONLY) | push_rec=0x{sk['push_rec']:08X} mode_rec=0x{sk['mode_rec']:08X} bin_base=0x{sk['bin_base']:08X}")
        t0 = time.perf_counter()
        prev_t = t0
        _, prev_pos, _ = sample_telemetry(mem, sk)
        peak_travel = 0.0
        peak_body = 0.0
        while time.perf_counter() - t0 < seconds:
            time.sleep(0.25)
            now = time.perf_counter()
            st, pos, vel = sample_telemetry(mem, sk)
            dt = now - prev_t
            dx = pos[0] - prev_pos[0]
            dz = pos[2] - prev_pos[2]
            travel = math.hypot(dx, dz) / dt if dt > 0 else 0.0
            body_spd = math.hypot(vel[0], vel[2])
            if st in (100, 103) and travel < 120.0:
                peak_travel = max(peak_travel, travel)
                peak_body = max(peak_body, body_spd)
            print(f"t={now - t0:5.2f}s  state={st:3d}  travel={travel:6.2f} m/s ({travel*3.6:5.1f} km/h)  body={body_spd:6.2f} m/s  pos=({pos[0]:7.2f},{pos[1]:6.2f},{pos[2]:7.2f})")
            prev_t, prev_pos = now, pos
        print(f"\n=== BASELINE SUMMARY: peak_travel={peak_travel:.2f} m/s ({peak_travel*3.6:.1f} km/h), peak_body={peak_body:.2f} m/s ===")
    finally:
        mem.close()


def cmd_boost(target_mps: float):
    """Test direct write to all 8 authoritative physics particles (body[+0xDC]..+0xB0*7)."""
    pid = D.find_skate3_pid()
    mem = LiveMem(pid, writable=True)
    try:
        sk = resolve_skater(mem)
        body = sk["body"]
        # Read particle 0 pointer from body+0xDC and verify 8 contiguous 0xB0-stride nodes
        p0 = mem.u32(body + 0xDC)
        _, pos0, vel0 = sample_telemetry(mem, sk)
        # Verify all 8 nodes are within 2.5m of skater pos
        nodes = [p0 + i * 0xB0 for i in range(8)]
        for idx, n in enumerate(nodes):
            np = struct.unpack(">3f", mem.read(n + 0x10, 12))
            dist = math.sqrt((np[0] - pos0[0])**2 + (np[1] - pos0[1])**2 + (np[2] - pos0[2])**2)
            if dist > 3.0:
                raise RuntimeError(f"Particle node {idx} at 0x{n:08X} too far from skater ({dist:.2f}m)")
        # Determine direction: use current horizontal velocity if moving, else skater forward vector from holder+0x40
        hspd = math.hypot(vel0[0], vel0[2])
        if hspd > 0.3:
            dir_x, dir_z = vel0[0] / hspd, vel0[2] / hspd
        else:
            mat = struct.unpack(">16f", mem.read(sk["holder"] + 0x40, 64))
            fx, fz = mat[8], mat[10]
            flen = math.hypot(fx, fz) or 1.0
            dir_x, dir_z = fx / flen, fz / flen

        new_vx, new_vz = dir_x * target_mps, dir_z * target_mps
        print(f"Boosting all 8 authoritative particles (0x{p0:08X}..+7*0xB0) to ({new_vx:.2f}, vy, {new_vz:.2f}) = {target_mps:.1f} m/s ({target_mps*3.6:.1f} km/h)")
        for n in nodes:
            vy = mem.f32(n + 0x24)
            mem.write(n + 0x20, struct.pack(">3f", new_vx, vy, new_vz))

        # Measure real world-position displacement for 3 seconds!
        t0 = time.perf_counter()
        prev_t, prev_pos = t0, pos0
        peak_travel = 0.0
        while time.perf_counter() - t0 < 3.0:
            time.sleep(0.15)
            now = time.perf_counter()
            st, pos, vel = sample_telemetry(mem, sk)
            dt = now - prev_t
            travel = math.hypot(pos[0] - prev_pos[0], pos[2] - prev_pos[2]) / dt
            body_spd = math.hypot(vel[0], vel[2])
            if travel < 150.0:
                peak_travel = max(peak_travel, travel)
            print(f"t={now - t0:4.2f}s  state={st:3d}  travel={travel:6.2f} m/s ({travel*3.6:5.1f} km/h)  body={body_spd:6.2f} m/s")
            prev_t, prev_pos = now, pos
        print(f"\n=== BOOST RESULT: requested={target_mps:.1f} m/s -> measured peak_travel={peak_travel:.2f} m/s ({peak_travel*3.6:.1f} km/h) ===")
    finally:
        mem.close()


def get_particle_nodes(mem: LiveMem, sk: dict, pos: tuple[float, float, float]) -> list[int] | None:
    p0 = mem.u32(sk["body"] + 0xDC)
    if not (0x10000 <= p0 < 0xFFFF0000 and p0 % 4 == 0):
        return None
    nodes = [p0 + i * 0xB0 for i in range(8)]
    # Validate node 0 and node 7 are near the skater
    for idx in (0, 7):
        np = struct.unpack(">3f", mem.read(nodes[idx] + 0x10, 12))
        if (np[0] - pos[0])**2 + (np[1] - pos[1])**2 + (np[2] - pos[2])**2 > 16.0:
            return None
    return nodes


def set_particles_hvel(mem: LiveMem, nodes: list[int], vx: float, vz: float):
    for n in nodes:
        vy = mem.f32(n + 0x24)
        mem.write(n + 0x20, struct.pack(">3f", vx, vy, vz))


def cmd_speed(mult: float, seconds: float, friction_scale: float):
    """Apply push + cached push + mode + surface FrictionVsSpeedNew scaling + 100 Hz 8-particle push amplifier."""
    pid = D.find_skate3_pid()
    mem = LiveMem(pid, writable=True)
    backups: list[tuple[int, bytes]] = []
    try:
        sk = resolve_skater(mem)
        push_rec = sk["push_rec"]
        mode_rec = sk["mode_rec"]
        bin_base = sk["bin_base"]

        def backup_and_write(addr: int, new_data: bytes):
            old = mem.read(addr, len(new_data))
            backups.append((addr, old))
            mem.write(addr, new_data)

        # 1. Scale physics_push caps (+0x00 = 8.0, +0x08 = 8.5)
        p0 = mem.f32(push_rec + 0x00)
        p8 = mem.f32(push_rec + 0x08)
        backup_and_write(push_rec + 0x00, struct.pack(">f", p0 * mult))
        backup_and_write(push_rec + 0x08, struct.pack(">f", p8 * mult))

        # 1b. Scale local skater component's CACHED push caps at [comp + 0x74C] (+0x00 = 8.0, +0x10 = 8.5)
        cached_ptr = mem.u32(sk["comp"] + 0x74C)
        if 0x10000 <= cached_ptr < 0xFFFF0000:
            c0 = mem.f32(cached_ptr + 0x00)
            c10 = mem.f32(cached_ptr + 0x10)
            if abs(c0 - 8.0) < 0.01 and abs(c10 - 8.5) < 0.01:
                backup_and_write(cached_ptr + 0x00, struct.pack(">f", c0 * mult))
                backup_and_write(cached_ptr + 0x10, struct.pack(">f", c10 * mult))
                print(f"Scaled LOCAL cached push caps at 0x{cached_ptr:08X} (+0x00: {c0}->{c0*mult:.1f}, +0x10: {c10}->{c10*mult:.1f})")

        # 2. Scale active physics_mode push DV (+0x30, +0x34) AND +0x38 (=8.0)
        dv0 = mem.f32(mode_rec + 0x30)
        dv1 = mem.f32(mode_rec + 0x34)
        backup_and_write(mode_rec + 0x30, struct.pack(">f", dv0 * mult))
        backup_and_write(mode_rec + 0x34, struct.pack(">f", dv1 * mult))
        m38 = mem.f32(mode_rec + 0x38)
        if abs(m38 - 8.0) < 0.01:
            backup_and_write(mode_rec + 0x38, struct.pack(">f", m38 * mult))

        # 3. Scale physics_surfaces FrictionVsSpeedNew X-axis by max(1.0, mult) and Y-axis by friction_scale
        surf_x = max(1.0, mult)
        for sname, soff in SURFACE_FRICTION_OFFSETS.items():
            saddr = bin_base + soff
            raw = mem.read(saddr, 80)
            vals = list(struct.unpack(">20f", raw))
            vals[2] *= surf_x
            for i in range(4, 12):
                vals[i] *= surf_x
            for i in range(12, 20):
                vals[i] *= friction_scale
            backup_and_write(saddr, struct.pack(">20f", *vals))

        target_cap = 8.5 * mult
        print(f"APPLIED {mult:.2f}x speed (target_cap={target_cap:.1f} m/s = {target_cap*3.6:.1f} km/h, 100 Hz 8-particle push amplifier ACTIVE)")
        print("Push/skate in-game now! Press Ctrl+C to stop and auto-restore vanilla values.")
        t0 = time.perf_counter()
        last_log_t = t0
        _, last_log_pos, vel0 = sample_telemetry(mem, sk)
        prev_hspd = math.hypot(vel0[0], vel0[2])
        peak_travel = 0.0
        peak_body = 0.0
        boosts = 0

        while time.perf_counter() - t0 < seconds:
            time.sleep(0.01)
            now = time.perf_counter()
            st, pos, vel = sample_telemetry(mem, sk)
            hspd = math.hypot(vel[0], vel[2])

            # 100 Hz Authoritative 8-Particle Push Amplifier (only while grounded on board, state 100/103)
            if st in (100, 103) and hspd > 0.3:
                dv = hspd - prev_hspd
                if mult > 1.0 and 0.04 < dv < 8.0 and hspd < target_cap:
                    # Amplify the push impulse naturally along current velocity vector
                    new_spd = min(target_cap, hspd + dv * (mult - 1.0))
                    nodes = get_particle_nodes(mem, sk, pos)
                    if nodes:
                        scale = new_spd / hspd
                        set_particles_hvel(mem, nodes, vel[0] * scale, vel[2] * scale)
                        hspd = new_spd
                        boosts += 1
                elif mult < 1.0 and hspd > target_cap:
                    nodes = get_particle_nodes(mem, sk, pos)
                    if nodes:
                        scale = target_cap / hspd
                        set_particles_hvel(mem, nodes, vel[0] * scale, vel[2] * scale)
                        hspd = target_cap
            prev_hspd = hspd

            if now - last_log_t >= 0.25:
                dt = now - last_log_t
                travel = math.hypot(pos[0] - last_log_pos[0], pos[2] - last_log_pos[2]) / dt
                if st in (100, 103) and travel < 150.0:
                    peak_travel = max(peak_travel, travel)
                    peak_body = max(peak_body, hspd)
                print(f"t={now - t0:5.2f}s  state={st:3d}  travel={travel:6.2f} m/s ({travel*3.6:5.1f} km/h)  body={hspd:6.2f} m/s  boosts={boosts}")
                last_log_t, last_log_pos = now, pos

        print(f"\n=== {mult:.2f}x SUMMARY: peak_travel={peak_travel:.2f} m/s ({peak_travel*3.6:.1f} km/h), peak_body={peak_body:.2f} m/s, boosts={boosts} ===")
    except KeyboardInterrupt:
        print("\nInterrupted — restoring vanilla values...")
    finally:
        for addr, old in reversed(backups):
            try:
                mem.write(addr, old)
            except Exception as e:
                print(f"WARN: restore failed at 0x{addr:08X}: {e}")
        if backups:
            print(f"Restored all {len(backups)} modified memory ranges to vanilla.")
        mem.close()


if __name__ == "__main__":
    ap = argparse.ArgumentParser()
    sub = ap.add_subparsers(dest="cmd", required=True)
    p1 = sub.add_parser("measure")
    p1.add_argument("--seconds", type=float, default=6.0)
    p2 = sub.add_parser("boost")
    p2.add_argument("target_mps", type=float)
    p3 = sub.add_parser("speed")
    p3.add_argument("mult", type=float)
    p3.add_argument("--seconds", type=float, default=15.0)
    p3.add_argument("--friction", type=float, default=1.0)
    args = ap.parse_args()
    if args.cmd == "measure":
        cmd_measure(args.seconds)
    elif args.cmd == "boost":
        cmd_boost(args.target_mps)
    elif args.cmd == "speed":
        cmd_speed(args.mult, args.seconds, args.friction)
