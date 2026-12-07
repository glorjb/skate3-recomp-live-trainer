namespace Skate3LiveTrainer.Core;

/// <summary>
/// Verified guest addresses and AttribSys skatercollections.bin layout offsets
/// for Skate 3 Recompiled+ (TU3). Every address is validated at runtime before writes.
/// </summary>
public static class Offsets
{
    // Core TU3 Globals
    public const uint WorldGlobal = 0x830CFD94;
    public const uint TuningManagerGlobal = 0x830CFDA4;
    public const uint AttribZeroBlock = 0x830D0850;
    public const uint GravityWorldPtrGlobal = 0x83085428; // -> +0x24 = gravity Y (-9.8f)

    // VTable verification anchors (TU3)
    public const uint ManagerVTable = 0x82300B08;
    public const uint ActorVTable = 0x82300910;
    public const uint ActorIfaceVTable = 0x8230099C;
    public const uint ComponentVTable = 0x82328688;

    // Skater Component & Bundle Offsets
    public const uint WorldToManager = 0xC4;
    public const uint ManagerPrimaryActor = 0x144;
    public const uint ManagerActorBegin = 0x54;
    public const uint ManagerActorEnd = 0x58;
    public const uint ActorPlayerId = 0x6E8;
    public const uint ActorComponent = 0x710;
    public const uint ActorBailLatch = 0x770; // bit 0x40000000 triggers wipeout/HoM

    public const uint CompBundle = 0x708;
    public const uint CompSolver = 0x70C;
    public const uint CompLocalPushCachePtr = 0x74C; // -> +0x00 (8.0f), +0x10 (8.5f)
    public const uint SolverActiveModeInst = 0x9F4;

    public const uint HolderTransformMatrix = 0x40; // 4x4 float matrix
    public const uint HolderPosX = 0x70;
    public const uint BodyVelSnapshot = 0x50;
    public const uint BodyParticleArrayPtr = 0xDC; // 8 contiguous particles, stride 0xB0, +0x10 pos, +0x20 vel
    public const uint ParticleStride = 0xB0;
    public const int ParticleCount = 8;

    public const uint StateId = 0x10;
    public const uint StateAirTimer = 0x2C;

    // Tuning Manager Instances
    public const uint TmgrPushInst = 0xB0;
    public const uint TmgrWipeoutInst = 0x108;

    // skatercollections.bin layout offsets (relative to bin_base = push_rec - PushLayoutOffset)
    public const uint PushLayoutOffset = 0xC8178;

    // physics_surfaces FrictionVsSpeedNew (80B PointNegGraphData8 each)
    public const uint SurfSmoothFriction = 0xC9FD0;
    public const uint SurfSlipperyFriction = 0xCA400;
    public const uint SurfRoughFriction = 0xCA2F4;
    public const uint SurfSmoothStraightenOut = 0xCA068; // 0.018f

    // physics_speed_conservation
    public const uint SpeedConsGeneralAmount = 0xC920C; // 0.25f

    // physics_grinds
    public const uint GrindFriction1 = 0xC7244; // 63.0f
    public const uint GrindFriction2 = 0xC7248; // 63.0f

    // physics_bodyspin & physics_airstates
    public const uint BodySpinCurve = 0xC6878; // 80B PointNegGraphData8 (y at +48..+76)
    public const uint AirMaxSpinSpeed = 0xC6074; // 600.0f
    public const uint AirDontAlignAngle = 0xC6084; // 1.61f
    public const uint AirSpeedToAlign = 0xC604C; // 0.1f

    // physics_biped (run speed curves: 144B PointNegGraphData16 -> 4 hdr + 16 x + 16 y)
    public const uint BipedSpeedVsInput1 = 0xC6530;
    public const uint BipedSpeedVsInput2 = 0xC64A0;

    // physics_wipeout (relative to wipeout_rec = [tmgr+0x108]+4)
    public const uint WipeoutFallLimitOther = 0xF8;  // 5.0f
    public const uint WipeoutFallLimitBoard = 0xFC;  // 11.2f
    public const uint WipeoutBailTimer = 0x124;      // 20.0f
    public const uint WipeoutFallLimitOffBoard = 0x140; // 11.5f

    // physics_wipeout (bin_base relative, verified live)
    public const uint WipeoutOverSpeed = 0xCA7A0;         // 0.5f
    public const uint WipeoutGroundYAccel = 0xCA7D8;      // 60.0f
    public const uint WipeoutAirYAccel = 0xCA82C;         // 60.0f
    public const uint WipeoutTimeToRemoveDrives = 0xCA864; // 1.5f
    public const uint WipeoutDynamicDriveWeight = 0xCA8B0; // 0.1f
    public const uint WipeoutDoInverseMass = 0xCA8B4;     // 1.0f

    // physics_wipeout_control (free_fall, swan_dive, torpedo)
    public const uint HomFreeFallTorque = 0xCAD14;    // 0.25f
    public const uint HomFreeFallDriftMax = 0xCAD34;  // 5.0f
    public const uint HomFreeFallDriftZ = 0xCAD38;    // 0.0f
    public const uint HomFreeFallDriftX = 0xCAD3C;    // 0.0f
    public const uint HomSwanDiveDriftMax = 0xCAA34;  // 9.0f
    public const uint HomTorpedoDriftMax = 0xCAAF4;   // 5.0f

    // physics_mode relative offsets
    public const uint ModePumpEffect = 0x18;          // 18.0f
    public const uint ModeMotorTopSpeed = 0x28;       // 0.0f
    public const uint ModeMotorEnabled = 0x2C;        // byte 0
    public const uint ModePushDvStart = 0x30;
    public const uint ModePushDvEnd = 0x34;
    public const uint ModePushCap2 = 0x38;            // 8.0f
    public const uint ModeJumpMin2 = 0x40;            // 1.33 / 1.53
    public const uint ModeJumpMin = 0x44;             // 1.33 / 1.71
    public const uint ModeJumpMax = 0x48;             // 1.71
    public const uint ModeJumpA = 0x54;               // 2.61
    public const uint ModeJumpB = 0x58;               // 2.61
    public const uint ModeJumpC = 0x64;               // 2.61
    public const uint ModeJumpD = 0x68;               // 2.61

    public static string StateName(uint stateId) => stateId switch
    {
        0 => "Loading / Menu",
        100 => "On Board (Riding)",
        101 => "Braking / Footbrake",
        102 => "Grinding",
        103 => "Pushing / Manual",
        200 => "Airborne (Ollie/Jump)",
        201 => "Airborne (Trick/Grab)",
        300 => "Wipeout / Hall of Meat",
        403 => "Transition / Lip",
        701 => "Respawn / Reset",
        702 => "Air Timer Reset",
        _ => $"State {stateId}"
    };
}
