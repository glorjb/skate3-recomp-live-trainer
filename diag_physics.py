"""Read-only diagnostic tool for Skate 3 Recompiled+ physics and AttribSys vault.

Parses db.big (skaterschema + skatercollections), attaches read-only to skate3.exe,
verifies the live local skater pointer chain, locates the loaded AttribSys vault in
guest memory, and inspects all active physics tuning records (physics_push,
physics_mode, physics_surfaces, physics_speed_conservation, etc.).
"""
from __future__ import annotations

import ctypes as C
from ctypes import wintypes as W
import math
import os
from pathlib import Path
import struct
import sys

GAME_ROOT = Path(r"C:\Users\profe\OneDrive\Belgeler\Skate3Recomp-Plus-win-amd64\game")
BASE = 0x100000000
WORLD_GLOBAL = 0x830CFD94
TUNING_MANAGER = 0x830CFDA4
ZERO_BLOCK = 0x830D0850

# ---- EA AttribSys 64-bit hash (Bob Jenkins lookup2 64-bit variant) ----
M64 = 0xFFFFFFFFFFFFFFFF

def _rd64(b: bytes, pos: int, n: int) -> int:
    v = 0
    for i in range(n):
        v |= b[pos + i] << (8 * i)
    return v

def _mix(a: int, b: int, c: int) -> tuple[int, int, int]:
    a = (a - b - c) & M64; a ^= (c >> 43)
    b = (b - c - a) & M64; b ^= (a << 9) & M64
    c = (c - a - b) & M64; c ^= (b >> 8)
    a = (a - b - c) & M64; a ^= (c >> 38)
    b = (b - c - a) & M64; b ^= (a << 23) & M64
    c = (c - a - b) & M64; c ^= (b >> 5)
    a = (a - b - c) & M64; a ^= (c >> 35)
    b = (b - c - a) & M64; b ^= (a << 49) & M64
    c = (c - a - b) & M64; c ^= (b >> 11)
    a = (a - b - c) & M64; a ^= (c >> 12)
    b = (b - c - a) & M64; b ^= (a << 18) & M64
    c = (c - a - b) & M64; c ^= (b >> 22)
    return a, b, c

def hash64(s: str) -> int:
    data = s.encode("ascii")
    ln = len(data)
    if not ln:
        return 0
    a = b = 0xABCDEF0011223344
    c = 0x9E3779B97F4A7C13
    pos = 0
    while ln - pos >= 24:
        a = (a + _rd64(data, pos, 8)) & M64
        b = (b + _rd64(data, pos + 8, 8)) & M64
        c = (c + _rd64(data, pos + 16, 8)) & M64
        a, b, c = _mix(a, b, c)
        pos += 24
    tail = ln - pos
    a = (a + _rd64(data, pos, min(tail, 8))) & M64
    if tail > 8:
        b = (b + _rd64(data, pos + 8, min(tail - 8, 8))) & M64
    c = (c + ln + ((_rd64(data, pos + 16, tail - 16) << 8) if tail > 16 else 0)) & M64
    a, b, c = _mix(a, b, c)
    return c


def u16(b: bytes, at: int) -> int:
    return struct.unpack_from(">H", b, at)[0]


def u32(b: bytes, at: int) -> int:
    return struct.unpack_from(">I", b, at)[0]


def u64(b: bytes, at: int) -> int:
    return struct.unpack_from(">Q", b, at)[0]


def f32(b: bytes, at: int) -> float:
    return struct.unpack_from(">f", b, at)[0]


def refpack_decompress(src: bytes, expected: int) -> bytes:
    n = len(src)
    p = 0
    if n >= 2 and src[1] == 0xFB and src[0] in (0x10, 0x90):
        p = 6 if (src[0] & 0x80) else 5
    out = bytearray()
    while p < n:
        c = src[p]
        p += 1
        if c < 0x80:
            b1 = src[p]
            p += 1
            lit = c & 3
            if lit:
                out.extend(src[p : p + lit])
                p += lit
            dist = ((c & 0x60) << 3) + b1 + 1
            cnt = ((c >> 2) & 7) + 3
            for _ in range(cnt):
                out.append(out[-dist])
        elif c < 0xC0:
            b1, b2 = src[p], src[p + 1]
            p += 2
            lit = b1 >> 6
            if lit:
                out.extend(src[p : p + lit])
                p += lit
            dist = ((b1 & 0x3F) << 8) + b2 + 1
            cnt = (c & 0x3F) + 4
            for _ in range(cnt):
                out.append(out[-dist])
        elif c < 0xE0:
            b1, b2, b3 = src[p], src[p + 1], src[p + 2]
            p += 3
            lit = c & 3
            if lit:
                out.extend(src[p : p + lit])
                p += lit
            dist = ((c & 0x10) << 12) + (b1 << 8) + b2 + 1
            cnt = ((c & 0x0C) << 6) + b3 + 5
            for _ in range(cnt):
                out.append(out[-dist])
        elif c < 0xFC:
            lit = ((c & 0x1F) << 2) + 4
            out.extend(src[p : p + lit])
            p += lit
        else:
            lit = c & 3
            if lit:
                out.extend(src[p : p + lit])
                p += lit
            break
    if expected and len(out) != expected:
        raise ValueError(f"RefPack size mismatch: got {len(out)}, expected {expected}")
    return bytes(out)


