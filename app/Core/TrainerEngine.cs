using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace Skate3LiveTrainer.Core;

public sealed class PointerChain
{
    public uint World { get; init; }
    public uint Manager { get; init; }
    public uint Actor { get; init; }
    public uint Component { get; init; }
    public uint Bundle { get; init; }
    public uint Solver { get; init; }
    public uint Holder { get; init; }
    public uint Body { get; init; }
    public uint Physics { get; init; }
    public uint State { get; init; }
    public uint TuningManager { get; init; }
    public uint PushRec { get; init; }
    public uint ModeRec { get; init; }
    public uint WipeoutRec { get; init; }
    public uint BinBase { get; init; }
    public uint CachedPushPtr { get; init; }
    public uint GravityPtr { get; init; }
}

public sealed class TelemetrySnapshot
{
    public bool Attached { get; init; }
    public bool PhysicsReady { get; init; }
    public int Pid { get; init; }
    public string ExePath { get; init; } = "";
    public string StatusText { get; init; } = "Waiting for skate3.exe...";
    public float TravelSpeedMps { get; init; }
    public float TravelSpeedKmh => TravelSpeedMps * 3.6f;
    public float BodySpeedMps { get; init; }
    public float PeakSpeedKmh { get; init; }
    public uint StateId { get; init; }
    public string StateName => Offsets.StateName(StateId);
    public float PosX { get; init; }
    public float PosY { get; init; }
    public float PosZ { get; init; }
    public long TotalWrites { get; init; }
    public PointerChain? Chain { get; init; }
    public List<string> ActiveModifiers { get; init; } = new();
}

public sealed class TrainerEngine : IDisposable
{
    private readonly object _lock = new();
    private WinMem? _mem;
    private PointerChain? _chain;
    private readonly Dictionary<uint, byte[]> _backups = new();
    private readonly List<string> _logs = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly Thread _worker;

    public TrainerConfig Config { get; private set; }
    public TelemetrySnapshot Latest { get; private set; } = new();

    private volatile bool _dirtyTuning = true;
    private volatile bool _pendingRestore = false;
    private volatile bool _pendingBoost = false;
    private volatile bool _pendingStop = false;
    private volatile bool _pendingJump = false;
    private volatile bool _pendingTriggerHom = false;
    private volatile bool _pendingLaunchRagdoll = false;
    private SavedLocation? _pendingTeleport;

    private float _peakSpeedKmh;
    private long _totalWrites;
    private float _prevHspeed;
    private float _lastSampleX, _lastSampleZ;
    private long _lastSampleTick;
    private float _travelSpeedMps;
    private bool _hasSample;

    // Hotkey edge-trigger state
    private readonly Dictionary<int, bool> _keyWasDown = new();

    public TrainerEngine(TrainerConfig config)
    {
        Config = config;
        Log("Engine initialized. Waiting for Skate 3 Recompiled+ (skate3.exe).");
        _worker = new Thread(Loop) { IsBackground = true, Name = "Skate3TrainerLoop" };
        _worker.Start();
    }

    public void MarkDirty() => _dirtyTuning = true;
    public void RequestRestoreAll() => _pendingRestore = true;
    public void RequestInstantBoost() => _pendingBoost = true;
    public void RequestInstantStop() => _pendingStop = true;
    public void RequestJumpImpulse() => _pendingJump = true;
    public void RequestTriggerHom() => _pendingTriggerHom = true;
    public void RequestLaunchRagdoll() => _pendingLaunchRagdoll = true;
    public void RequestTeleport(SavedLocation loc) => _pendingTeleport = loc;
    public void ResetPeakSpeed() => _peakSpeedKmh = 0f;

    public void ApplyNewConfig(TrainerConfig cfg)
    {
        lock (_lock)
        {
            Config = cfg;
            _dirtyTuning = true;
        }
        Log("Loaded trainer preset configuration.");
    }

    public List<string> GetLogsSnapshot()
    {
        lock (_logs) return new List<string>(_logs);
    }

