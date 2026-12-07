"""Deep read-only inspection of Skate 3 physics_mode presets, physics_surfaces,
and live skater physics objects (body, physics, solver, Havok rigid body velocity).
"""
from __future__ import annotations

import math
import struct
import time
import diag_physics as D


def inspect_vault_tables():
    wanted = {
        "data/db/skaterschema.vlt", "data/db/skaterschema.bin",
        "data/db/skatercollections.vlt", "data/db/skatercollections.bin",
    }
    files = D.read_big(D.GAME_ROOT / "data/big/db.big", wanted)
    sv = bytearray(files["data/db/skaterschema.vlt"])
    sb = bytearray(files["data/db/skaterschema.bin"])
    cv = bytearray(files["data/db/skatercollections.vlt"])
    cb = bytearray(files["data/db/skatercollections.bin"])
    sexp, _, _ = D.load_vault(sv, sb)
    cexp, _, _ = D.load_vault(cv, cb)

    classes = {}
    for key, kind, size, at in sexp:
        if kind != 0x2A7895AC4A876152:
            continue
        ck = D.u64(sv, at)
        cnt = D.u32(sv, at + 12)
        defs = D.u32(sv, at + 16)
        classes[ck] = [
            (D.u64(sb, defs + i * 24), D.u64(sb, defs + i * 24 + 8),
             D.u16(sb, defs + i * 24 + 16), D.u16(sb, defs + i * 24 + 18), sb[defs + i * 24 + 22])
            for i in range(cnt)
        ]

    cols = {}
    for key, kind, size, at in cexp:
        if kind != 0xAD303B8F42B3307E:
            continue
        cols[(D.u64(cv, at + 8), D.u64(cv, at))] = (
            D.u32(cv, at + 40), at + 48 + D.u16(cv, at + 38) * 8, D.u32(cv, at + 32)
        )

    FT, BT = D.hash64("EA::Reflection::Float"), D.hash64("EA::Reflection::Bool")
    pm = D.hash64("physics_mode")
    names = ["default", "easy", "normal", "hardcore", "motorized", "test"]
    print("=== physics_mode comparison ===")
    hdr = f"{'Off':5s} {'Field':26s} " + " ".join(f"{n:>10s}" for n in names)
    print(hdr)
    for fkey, ftype, foff, fsize, fflags in sorted(classes[pm], key=lambda x: x[2]):
        if not (fflags & 2):
            continue
        vals = []
        for n in names:
            lay = cols[(pm, D.hash64(n))][0]
            if ftype == FT:
                vals.append(f"{D.f32(cb, lay + foff):10.4g}")
            elif ftype == BT:
                vals.append(f"{str(bool(cb[lay + foff])):>10s}")
            else:
                vals.append(f"{'-':>10s}")
        print(f"+0x{foff:02X} {D.fmt_hash(fkey):26s} " + " ".join(vals))

    # Print physics_surfaces smooth/slippery/rough FrictionVsSpeedNew
    ps = D.hash64("physics_surfaces")
    print("\n=== physics_surfaces collections ===")
    s_cols = [(k, v) for (c, k), v in cols.items() if c == ps]
    print("Collections:", [D.fmt_hash(k) for k, _ in s_cols])
    for fkey, ftype, foff, fsize, fflags in sorted(classes.get(ps, []), key=lambda x: x[2]):
        if not (fflags & 2):
            continue
        print(f"  LAYOUT +0x{foff:03X} ({fsize:3d}B) {D.fmt_hash(fkey):30s} [{D.fmt_hash(ftype)}]")
    # Show smooth FrictionVsSpeedNew graph (80B = 4 header floats + 8 x + 8 y)
    smooth_lay = cols.get((ps, D.hash64("smooth")), (0, 0, 0))[0]
    if smooth_lay:
        for fkey, ftype, foff, fsize, fflags in classes[ps]:
            if fkey == D.hash64("FrictionVsSpeedNew") and (fflags & 2):
                g = struct.unpack_from(">20f", cb, smooth_lay + foff)
                print(f"\nsmooth FrictionVsSpeedNew (layout+0x{foff:X}, bin+0x{smooth_lay+foff:X}):")
                print(f"  bounds: xmin={g[0]:.3g} ymin={g[1]:.3g} xmax={g[2]:.3g} ymax={g[3]:.3g}")
                print(f"  X (speed):   {[round(x, 3) for x in g[4:12]]}")
                print(f"  Y (frict):   {[round(y, 4) for y in g[12:20]]}")