def read_big(path: Path, wanted: set[str]) -> dict[str, bytes]:
    with open(path, "rb") as f:
        head = f.read(48)
        if u16(head, 0) != 0x4542 or u16(head, 2) != 3:
            raise ValueError("Not an EB BIG v3 archive")
        index_size = u32(head, 12)
        names_size = u32(head, 16)
        f.seek(0)
        meta = f.read(index_size + names_size)
        count = u32(meta, 4)
        flags = u16(meta, 8)
        shift = meta[10]
        name_rec = meta[20]
        dir_rec = meta[21]
        entry_size = 20 if (flags & 1) else 16
        entries = 48
        compression = entries + ((entry_size * count + 15) & ~15)
        names = index_size
        dirs = names + ((name_rec * count + 15) & ~15)
        directories = []
        at = dirs
        while at + dir_rec <= len(meta):
            raw = meta[at : at + dir_rec]
            z = raw.find(0)
            directories.append((raw[:z] if z >= 0 else raw).decode("latin1"))
            at += dir_rec
        out = {}
        for i in range(count):
            rec = names + i * name_rec
            d_idx = u16(meta, rec)
            raw_name = meta[rec + 2 : rec + name_rec]
            z = raw_name.find(0)
            name = (raw_name[:z] if z >= 0 else raw_name).decode("latin1")
            full = (
                f"{directories[d_idx]}/{name}"
                if d_idx < len(directories) and directories[d_idx] not in ("", ".")
                else name
            ).replace("\\", "/")
            if full not in wanted:
                continue
            e = entries + i * entry_size
            off = u32(meta, e) << shift
            stored = u32(meta, e + 4)
            unpacked = u32(meta, e + 8)
            if not unpacked:
                unpacked = stored
            if not stored:
                stored = unpacked
            method = meta[compression + i]
            f.seek(off)
            packed = f.read(stored)
            if method == 0:
                out[full] = packed
            elif method == 1:
                out[full] = refpack_decompress(packed, unpacked)
            else:
                raise ValueError(f"Unsupported compression {method} for {full}")
        return out


def load_vault(vlt: bytearray, bin_data: bytearray):
    PTRN = 0x5074724E
    EXPN = 0x4578704E
    ENDC = 0x456E6443
    exports = []
    bin_slots = set()
    vlt_slots = set()
    at = 0
    while at + 8 <= len(vlt):
        tag = u32(vlt, at)
        size = u32(vlt, at + 4)
        body = at + 8
        end = at + size
        if tag == PTRN:
            target = bin_data
            p = body
            while p + 16 <= end:
                off = u32(vlt, p)
                kind = u16(vlt, p + 4)
                index = u16(vlt, p + 6)
                dest = u64(vlt, p + 8) & 0xFFFFFFFF
                if kind == 0:
                    break
                if kind == 2:
                    target = vlt if index == 0 else bin_data
                elif kind in (1, 3):
                    struct.pack_into(">I", target, off, 0 if kind == 1 else dest)
                    slots = bin_slots if target is bin_data else vlt_slots
                    for k in range(4):
                        slots.add(off + k)
                p += 16
        elif tag == EXPN:
            cnt = u64(vlt, body)
            for i in range(cnt):
                e = body + 8 + i * 24
                exports.append((u64(vlt, e), u64(vlt, e + 8), u32(vlt, e + 16), u32(vlt, e + 20)))
        at = end
        if tag == ENDC:
            break
    return exports, bin_slots, vlt_slots


# ---- Read-only Windows process memory reader ----
K = C.WinDLL("kernel32", use_last_error=True)