    public string ExportDiagnosticsReport()
    {
        var sb = new StringBuilder();
        var t = Latest;
        sb.AppendLine("=== SKATE 3 RECOMPILED+ EXTERNAL TRAINER DIAGNOSTICS ===");
        sb.AppendLine($"Timestamp: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"Attached: {t.Attached} (PID={t.Pid})");
        sb.AppendLine($"Executable: {t.ExePath}");
        sb.AppendLine($"Physics Ready: {t.PhysicsReady}");
        sb.AppendLine($"Status: {t.StatusText}");
        if (t.Chain != null)
        {
            var c = t.Chain;
            sb.AppendLine($"Pointer Chain: world=0x{c.World:X8} mgr=0x{c.Manager:X8} actor=0x{c.Actor:X8} comp=0x{c.Component:X8}");
            sb.AppendLine($"  bundle=0x{c.Bundle:X8} holder=0x{c.Holder:X8} body=0x{c.Body:X8} solver=0x{c.Solver:X8} state=0x{c.State:X8}");
            sb.AppendLine($"  tmgr=0x{c.TuningManager:X8} push_rec=0x{c.PushRec:X8} mode_rec=0x{c.ModeRec:X8} wipeout=0x{c.WipeoutRec:X8}");
            sb.AppendLine($"  bin_base=0x{c.BinBase:X8} cached_push=0x{c.CachedPushPtr:X8} gravity_ptr=0x{c.GravityPtr:X8}");
        }
        sb.AppendLine($"Telemetry: travel={t.TravelSpeedMps:F2} m/s ({t.TravelSpeedKmh:F1} km/h), peak={t.PeakSpeedKmh:F1} km/h, state={t.StateId} ({t.StateName})");
        sb.AppendLine($"Position: ({t.PosX:F2}, {t.PosY:F2}, {t.PosZ:F2}) | Total writes: {t.TotalWrites} | Backed-up ranges: {_backups.Count}");
        sb.AppendLine("\n=== LOG HISTORY ===");
        foreach (var line in GetLogsSnapshot()) sb.AppendLine(line);
        return sb.ToString();
    }

    private void Log(string msg)
    {
        string entry = $"[{DateTime.Now:HH:mm:ss}] {msg}";
        lock (_logs)
        {
            _logs.Add(entry);
            if (_logs.Count > 400) _logs.RemoveAt(0);
        }
    }

    private void Loop()
    {
        long lastAttachTry = 0;
        long lastChainRefresh = 0;

        while (!_cts.IsCancellationRequested)
        {
            try
            {
                long nowTicks = Stopwatch.GetTimestamp();

                // 1. Handle process attach / reattach
                if (_mem == null || !_mem.IsAlive)
                {
                    if (_mem != null)
                    {
                        Log("skate3.exe exited. Clearing stale state and waiting for relaunch.");
                        _mem.Dispose();
                        _mem = null;
                        _chain = null;
                        _backups.Clear();
                        _hasSample = false;
                        _prevHspeed = 0f;
                    }

                    if (Config.AutoAttach && Stopwatch.GetElapsedTime(lastAttachTry, nowTicks).TotalMilliseconds > 1000)
                    {
                        lastAttachTry = nowTicks;
                        var pid = WinMem.FindSkate3Pid();
                        if (pid.HasValue)
                        {
                            try
                            {
                                _mem = new WinMem(pid.Value);
                                _dirtyTuning = true;
                                Log($"Attached to skate3.exe (PID {pid.Value}): {_mem.ExePath}");
                            }
                            catch (Exception ex)
                            {
                                Latest = new TelemetrySnapshot { StatusText = $"Attach failed: {ex.Message}" };
                            }
                        }
                        else
                        {
                            Latest = new TelemetrySnapshot { StatusText = "Waiting for skate3.exe (launch offline Free Skate)..." };
                        }
                    }

                    Thread.Sleep(50);
                    continue;
                }

                // 2. Refresh pointer chain every 250ms (detects respawns / character / difficulty swaps)
                if (_chain == null || Stopwatch.GetElapsedTime(lastChainRefresh, nowTicks).TotalMilliseconds > 250)
                {
                    lastChainRefresh = nowTicks;
                    var resolved = TryResolveChain(_mem);
                    if (resolved == null)
                    {
                        if (_chain != null)
                        {
                            Log("Skater pointer chain unloaded (loading screen or menu). Paused writes.");
                            _chain = null;
                            _hasSample = false;
                            _prevHspeed = 0f;
                        }
                        Latest = new TelemetrySnapshot
                        {
                            Attached = true,
                            PhysicsReady = false,
                            Pid = _mem.Pid,
                            ExePath = _mem.ExePath,
                            StatusText = "Attached — waiting for offline Free Skate physics..."
                        };
                        Thread.Sleep(100);
                        continue;
                    }

                    if (_chain == null || _chain.Component != resolved.Component || _chain.ModeRec != resolved.ModeRec || _chain.PushRec != resolved.PushRec)
                    {
                        if (_chain != null)
                        {
                            Log($"Skater/mode changed (comp 0x{resolved.Component:X8}, mode 0x{resolved.ModeRec:X8}). Re-syncing tuning safely.");
                            // Drop stale component-local backup if component moved
                            if (_chain.CachedPushPtr != resolved.CachedPushPtr && _chain.CachedPushPtr != 0)
                            {
                                _backups.Remove(_chain.CachedPushPtr);
                                _backups.Remove(_chain.CachedPushPtr + 0x10);
                            }
                        }
                        else
                        {
                            Log($"Verified TU3 pointer chain: actor=0x{resolved.Actor:X8} comp=0x{resolved.Component:X8} push=0x{resolved.PushRec:X8} mode=0x{resolved.ModeRec:X8} bin=0x{resolved.BinBase:X8}");
                        }
                        _chain = resolved;
                        _dirtyTuning = true;
                        _hasSample = false;
                        _prevHspeed = 0f;
                    }
                    else
                    {
                        _chain = resolved;
                    }
                }

                // 3. Process global hotkeys
                PollHotkeys();

                // 4. Handle Restore All request
                if (_pendingRestore)
                {
                    _pendingRestore = false;
                    RestoreAllVanillaInternal();
                }

                // 5. Apply static/record tuning changes if dirty
                if (_dirtyTuning && _chain != null)
                {
                    _dirtyTuning = false;
                    ApplyTuningRecords(_mem, _chain);
                }

                // 6. Read live telemetry & run 100 Hz authoritative 8-particle physics tick
                TickPhysics(_mem, _chain!, nowTicks);
            }
            catch (Exception ex)
            {
                if (_mem != null && !_mem.IsAlive) continue;
                Latest = new TelemetrySnapshot
                {
                    Attached = _mem != null,
                    PhysicsReady = false,
                    Pid = _mem?.Pid ?? 0,
                    ExePath = _mem?.ExePath ?? "",
                    StatusText = $"Transient read error: {ex.Message}"
                };
                Thread.Sleep(100);
            }

            Thread.Sleep(10); // ~100 Hz
        }

        // Clean shutdown: restore ALL vanilla bytes (ignore pins on exit so game RAM is left clean)
        try
        {
            if (_mem != null && _mem.IsAlive && _backups.Count > 0)
                RestoreAllVanillaInternal(respectPins: false);
        }
        catch { }
        finally
        {
            _mem?.Dispose();
        }
    }

    private PointerChain? TryResolveChain(WinMem mem)
    {
        try
        {
            uint world = mem.ReadU32(Offsets.WorldGlobal);
            uint tmgr = mem.ReadU32(Offsets.TuningManagerGlobal);
            if (!WinMem.ValidGuestPtr(world) || !WinMem.ValidGuestPtr(tmgr)) return null;

            uint mgr = mem.ReadU32(world + Offsets.WorldToManager);
            if (!WinMem.ValidGuestPtr(mgr) || mem.ReadU32(mgr) != Offsets.ManagerVTable) return null;

            uint actor = mem.ReadU32(mgr + Offsets.ManagerPrimaryActor);
            if (!WinMem.ValidGuestPtr(actor) || mem.ReadU32(actor) != Offsets.ActorVTable || mem.ReadU32(actor + Offsets.ActorPlayerId) != 0)
            {
                actor = 0;
                uint begin = mem.ReadU32(mgr + Offsets.ManagerActorBegin);
                uint end = mem.ReadU32(mgr + Offsets.ManagerActorEnd);
                if (!WinMem.ValidGuestPtr(begin) || end < begin || end - begin > 1024) return null;
                for (uint slot = begin; slot < end; slot += 4)
                {
                    uint p = mem.ReadU32(slot);
                    if (WinMem.ValidGuestPtr(p) && mem.ReadU32(p) == Offsets.ActorVTable && mem.ReadU32(p + Offsets.ActorPlayerId) == 0)
                    {
                        actor = p;
                        break;
                    }
                }
            }
            if (actor == 0) return null;

            uint comp = mem.ReadU32(actor + Offsets.ActorComponent);
            if (!WinMem.ValidGuestPtr(comp) || mem.ReadU32(comp) != Offsets.ComponentVTable) return null;

            uint bundle = mem.ReadU32(comp + Offsets.CompBundle);
            uint solver = mem.ReadU32(comp + Offsets.CompSolver);
            if (!WinMem.ValidGuestPtr(bundle) || !WinMem.ValidGuestPtr(solver)) return null;

            var bwords = mem.ReadExact(bundle, 32);
            uint holder = BinaryPrimitives.ReadUInt32BigEndian(bwords.AsSpan(0, 4));
            uint body = BinaryPrimitives.ReadUInt32BigEndian(bwords.AsSpan(4, 4));
            uint physics = BinaryPrimitives.ReadUInt32BigEndian(bwords.AsSpan(24, 4));
            uint state = BinaryPrimitives.ReadUInt32BigEndian(bwords.AsSpan(28, 4));
            if (!WinMem.ValidGuestPtr(holder) || !WinMem.ValidGuestPtr(body) || !WinMem.ValidGuestPtr(state)) return null;

            uint pushInst = mem.ReadU32(tmgr + Offsets.TmgrPushInst);
            uint pushRec = WinMem.ValidGuestPtr(pushInst) ? mem.ReadU32(pushInst + 4) : 0;
            if (!WinMem.ValidGuestPtr(pushRec) || pushRec == Offsets.AttribZeroBlock) return null;

            uint modeInst = mem.ReadU32(solver + Offsets.SolverActiveModeInst);
            uint modeRec = WinMem.ValidGuestPtr(modeInst) ? mem.ReadU32(modeInst + 4) : 0;
            if (!WinMem.ValidGuestPtr(modeRec) || modeRec == Offsets.AttribZeroBlock) return null;

            uint wipeInst = mem.ReadU32(tmgr + Offsets.TmgrWipeoutInst);
            uint wipeRec = WinMem.ValidGuestPtr(wipeInst) ? mem.ReadU32(wipeInst + 4) : 0;

            uint cachedPush = mem.ReadU32(comp + Offsets.CompLocalPushCachePtr);
            if (!WinMem.ValidGuestPtr(cachedPush)) cachedPush = 0;

            uint gravPtr = mem.ReadU32(Offsets.GravityWorldPtrGlobal);
            if (!WinMem.ValidGuestPtr(gravPtr)) gravPtr = 0;

            return new PointerChain
            {
                World = world, Manager = mgr, Actor = actor, Component = comp,
                Bundle = bundle, Solver = solver, Holder = holder, Body = body,
                Physics = physics, State = state, TuningManager = tmgr,
                PushRec = pushRec, ModeRec = modeRec, WipeoutRec = wipeRec,
                BinBase = pushRec - Offsets.PushLayoutOffset,
                CachedPushPtr = cachedPush, GravityPtr = gravPtr
            };
        }
        catch
        {
            return null;
        }
    }

    private void BackupOnce(WinMem mem, uint addr, int size)
    {
        if (!_backups.ContainsKey(addr))
            _backups[addr] = mem.ReadExact(addr, size);
    }

    private float StockF32(WinMem mem, uint addr)
    {
        BackupOnce(mem, addr, 4);
        return BinaryPrimitives.ReadSingleBigEndian(_backups[addr]);
    }

    // Overwrite a captured "stock" backup with a corrected vanilla value.
    private void RepairBackupF32(uint addr, float vanilla)
    {
        var b = new byte[4];
        BinaryPrimitives.WriteSingleBigEndian(b, vanilla);
        _backups[addr] = b;
    }

    // Detects "stock" values that were captured from RAM a previous trainer session already
    // modified (trainer crashed / was killed while speed > 1x). The push caps have known vanilla
    // values (8.0 / 8.5); if the backup disagrees we return the scale it was polluted by and
    // repair the backups so 1.0x and Restore All really go back to vanilla.
    private float RepairPollutedSpeedBackups(WinMem mem, PointerChain c)
    {
        float cap08 = StockF32(mem, c.PushRec + 0x08);
        float k = cap08 / 8.5f;
        if (!float.IsFinite(k) || k < 0.05f || k > 20f || MathF.Abs(k - 1f) < 0.005f) return 1f;

        RepairBackupF32(c.PushRec + 0x00, 8.0f);
        RepairBackupF32(c.PushRec + 0x08, 8.5f);

        if (c.CachedPushPtr != 0)
        {
            float c0 = StockF32(mem, c.CachedPushPtr + 0x00);
            float c10 = StockF32(mem, c.CachedPushPtr + 0x10);
            if (MathF.Abs(c0 - 8.0f * k) < 0.05f * k && MathF.Abs(c10 - 8.5f * k) < 0.05f * k)
            {
                RepairBackupF32(c.CachedPushPtr + 0x00, 8.0f);
                RepairBackupF32(c.CachedPushPtr + 0x10, 8.5f);
            }
        }

        float m38 = StockF32(mem, c.ModeRec + Offsets.ModePushCap2);
        if (MathF.Abs(m38 - 8.0f * k) < 0.05f * k)
            RepairBackupF32(c.ModeRec + Offsets.ModePushCap2, 8.0f);

        // Push DV was scaled by speed x pushAccel; dividing by the speed factor is exact for the
        // common case (pushAccel 1x) and always brings it back near vanilla.
        foreach (uint off in new[] { Offsets.ModePushDvStart, Offsets.ModePushDvEnd })
            RepairBackupF32(c.ModeRec + off, StockF32(mem, c.ModeRec + off) / k);

        Log($"Detected leftover {k:F2}x speed from a previous session (push cap {cap08:F2}, vanilla 8.50). Repaired stock values.");
        return k;
    }

    private void WriteF32Backed(WinMem mem, uint addr, float val)
    {
        BackupOnce(mem, addr, 4);
        if (MathF.Abs(mem.ReadF32(addr) - val) > 1e-5f)
        {
            mem.WriteF32(addr, val);
            _totalWrites++;
        }
    }

    private void ScaleGraphYBacked(WinMem mem, uint addr, int totalFloats, int yStartIdx, float scale)
    {
        BackupOnce(mem, addr, totalFloats * 4);
        var orig = _backups[addr];
        var vals = new float[totalFloats];
        for (int i = 0; i < totalFloats; i++)
            vals[i] = BinaryPrimitives.ReadSingleBigEndian(orig.AsSpan(i * 4, 4));
        for (int i = yStartIdx; i < totalFloats; i++)
            vals[i] *= scale;
        mem.WriteFloats(addr, vals);
        _totalWrites++;
    }

    private void ApplyTuningRecords(WinMem mem, PointerChain c)
    {
        var cfg = Config;
        float spd = Math.Clamp(cfg.SpeedMultiplier, 0.1f, 10.0f);
        float pushAcc = Math.Clamp(cfg.PushAccelMultiplier, 0.1f, 10.0f);
        float effPushDv = spd * pushAcc;
        float frictScale = Math.Clamp(cfg.RollingFrictionMultiplier, 0.0f, 3.0f);

        RepairPollutedSpeedBackups(mem, c);

        // 1. physics_push (+0x00 secondary cap = 8.0, +0x08 MaxPushableSpeed = 8.5)
        WriteF32Backed(mem, c.PushRec + 0x00, StockF32(mem, c.PushRec + 0x00) * spd);
        WriteF32Backed(mem, c.PushRec + 0x08, StockF32(mem, c.PushRec + 0x08) * spd);

        // 1b. Local skater component cached push caps ([comp + 0x74C] -> +0x00 = 8.0, +0x10 = 8.5)
        if (c.CachedPushPtr != 0)
        {
            float c0 = StockF32(mem, c.CachedPushPtr + 0x00);
            float c10 = StockF32(mem, c.CachedPushPtr + 0x10);
            if (MathF.Abs(c0 - 8.0f) < 0.05f && MathF.Abs(c10 - 8.5f) < 0.05f)
            {
                WriteF32Backed(mem, c.CachedPushPtr + 0x00, c0 * spd);
                WriteF32Backed(mem, c.CachedPushPtr + 0x10, c10 * spd);
            }
        }

        // 2. Active physics_mode push DV (+0x30, +0x34) & +0x38
        WriteF32Backed(mem, c.ModeRec + Offsets.ModePushDvStart, StockF32(mem, c.ModeRec + Offsets.ModePushDvStart) * effPushDv);
        WriteF32Backed(mem, c.ModeRec + Offsets.ModePushDvEnd, StockF32(mem, c.ModeRec + Offsets.ModePushDvEnd) * effPushDv);
        float m38 = StockF32(mem, c.ModeRec + Offsets.ModePushCap2);
        if (MathF.Abs(m38 - 8.0f) < 0.05f)
            WriteF32Backed(mem, c.ModeRec + Offsets.ModePushCap2, m38 * spd);

        // 3. physics_surfaces FrictionVsSpeedNew (scale X-axis by max(1, spd) so friction wall scales with target speed, Y-axis by frictScale)
        float surfX = MathF.Max(1.0f, spd);
        foreach (uint soff in new[] { Offsets.SurfSmoothFriction, Offsets.SurfSlipperyFriction, Offsets.SurfRoughFriction })
        {
            uint addr = c.BinBase + soff;
            BackupOnce(mem, addr, 80);
            var orig = _backups[addr];
            var vals = new float[20];
            for (int i = 0; i < 20; i++) vals[i] = BinaryPrimitives.ReadSingleBigEndian(orig.AsSpan(i * 4, 4));
            vals[2] *= surfX;
            for (int i = 4; i < 12; i++) vals[i] *= surfX;
            for (int i = 12; i < 20; i++) vals[i] *= frictScale;
            mem.WriteFloats(addr, vals);
            _totalWrites++;
        }

        // 4. Gravity ([0x83085428] + 0x24 = -9.8f)
        if (c.GravityPtr != 0)
        {
            uint gAddr = c.GravityPtr + 0x24;
            float baseG = StockF32(mem, gAddr);
            if (baseG < -0.5f && baseG > -50f)
                WriteF32Backed(mem, gAddr, cfg.FlyMode ? 0.0f : baseG * cfg.GravityMultiplier);
        }

        // 5. Ollie Height (active physics_mode jump heights)
        float ollie = Math.Clamp(cfg.OllieHeightMultiplier, 0.5f, 4.0f);
        foreach (uint joff in new[] { Offsets.ModeJumpMin2, Offsets.ModeJumpMin, Offsets.ModeJumpMax, Offsets.ModeJumpA, Offsets.ModeJumpB, Offsets.ModeJumpC, Offsets.ModeJumpD })
        {
            WriteF32Backed(mem, c.ModeRec + joff, StockF32(mem, c.ModeRec + joff) * ollie);
        }

        // 6. Pump Strength
        WriteF32Backed(mem, c.ModeRec + Offsets.ModePumpEffect, StockF32(mem, c.ModeRec + Offsets.ModePumpEffect) * cfg.PumpStrengthMultiplier);
        WriteF32Backed(mem, c.BinBase + Offsets.SpeedConsGeneralAmount, StockF32(mem, c.BinBase + Offsets.SpeedConsGeneralAmount) * cfg.PumpStrengthMultiplier);

        // 7. Grind Friction
        WriteF32Backed(mem, c.BinBase + Offsets.GrindFriction1, StockF32(mem, c.BinBase + Offsets.GrindFriction1) * cfg.GrindFrictionMultiplier);
        WriteF32Backed(mem, c.BinBase + Offsets.GrindFriction2, StockF32(mem, c.BinBase + Offsets.GrindFriction2) * cfg.GrindFrictionMultiplier);

        // 8. Spin Speed
        ScaleGraphYBacked(mem, c.BinBase + Offsets.BodySpinCurve, 20, 12, cfg.SpinSpeedMultiplier);
        WriteF32Backed(mem, c.BinBase + Offsets.AirMaxSpinSpeed, StockF32(mem, c.BinBase + Offsets.AirMaxSpinSpeed) * cfg.SpinSpeedMultiplier);

        // 9. Run Speed (physics_biped 144B = 36 floats: 4 hdr + 16 x + 16 y)
        ScaleGraphYBacked(mem, c.BinBase + Offsets.BipedSpeedVsInput1, 36, 20, cfg.RunSpeedMultiplier);
        ScaleGraphYBacked(mem, c.BinBase + Offsets.BipedSpeedVsInput2, 36, 20, cfg.RunSpeedMultiplier);

        // 10. Landing Assist
        if (cfg.LandingAssist)
        {
            WriteF32Backed(mem, c.BinBase + Offsets.SurfSmoothStraightenOut, 0.85f);
            WriteF32Backed(mem, c.BinBase + Offsets.AirDontAlignAngle, 3.2f);
            WriteF32Backed(mem, c.BinBase + Offsets.AirSpeedToAlign, 0.5f);
        }
        else
        {
            WriteF32Backed(mem, c.BinBase + Offsets.SurfSmoothStraightenOut, StockF32(mem, c.BinBase + Offsets.SurfSmoothStraightenOut));
            WriteF32Backed(mem, c.BinBase + Offsets.AirDontAlignAngle, StockF32(mem, c.BinBase + Offsets.AirDontAlignAngle));
            WriteF32Backed(mem, c.BinBase + Offsets.AirSpeedToAlign, StockF32(mem, c.BinBase + Offsets.AirSpeedToAlign));
        }

        // 11. Wipeout: No Fall Damage & Infinite Hall of Meat Duration & Ragdoll Physics
        if (WinMem.ValidGuestPtr(c.WipeoutRec) && c.WipeoutRec != Offsets.AttribZeroBlock)
        {
            const float Never = 1_000_000f;
            WriteF32Backed(mem, c.WipeoutRec + Offsets.WipeoutFallLimitOther, cfg.NoFallDamage ? Never : StockF32(mem, c.WipeoutRec + Offsets.WipeoutFallLimitOther));
            WriteF32Backed(mem, c.WipeoutRec + Offsets.WipeoutFallLimitBoard, cfg.NoFallDamage ? Never : StockF32(mem, c.WipeoutRec + Offsets.WipeoutFallLimitBoard));
            WriteF32Backed(mem, c.WipeoutRec + Offsets.WipeoutFallLimitOffBoard, cfg.NoFallDamage ? Never : StockF32(mem, c.WipeoutRec + Offsets.WipeoutFallLimitOffBoard));
            WriteF32Backed(mem, c.WipeoutRec + Offsets.WipeoutBailTimer, cfg.InfiniteHomDuration ? Never : StockF32(mem, c.WipeoutRec + Offsets.WipeoutBailTimer));
        }

        WriteF32Backed(mem, c.BinBase + Offsets.WipeoutOverSpeed, cfg.InfiniteHomDuration ? 0.0f : StockF32(mem, c.BinBase + Offsets.WipeoutOverSpeed));
        WriteF32Backed(mem, c.BinBase + Offsets.WipeoutAirYAccel, StockF32(mem, c.BinBase + Offsets.WipeoutAirYAccel) * cfg.RagdollGravityMultiplier);
        WriteF32Backed(mem, c.BinBase + Offsets.WipeoutGroundYAccel, StockF32(mem, c.BinBase + Offsets.WipeoutGroundYAccel) * cfg.RagdollGravityMultiplier);
        WriteF32Backed(mem, c.BinBase + Offsets.WipeoutTimeToRemoveDrives, StockF32(mem, c.BinBase + Offsets.WipeoutTimeToRemoveDrives) * cfg.RagdollStiffnessMultiplier);
        WriteF32Backed(mem, c.BinBase + Offsets.WipeoutDynamicDriveWeight, StockF32(mem, c.BinBase + Offsets.WipeoutDynamicDriveWeight) * cfg.RagdollStiffnessMultiplier);
        WriteF32Backed(mem, c.BinBase + Offsets.WipeoutDoInverseMass, cfg.Skate2Ragdoll ? 0.0f : StockF32(mem, c.BinBase + Offsets.WipeoutDoInverseMass));

        // 12. Hall of Meat directional control
        float hc = cfg.RagdollControlMultiplier;
        WriteF32Backed(mem, c.BinBase + Offsets.HomFreeFallDriftMax, StockF32(mem, c.BinBase + Offsets.HomFreeFallDriftMax) * hc);
        WriteF32Backed(mem, c.BinBase + Offsets.HomSwanDiveDriftMax, StockF32(mem, c.BinBase + Offsets.HomSwanDiveDriftMax) * hc);
        WriteF32Backed(mem, c.BinBase + Offsets.HomTorpedoDriftMax, StockF32(mem, c.BinBase + Offsets.HomTorpedoDriftMax) * hc);
        WriteF32Backed(mem, c.BinBase + Offsets.HomFreeFallTorque, StockF32(mem, c.BinBase + Offsets.HomFreeFallTorque) * hc);
        if (hc > 1.05f)
        {
            WriteF32Backed(mem, c.BinBase + Offsets.HomFreeFallDriftX, (hc - 1.0f) * 18.0f);
            WriteF32Backed(mem, c.BinBase + Offsets.HomFreeFallDriftZ, (hc - 1.0f) * 18.0f);
        }
        else
        {
            WriteF32Backed(mem, c.BinBase + Offsets.HomFreeFallDriftX, StockF32(mem, c.BinBase + Offsets.HomFreeFallDriftX));
            WriteF32Backed(mem, c.BinBase + Offsets.HomFreeFallDriftZ, StockF32(mem, c.BinBase + Offsets.HomFreeFallDriftZ));
        }

        Log($"Applied tuning: speed={spd:F2}x pushAcc={pushAcc:F2}x frict={frictScale:F2}x grav={cfg.GravityMultiplier:F2}x ollie={ollie:F2}x");
    }

    private uint[]? GetValidatedParticles(WinMem mem, PointerChain c, (float X, float Y, float Z) pos)
    {
        uint p0 = mem.ReadU32(c.Body + Offsets.BodyParticleArrayPtr);
        if (!WinMem.ValidGuestPtr(p0)) return null;
        var nodes = new uint[Offsets.ParticleCount];
        for (int i = 0; i < Offsets.ParticleCount; i++) nodes[i] = p0 + (uint)(i * Offsets.ParticleStride);

        // Validate endpoints are near skater position
        foreach (int idx in new[] { 0, Offsets.ParticleCount - 1 })
        {
            var np = mem.ReadVec3(nodes[idx] + 0x10);
            float d2 = (np.X - pos.X) * (np.X - pos.X) + (np.Y - pos.Y) * (np.Y - pos.Y) + (np.Z - pos.Z) * (np.Z - pos.Z);
            if (d2 > 25.0f || !float.IsFinite(d2)) return null;
        }
        return nodes;
    }

    private void SetParticlesHVel(WinMem mem, uint[] nodes, float vx, float vz)
    {
        foreach (uint n in nodes)
        {
            float vy = mem.ReadF32(n + 0x24);
            mem.WriteVec3(n + 0x20, vx, vy, vz);
        }
        _totalWrites += nodes.Length;
    }

    private void SetParticlesVel(WinMem mem, uint[] nodes, float vx, float vy, float vz)
    {
        foreach (uint n in nodes)
            mem.WriteVec3(n + 0x20, vx, vy, vz);
        _totalWrites += nodes.Length;
    }

    private static float Hypot(float a, float b) => MathF.Sqrt(a * a + b * b);

    private (float FX, float FZ) GetForwardDir(WinMem mem, PointerChain c, (float X, float Y, float Z) vel)
    {
        float h = Hypot(vel.X, vel.Z);
        if (h > 0.35f) return (vel.X / h, vel.Z / h);
        var mat = mem.ReadFloats(c.Holder + Offsets.HolderTransformMatrix, 16);
        float fx = mat[8], fz = mat[10];
        float fl = Hypot(fx, fz);
        return fl > 1e-3f ? (fx / fl, fz / fl) : (1f, 0f);
    }

    private void TickPhysics(WinMem mem, PointerChain c, long nowTicks)
    {
        uint stateId = mem.ReadU32(c.State + Offsets.StateId);
        var pos = mem.ReadVec3(c.Holder + Offsets.HolderPosX);
        var vel = mem.ReadVec3(c.Body + Offsets.BodyVelSnapshot);
        float hspd = Hypot(vel.X, vel.Z);
        var cfg = Config;

        // 1. Infinite Air Timer
        if (cfg.InfiniteAirTimer && stateId is 200 or 201)
        {
            uint air = mem.ReadU32(c.State + Offsets.StateAirTimer);
            if (air > 10 && air < 5000)
            {
                mem.WriteU32(c.State + Offsets.StateAirTimer, 0);
                _totalWrites++;
            }
        }

        // 2. No Bail (clear latched bail command on local actor)
        if (cfg.NoBail && !_pendingTriggerHom)
        {
            uint cmd = mem.ReadU32(c.Actor + Offsets.ActorBailLatch);
            if ((cmd & 0x40000000u) != 0)
            {
                mem.WriteU32(c.Actor + Offsets.ActorBailLatch, cmd & ~0x40000000u);
                _totalWrites++;
            }
        }

        // 3. One-shot Actions: Boost, Stop, Jump, Trigger HoM, Launch Ragdoll, Teleport
        if (_pendingBoost)
        {
            _pendingBoost = false;
            var nodes = GetValidatedParticles(mem, c, pos);
            if (nodes != null)
            {
                var (fx, fz) = GetForwardDir(mem, c, vel);
                float targetMps = cfg.InstantBoostKmh / 3.6f;
                SetParticlesHVel(mem, nodes, fx * targetMps, fz * targetMps);
                hspd = targetMps;
                Log($"Instant Board Boost -> {cfg.InstantBoostKmh:F0} km/h ({targetMps:F1} m/s)");
            }
        }

        if (_pendingStop)
        {
            _pendingStop = false;
            var nodes = GetValidatedParticles(mem, c, pos);
            if (nodes != null)
            {
                SetParticlesVel(mem, nodes, 0f, 0f, 0f);
                hspd = 0f;
                Log("Instant Stop / Velocity Reset applied.");
            }
        }

        if (_pendingJump)
        {
            _pendingJump = false;
            var nodes = GetValidatedParticles(mem, c, pos);
            if (nodes != null)
            {
                foreach (uint n in nodes)
                {
                    var v = mem.ReadVec3(n + 0x20);
                    mem.WriteVec3(n + 0x20, v.X, v.Y + cfg.JumpForce, v.Z);
                }
                _totalWrites += nodes.Length;
                Log($"Applied vertical jump impulse (+{cfg.JumpForce:F1} m/s).");
            }
        }

        if (_pendingTriggerHom)
        {
            _pendingTriggerHom = false;
            uint cmd = mem.ReadU32(c.Actor + Offsets.ActorBailLatch);
            mem.WriteU32(c.Actor + Offsets.ActorBailLatch, cmd | 0x40000000u);
            _totalWrites++;
            Log("Triggered Hall of Meat / Ragdoll.");
        }

        if (_pendingLaunchRagdoll)
        {
            _pendingLaunchRagdoll = false;
            var nodes = GetValidatedParticles(mem, c, pos);
            if (nodes != null)
            {
                uint cmd = mem.ReadU32(c.Actor + Offsets.ActorBailLatch);
                mem.WriteU32(c.Actor + Offsets.ActorBailLatch, cmd | 0x40000000u);
                var (fx, fz) = GetForwardDir(mem, c, vel);
                float s = cfg.RagdollLaunchStrength;
                SetParticlesVel(mem, nodes, fx * s, s * 0.85f, fz * s);
                Log($"Launched Hall of Meat Ragdoll (strength {s:F1} m/s).");
            }
        }

        var tp = Interlocked.Exchange(ref _pendingTeleport, null);
        if (tp != null)
        {
            var nodes = GetValidatedParticles(mem, c, pos);
            if (nodes != null)
            {
                float dx = tp.X - pos.X, dy = tp.Y - pos.Y, dz = tp.Z - pos.Z;
                foreach (uint n in nodes)
                {
                    var np = mem.ReadVec3(n + 0x10);
                    mem.WriteVec3(n + 0x10, np.X + dx, np.Y + dy, np.Z + dz);
                    mem.WriteVec3(n + 0x20, 0f, 0f, 0f);
                }
                mem.WriteVec3(c.Holder + Offsets.HolderPosX, tp.X, tp.Y, tp.Z);
                _totalWrites += nodes.Length * 2 + 1;
                _hasSample = false;
                _prevHspeed = 0f;
                Log($"Teleported to '{tp.Name}' ({tp.X:F1}, {tp.Y:F1}, {tp.Z:F1}).");
            }
        }

        // 4. Fly Mode (Experimental: zero gravity + directional velocity control via Numpad/Arrows/Space/Ctrl)
        if (cfg.FlyMode)
        {
            var nodes = GetValidatedParticles(mem, c, pos);
            if (nodes != null)
            {
                var (fx, fz) = GetForwardDir(mem, c, vel);
                float rx = -fz, rz = fx;
                float vx = 0, vy = 0, vz = 0;
                if (IsKeyDown(0x26)) { vx += fx * cfg.FlySpeed; vz += fz * cfg.FlySpeed; } // Up Arrow
                if (IsKeyDown(0x28)) { vx -= fx * cfg.FlySpeed; vz -= fz * cfg.FlySpeed; } // Down Arrow
                if (IsKeyDown(0x27)) { vx += rx * cfg.FlySpeed; vz += rz * cfg.FlySpeed; } // Right Arrow
                if (IsKeyDown(0x25)) { vx -= rx * cfg.FlySpeed; vz -= rz * cfg.FlySpeed; } // Left Arrow
                if (IsKeyDown(0x20)) vy += cfg.FlySpeed * 0.7f; // Space = Up
                if (IsKeyDown(0x11)) vy -= cfg.FlySpeed * 0.7f; // Ctrl = Down
                SetParticlesVel(mem, nodes, vx, vy, vz);
                hspd = Hypot(vx, vz);
            }
        }
        else
        {
            // 5. Core Speed Engine on authoritative 8 particles (only while riding/pushing on board: state 100 or 103)
            float targetCap = 8.5f * cfg.SpeedMultiplier;
            float effAccelMult = cfg.SpeedMultiplier * cfg.PushAccelMultiplier;
            bool onBoard = stateId is 100 or 103;

            if (onBoard && hspd > 0.30f)
            {
                float dv = hspd - _prevHspeed;
                float desired = hspd;

                // 5a. Push / pump acceleration amplifier
                // (dv ceiling 1.0: a real push adds well under 1 m/s per 10ms tick; bigger jumps are
                // landings / respawns / stale _prevHspeed and must not be amplified into a launch)
                if (effAccelMult > 1.01f && dv > 0.04f && dv < 1.0f && hspd < targetCap)
                {
                    desired = MathF.Min(targetCap, hspd + dv * (effAccelMult - 1.0f));
                }

                // 5b. Continuous acceleration
                if (cfg.ContinuousAcceleration && desired < targetCap)
                {
                    desired = MathF.Min(targetCap, desired + 0.14f * MathF.Max(1.0f, cfg.PushAccelMultiplier));
                }

                // 5c. Momentum retention (counteract natural rolling slowdown while not braking)
                if (cfg.MomentumRetention > 0.01f && dv < -0.002f && dv > -1.0f && _prevHspeed > 1.5f)
                {
                    desired = hspd + (-dv) * Math.Clamp(cfg.MomentumRetention, 0f, 1f);
                }

                // 5d. Slow-mode cap (< 1.0x)
                if (cfg.SpeedMultiplier < 0.99f && desired > targetCap)
                {
                    desired = targetCap;
                }

                // 5e. Optional Maximum Speed Limiter
                if (cfg.MaxSpeedLimiterEnabled)
                {
                    float maxMps = cfg.MaxSpeedLimitKmh / 3.6f;
                    if (desired > maxMps) desired = maxMps;
                }

                if (MathF.Abs(desired - hspd) > 0.02f)
                {
                    var nodes = GetValidatedParticles(mem, c, pos);
                    if (nodes != null)
                    {
                        float scale = desired / hspd;
                        SetParticlesHVel(mem, nodes, vel.X * scale, vel.Z * scale);
                        hspd = desired;
                    }
                }
            }
            else if (cfg.MaxSpeedLimiterEnabled && hspd > cfg.MaxSpeedLimitKmh / 3.6f)
            {
                var nodes = GetValidatedParticles(mem, c, pos);
                if (nodes != null)
                {
                    float maxMps = cfg.MaxSpeedLimitKmh / 3.6f;
                    float scale = maxMps / hspd;
                    SetParticlesHVel(mem, nodes, vel.X * scale, vel.Z * scale);
                    hspd = maxMps;
                }
            }
        }

        _prevHspeed = hspd;

        // 6. Measure genuine world-position displacement (200ms rolling window)
        if (!_hasSample)
        {
            _lastSampleX = pos.X;
            _lastSampleZ = pos.Z;
            _lastSampleTick = nowTicks;
            _hasSample = true;
        }
        else
        {
            double dt = Stopwatch.GetElapsedTime(_lastSampleTick, nowTicks).TotalSeconds;
            if (dt >= 0.20)
            {
                float dist = Hypot(pos.X - _lastSampleX, pos.Z - _lastSampleZ);
                float tr = (float)(dist / dt);
                if (tr < 180f) // filter out respawn/teleport jumps
                {
                    _travelSpeedMps = tr;
                    if (stateId is 100 or 103)
                        _peakSpeedKmh = MathF.Max(_peakSpeedKmh, tr * 3.6f);
                }
                _lastSampleX = pos.X;
                _lastSampleZ = pos.Z;
                _lastSampleTick = nowTicks;
            }
        }

        Latest = new TelemetrySnapshot
        {
            Attached = true,
            PhysicsReady = true,
            Pid = mem.Pid,
            ExePath = mem.ExePath,
            StatusText = "Connected (Skate 3 Recompiled+ TU3 — Verified)",
            TravelSpeedMps = _travelSpeedMps,
            BodySpeedMps = hspd,
            PeakSpeedKmh = _peakSpeedKmh,
            StateId = stateId,
            PosX = pos.X,
            PosY = pos.Y,
            PosZ = pos.Z,
            TotalWrites = _totalWrites,
            Chain = c,
            ActiveModifiers = BuildActiveModifiersList(cfg)
        };
    }

    private static List<string> BuildActiveModifiersList(TrainerConfig cfg)
    {
        var list = new List<string>();
        if (MathF.Abs(cfg.SpeedMultiplier - 1f) > 0.01f) list.Add($"Speed {cfg.SpeedMultiplier:F2}x");
        if (MathF.Abs(cfg.PushAccelMultiplier - 1f) > 0.01f) list.Add($"Push Accel {cfg.PushAccelMultiplier:F2}x");
        if (MathF.Abs(cfg.RollingFrictionMultiplier - 1f) > 0.01f) list.Add($"Friction {cfg.RollingFrictionMultiplier:F2}x");
        if (cfg.MomentumRetention > 0.01f) list.Add($"Momentum {cfg.MomentumRetention * 100:F0}%");
        if (cfg.ContinuousAcceleration) list.Add("Continuous Accel");
        if (cfg.MaxSpeedLimiterEnabled) list.Add($"Max Cap {cfg.MaxSpeedLimitKmh:F0} km/h");
        if (MathF.Abs(cfg.GravityMultiplier - 1f) > 0.01f) list.Add($"Gravity {cfg.GravityMultiplier:F2}x");
        if (MathF.Abs(cfg.OllieHeightMultiplier - 1f) > 0.01f) list.Add($"Ollie {cfg.OllieHeightMultiplier:F2}x");
        if (MathF.Abs(cfg.SpinSpeedMultiplier - 1f) > 0.01f) list.Add($"Spin {cfg.SpinSpeedMultiplier:F2}x");
        if (MathF.Abs(cfg.GrindFrictionMultiplier - 1f) > 0.01f) list.Add($"Grind Friction {cfg.GrindFrictionMultiplier:F2}x");
        if (MathF.Abs(cfg.PumpStrengthMultiplier - 1f) > 0.01f) list.Add($"Pump {cfg.PumpStrengthMultiplier:F2}x");
        if (MathF.Abs(cfg.RunSpeedMultiplier - 1f) > 0.01f) list.Add($"Run Speed {cfg.RunSpeedMultiplier:F2}x");
        if (cfg.LandingAssist) list.Add("Landing Assist");
        if (cfg.NoFallDamage) list.Add("No Fall Damage");
        if (cfg.NoBail) list.Add("No Bail");
        if (cfg.InfiniteAirTimer) list.Add("Infinite Air Timer");
        if (cfg.InfiniteHomDuration) list.Add("Infinite HoM");
        if (cfg.Skate2Ragdoll) list.Add("Skate 2 Ragdoll");
        if (cfg.FlyMode) list.Add("Fly Mode");
        return list;
    }

    private void RestoreAllVanillaInternal(bool respectPins = true)
    {
        Config.ResetModifiersToVanilla(respectPins);
        int restored = 0;
        if (_mem != null && _mem.IsAlive)
        {
            foreach (var kv in _backups)
            {
                try
                {
                    _mem.WriteExact(kv.Key, kv.Value);
                    restored++;
                }
                catch { }
            }
        }
        _backups.Clear();
        bool hasPins = respectPins && Config.PinnedKeys.Count > 0;
        _dirtyTuning = hasPins;
        Log(hasPins
            ? $"Restored unpinned settings to vanilla ({restored} ranges); preserved {Config.PinnedKeys.Count} pinned setting(s)."
            : $"Restored all vanilla values ({restored} memory ranges restored).");
    }

    private static bool IsKeyDown(int vk) => (WinMem.GetAsyncKeyState(vk) & 0x8000) != 0;

    private bool CheckHotkeyEdge(int vk)
    {
        if (vk <= 0 || vk > 0xFE) return false; // unbound
        bool down = IsKeyDown(vk);
        bool prev = _keyWasDown.TryGetValue(vk, out bool p) && p;
        _keyWasDown[vk] = down;
        return down && !prev;
    }

    private void PollHotkeys()
    {
        // Always update edge state (so alt-tabbing back with a key held doesn't fire), but only
        // act on keys pressed while the game has focus — GetAsyncKeyState is system-wide, so
        // e.g. F5 to refresh a browser used to fire Instant Boost and launch the skater.
        bool boost = CheckHotkeyEdge(Config.HotkeyBoost);
        bool stop = CheckHotkeyEdge(Config.HotkeyInstantStop);
        bool jump = CheckHotkeyEdge(Config.HotkeyJumpImpulse);
        bool hom = CheckHotkeyEdge(Config.HotkeyTriggerHom);
        bool restore = CheckHotkeyEdge(Config.HotkeyRestoreAll);
        if (_mem == null || !_mem.IsForeground()) return;

        if (boost) _pendingBoost = true;
        if (stop) _pendingStop = true;
        if (jump) _pendingJump = true;
        if (hom) _pendingTriggerHom = true;
        if (restore) _pendingRestore = true;
    }

    public void Dispose()
    {
        _cts.Cancel();
        _worker.Join(1500);
        _cts.Dispose();
    }
}