def inspect_live_velocity_copies():
    print("\n=== Live velocity & Havok rigid body search ===")
    pid = D.find_skate3_pid()
    mem = D.ReadOnlyMem(pid)
    try:
        world = mem.u32(D.WORLD_GLOBAL)
        mgr = mem.u32(world + 0xC4)
        actor = mem.u32(mgr + 0x144)
        if not actor:
            begin, end = mem.u32(mgr + 0x54), mem.u32(mgr + 0x58)
            for slot in range(begin, end, 4):
                p = mem.u32(slot)
                if p and mem.u32(p) == 0x82300910 and mem.u32(p + 0x6E8) == 0:
                    actor = p
                    break
        comp = mem.u32(actor + 0x710)
        bundle = mem.u32(comp + 0x708)
        solver = mem.u32(comp + 0x70C)
        bwords = struct.unpack(">8I", mem.read(bundle, 32))
        holder, body, physics, state = bwords[0], bwords[1], bwords[6], bwords[7]
        pos = struct.unpack(">3f", mem.read(holder + 0x70, 12))
        vel = struct.unpack(">3f", mem.read(body + 0x50, 12))
        spd = math.hypot(vel[0], vel[2])
        print(f"holder=0x{holder:08X} body=0x{body:08X} physics=0x{physics:08X} solver=0x{solver:08X} state=0x{state:08X}")
        print(f"pos=({pos[0]:.3f}, {pos[1]:.3f}, {pos[2]:.3f}) vel=({vel[0]:.3f}, {vel[1]:.3f}, {vel[2]:.3f}) hspeed={spd:.3f}")

        # Inspect pointers inside bundle (first 0x80 bytes)
        raw_b = mem.read(bundle, 0x80)
        print("\nbundle[0x00..0x7F]:")
        for off in range(0, 0x80, 4):
            w = D.u32(raw_b, off)
            if w:
                print(f"  bundle+0x{off:02X}: 0x{w:08X}")

        # Inspect body[0x00..0x200] for pointers (like Havok hkpRigidBody*) and vectors
        raw_body = mem.read(body, 0x200)
        print("\nbody[0x00..0x1FF] non-zero pointers (0x30000000..0x5FFFFFFF) or vtables (0x82..):")
        for off in range(0, 0x200, 4):
            w = D.u32(raw_body, off)
            if (0x30000000 <= w < 0x60000000) or (0x82000000 <= w < 0x83200000):
                print(f"  body+0x{off:03X}: 0x{w:08X}")

        # Search for matching position (pos[0], pos[1], pos[2]) or velocity (vel[0], vel[1], vel[2])
        # inside body (0x400), physics (0x2000), solver (0x2000), component (0x1000), and 1-hop pointers from body/physics!
        def scan_vec(name: str, addr: int, size: int, target: tuple[float, float, float], label: str, eps=0.05):
            if math.hypot(target[0], target[2]) < 0.2 and label == "VEL":
                return
            data = mem.read(addr, size)
            if not data:
                return
            for off in range(0, len(data) - 12, 4):
                x, y, z = struct.unpack_from(">3f", data, off)
                if (abs(x - target[0]) < eps and abs(y - target[1]) < eps and abs(z - target[2]) < eps):
                    print(f"  MATCH {label} at {name}+0x{off:04X} (0x{addr+off:08X}): ({x:.3f}, {y:.3f}, {z:.3f})")

        print("\nScanning core structs for POS / VEL matches:")
        for name, addr, sz in [("holder", holder, 0x200), ("body", body, 0x800), ("physics", physics, 0x2000), ("solver", solver, 0x2000), ("comp", comp, 0x1000)]:
            scan_vec(name, addr, sz, pos, "POS", eps=0.1)
            scan_vec(name, addr, sz, vel, "VEL", eps=0.1)

        # Also check 1-hop pointers from body (Havok hkpRigidBody is usually pointed to from body or physics!)
        print("\nScanning 1-hop pointers from body[0x00..0x200] for POS / VEL (Havok hkpRigidBody):")
        seen = {holder, body, physics, solver, comp}
        for off in range(0, 0x200, 4):
            p = D.u32(raw_body, off)
            if 0x30000000 <= p < 0x60000000 and (p % 4 == 0) and p not in seen:
                seen.add(p)
                scan_vec(f"body[+0x{off:02X}]", p, 0x400, pos, "POS", eps=0.2)
                scan_vec(f"body[+0x{off:02X}]", p, 0x400, vel, "VEL", eps=0.2)
    finally:
        mem.close()


if __name__ == "__main__":
    inspect_vault_tables()
    inspect_live_velocity_copies()