class PROCESSENTRY32W(C.Structure):
    _fields_ = [
        ("dwSize", W.DWORD), ("cntUsage", W.DWORD), ("th32ProcessID", W.DWORD),
        ("th32DefaultHeapID", C.c_size_t), ("th32ModuleID", W.DWORD),
        ("cntThreads", W.DWORD), ("th32ParentProcessID", W.DWORD),
        ("pcPriClassBase", W.LONG), ("dwFlags", W.DWORD), ("szExeFile", W.WCHAR * 260),
    ]

K.CreateToolhelp32Snapshot.restype = W.HANDLE
K.CreateToolhelp32Snapshot.argtypes = [W.DWORD, W.DWORD]
K.Process32FirstW.restype = W.BOOL
K.Process32FirstW.argtypes = [W.HANDLE, C.POINTER(PROCESSENTRY32W)]
K.Process32NextW.restype = W.BOOL
K.Process32NextW.argtypes = [W.HANDLE, C.POINTER(PROCESSENTRY32W)]
K.CloseHandle.restype = W.BOOL
K.CloseHandle.argtypes = [W.HANDLE]
K.OpenProcess.restype = W.HANDLE
K.OpenProcess.argtypes = [W.DWORD, W.BOOL, W.DWORD]
K.ReadProcessMemory.restype = W.BOOL
K.ReadProcessMemory.argtypes = [W.HANDLE, C.c_void_p, C.c_void_p, C.c_size_t, C.POINTER(C.c_size_t)]


def find_skate3_pid() -> int:
    h = K.CreateToolhelp32Snapshot(2, 0)
    try:
        e = PROCESSENTRY32W()
        e.dwSize = C.sizeof(e)
        ok = K.Process32FirstW(h, C.byref(e))
        while ok:
            if e.szExeFile.casefold() == "skate3.exe":
                return e.th32ProcessID
            ok = K.Process32NextW(h, C.byref(e))
    finally:
        K.CloseHandle(h)
    raise RuntimeError("skate3.exe not running")


class ReadOnlyMem:
    def __init__(self, pid: int):
        # PROCESS_QUERY_INFORMATION (0x0400) | PROCESS_VM_READ (0x0010)
        self.h = K.OpenProcess(0x0410, False, pid)
        if not self.h:
            raise OSError(C.get_last_error(), "OpenProcess failed")

    def close(self):
        if self.h:
            K.CloseHandle(self.h)
            self.h = None

    def read(self, guest_addr: int, size: int) -> bytes | None:
        if guest_addr < 0x10000 or guest_addr + size > 0x100000000:
            return None
        buf = C.create_string_buffer(size)
        got = C.c_size_t()
        if not K.ReadProcessMemory(self.h, C.c_void_p(BASE + guest_addr), buf, size, C.byref(got)):
            return None
        return buf.raw[: got.value] if got.value == size else None

    def u32(self, addr: int) -> int | None:
        b = self.read(addr, 4)
        return struct.unpack(">I", b)[0] if b else None

    def f32(self, addr: int) -> float | None:
        b = self.read(addr, 4)
        return struct.unpack(">f", b)[0] if b else None


KNOWN_NAMES = [
    # Classes
    "physics_push", "physics_mode", "physics_surfaces", "physics_speed_conservation",
    "physics", "physics_grinds", "physics_wipeout", "physics_wipeout_control",
    "physics_biped", "physics_jump", "physics_airstates", "physics_bodyspin",
    "physics_reckoning", "physics_skeleton", "physics_footplantmanager",
    # Keys
    "default", "normal", "easy", "hardcore", "motorized", "test", "smooth", "slippery", "rough",
    # Fields in physics_push / physics_mode / physics_surfaces / physics
    "MaxPushableSpeed", "MaxPushDVStart", "MaxPushDVEnd", "MotorTopSpeed", "MotorEnabled",
    "AutoPushEnabled", "PumpEffectFactor", "JumpMinHeight", "JumpMaxHeight",
    "JumpHeightOverrideEnabled", "WorldGravity", "Gravity", "MaxGravityAcceleration",
    "GeneralAmount", "FrictionVsSpeedNew", "FrictionVsSpeed", "StraightenOut_Scalar",
    "MaxSpeed", "MaxBoardSpeed", "TopSpeed", "PushCooldown", "PushTime", "PushSpeed",
    "MaxPushSpeed", "PushForce", "PushAccel", "Drag", "AirDrag", "RollingFriction",
    "BoardFriction", "Friction", "LinearDamping", "Damping", "MaxVelocity",
    "MotorAccel", "MotorAcceleration", "MotorForce", "MotorSpeed", "MotorBrake",
    "MinPushSpeed", "PushDV", "PushDVStart", "PushDVEnd", "PushImpulse",
    "SpeedLimit", "TerminalVelocity", "MaxHorizontalSpeed", "MaxGroundSpeed",
    "EA::Reflection::Float", "EA::Reflection::Bool", "EA::Reflection::Int32", "EA::Reflection::UInt32",
]
HASH_TO_NAME = {hash64(n): n for n in KNOWN_NAMES}


def fmt_hash(h: int) -> str:
    return HASH_TO_NAME.get(h, f"#{h:016X}")


def main():
    print("=== 1. Parsing db.big schema & collections ===")
    wanted = {
        "data/db/skaterschema.vlt", "data/db/skaterschema.bin",
        "data/db/skatercollections.vlt", "data/db/skatercollections.bin",
    }
    files = read_big(GAME_ROOT / "data" / "big" / "db.big", wanted)
    sv = bytearray(files["data/db/skaterschema.vlt"])
    sb = bytearray(files["data/db/skaterschema.bin"])
    cv = bytearray(files["data/db/skatercollections.vlt"])
    cb = bytearray(files["data/db/skatercollections.bin"])

    schema_exp, _, _ = load_vault(sv, sb)
    col_exp, cb_slots, cv_slots = load_vault(cv, cb)

    CLASS_KIND = 0x2A7895AC4A876152
    COL_KIND = 0xAD303B8F42B3307E

    classes: dict[int, list[tuple[int, int, int, int, int]]] = {}
    for key, kind, size, at in schema_exp:
        if kind != CLASS_KIND:
            continue
        ckey = u64(sv, at)
        cnt = u32(sv, at + 12)
        defs = u32(sv, at + 16)
        flist = []
        for i in range(cnt):
            d = defs + i * 24
            flist.append((u64(sb, d), u64(sb, d + 8), u16(sb, d + 16), u16(sb, d + 18), sb[d + 22]))
        classes[ckey] = flist

    collections: dict[tuple[int, int], tuple[int, int, int]] = {}
    for key, kind, size, at in col_exp:
        if kind != COL_KIND:
            continue
        ckey = u64(cv, at)
        cls = u64(cv, at + 8)
        cnt = u32(cv, at + 32)
        typeslen = u16(cv, at + 38)
        layout = u32(cv, at + 40)
        entries = at + 48 + typeslen * 8
        collections[(cls, ckey)] = (layout, entries, cnt)

    FLOAT_TYPE = hash64("EA::Reflection::Float")
    BOOL_TYPE = hash64("EA::Reflection::Bool")
    INT_TYPE = hash64("EA::Reflection::Int32")
    UINT_TYPE = hash64("EA::Reflection::UInt32")

    for cname in ("physics_push", "physics_mode", "physics_speed_conservation"):
        ch = hash64(cname)
        flist = sorted(classes.get(ch, []), key=lambda x: (0 if (x[4] & 2) else 1, x[2]))
        print(f"\n--- Schema: {cname} ({len(flist)} fields) ---")
        # Find default or normal collection
        sample_cols = [(k, v) for (c, k), v in collections.items() if c == ch]
        print(f"  Collections: {[fmt_hash(k) for k, _ in sample_cols]}")
        # Show values for first collection (or 'normal' / 'default')
        chosen = None
        for k, v in sample_cols:
            if fmt_hash(k) in ("default", "normal"):
                chosen = (k, v)
                break
        if not chosen and sample_cols:
            chosen = sample_cols[0]
        if chosen:
            k, (layout, entries, cnt) = chosen
            print(f"  Sample collection: {fmt_hash(k)} (layout=0x{layout:X}, inline_entries={cnt})")
            for fkey, ftype, foff, fsize, fflags in flist:
                is_layout = bool(fflags & 2)
                tname = fmt_hash(ftype)
                val_str = ""
                if is_layout and layout:
                    pos = layout + foff
                    if ftype == FLOAT_TYPE and pos + 4 <= len(cb):
                        val_str = f" = {f32(cb, pos):.4g}"
                    elif ftype == BOOL_TYPE and pos + 1 <= len(cb):
                        val_str = f" = {bool(cb[pos])}"
                    elif ftype in (INT_TYPE, UINT_TYPE) and pos + 4 <= len(cb):
                        val_str = f" = {u32(cb, pos)}"
                print(f"    {'LAYOUT' if is_layout else 'INLINE'} +0x{foff:03X} ({fsize:2d}B) {fmt_hash(fkey):30s} [{tname}]{val_str}")

    print("\n=== 2. Attaching READ-ONLY to skate3.exe ===")
    pid = find_skate3_pid()
    print(f"Found skate3.exe PID={pid}")
    mem = ReadOnlyMem(pid)
    try:
        world = mem.u32(WORLD_GLOBAL)
        tmgr = mem.u32(TUNING_MANAGER)
        print(f"WORLD_GLOBAL  [0x{WORLD_GLOBAL:08X}] = 0x{world:08X}")
        print(f"TUNING_MGR    [0x{TUNING_MANAGER:08X}] = 0x{tmgr:08X}")

        mgr = mem.u32(world + 0xC4)
        primary = mem.u32(mgr + 0x144)
        actor = primary
        if not actor:
            begin = mem.u32(mgr + 0x54)
            end = mem.u32(mgr + 0x58)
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
        state_id = mem.u32(state + 16)
        pos = struct.unpack(">3f", mem.read(holder + 0x70, 12))
        vel = struct.unpack(">3f", mem.read(body + 0x50, 12))
        print(f"actor=0x{actor:08X} comp=0x{comp:08X} bundle=0x{bundle:08X} solver=0x{solver:08X}")
        print(f"holder=0x{holder:08X} body=0x{body:08X} physics=0x{physics:08X} state=0x{state:08X} (id={state_id})")
        print(f"pos=({pos[0]:.3f}, {pos[1]:.3f}, {pos[2]:.3f}) vel=({vel[0]:.3f}, {vel[1]:.3f}, {vel[2]:.3f}) speed={math.hypot(vel[0], vel[2]):.3f} m/s")

        # Check active physics_push and physics_mode
        push_inst = mem.u32(tmgr + 0xB0)
        push_rec = mem.u32(push_inst + 4) if push_inst else 0
        mode_inst = mem.u32(solver + 0x9F4)
        mode_rec = mem.u32(mode_inst + 4) if mode_inst else 0
        print(f"\npush_inst=0x{push_inst:08X} -> push_rec=0x{push_rec:08X}")
        print(f"mode_inst=0x{mode_inst:08X} (comp+0x{mode_inst - comp:X}) -> mode_rec=0x{mode_rec:08X}")

        # Dump live push_rec floats (first 64 bytes)
        raw_push = mem.read(push_rec, 64)
        if raw_push:
            print("Live push_rec (64B):")
            for off in range(0, 64, 4):
                w = u32(raw_push, off)
                fv = f32(raw_push, off)
                print(f"  +0x{off:02X}: 0x{w:08X}  f32={fv:.6g}")

        # Dump live mode_rec floats (first 0x100 bytes)
        raw_mode = mem.read(mode_rec, 0xA0)
        if raw_mode:
            print("\nLive mode_rec (0xA0B):")
            for off in range(0, 0xA0, 4):
                w = u32(raw_mode, off)
                fv = f32(raw_mode, off)
                print(f"  +0x{off:02X}: 0x{w:08X}  f32={fv:.6g}")

        # Dump all 5 mode slots in component
        print("\nComponent mode slots (0x580..0x5C0):")
        for off in (0x580, 0x590, 0x5A0, 0x5B0, 0x5C0):
            mi = comp + off
            mrec = mem.u32(mi + 4)
            mcol = mem.u32(mi + 0)
            dv0 = mem.f32(mrec + 0x30) if mrec and mrec != ZERO_BLOCK else None
            dv1 = mem.f32(mrec + 0x34) if mrec and mrec != ZERO_BLOCK else None
            motor_top = mem.f32(mrec + 0x18) if mrec and mrec != ZERO_BLOCK else None
            marker = " <-- ACTIVE" if mi == mode_inst else ""
            print(f"  comp+0x{off:X} (0x{mi:08X}): col=0x{mcol:08X} rec=0x{mrec:08X} dv=({dv0}, {dv1}) +0x18={motor_top}{marker}")

        # Check all non-null pointers in tuning_manager (0x00..0x180)
        print("\nTuning manager pointers (0x00..0x180):")
        for off in range(0, 0x180, 4):
            p = mem.u32(tmgr + off)
            if p and 0x30000000 <= p < 0x60000000:
                r = mem.u32(p + 4)
                if r and 0x30000000 <= r < 0x60000000 and r != ZERO_BLOCK:
                    # Check if r points into skatercollections.bin (near push_rec)
                    diff = r - push_rec
                    if abs(diff) < 0x100000:
                        print(f"  tmgr+0x{off:03X}: inst=0x{p:08X} -> rec=0x{r:08X} (push_rec {diff:+d})")

    finally:
        mem.close()


if __name__ == "__main__":
    main()
