using System.IO;
using System.Text.Json;

namespace Skate3LiveTrainer.Core;

public sealed class SavedLocation
{
    public string Name { get; set; } = "Marker";
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
}

public sealed class TrainerConfig
{
    // Speed
    public float SpeedMultiplier { get; set; } = 1.0f;
    public float PushAccelMultiplier { get; set; } = 1.0f;
    public float RollingFrictionMultiplier { get; set; } = 1.0f;
    public float MomentumRetention { get; set; } = 0.0f; // 0..1
    public bool ContinuousAcceleration { get; set; } = false;
    public bool MaxSpeedLimiterEnabled { get; set; } = false;
    public float MaxSpeedLimitKmh { get; set; } = 120.0f;
    public float InstantBoostKmh { get; set; } = 75.0f;

    // Physics & Tricks
    public float GravityMultiplier { get; set; } = 1.0f;
    public float OllieHeightMultiplier { get; set; } = 1.0f;
    public float SpinSpeedMultiplier { get; set; } = 1.0f;
    public float GrindFrictionMultiplier { get; set; } = 1.0f;
    public float PumpStrengthMultiplier { get; set; } = 1.0f;
    public float RunSpeedMultiplier { get; set; } = 1.0f;
    public bool LandingAssist { get; set; } = false;
    public bool NoFallDamage { get; set; } = false;
    public bool NoBail { get; set; } = false;
    public bool InfiniteAirTimer { get; set; } = false;

    // Hall of Meat
    public bool InfiniteHomDuration { get; set; } = false;
    public float RagdollGravityMultiplier { get; set; } = 1.0f;
    public float RagdollLaunchStrength { get; set; } = 14.0f;
    public float RagdollControlMultiplier { get; set; } = 1.0f;
    public float RagdollStiffnessMultiplier { get; set; } = 1.0f;
    public bool Skate2Ragdoll { get; set; } = false;

    // Movement
    public float JumpForce { get; set; } = 8.5f;
    public bool FlyMode { get; set; } = false;
    public float FlySpeed { get; set; } = 16.0f;

    // Hotkeys (Win32 Virtual Key codes)
    public int HotkeyBoost { get; set; } = 0x74;       // F5
    public int HotkeyInstantStop { get; set; } = 0x75; // F6
    public int HotkeyJumpImpulse { get; set; } = 0x76; // F7
    public int HotkeyTriggerHom { get; set; } = 0x77;  // F8
    public int HotkeyRestoreAll { get; set; } = 0x78;  // F9

    // Overlay & App
    public bool AutoAttach { get; set; } = true;
    public bool AlwaysOnTop { get; set; } = false;
    public bool OverlayShowTrail { get; set; } = true;
    public double OverlayOpacity { get; set; } = 0.88;
    public string ControllerStyle { get; set; } = "PlayStation"; // Xbox or PlayStation

    // Right-click pinned settings (protected from Restore All Vanilla)
    public HashSet<string> PinnedKeys { get; set; } = new();

    public List<SavedLocation> SavedLocations { get; set; } = new();

    public bool IsPinned(string key) => PinnedKeys.Contains(key);

    public bool TogglePin(string key)
    {
        if (!PinnedKeys.Add(key))
        {
            PinnedKeys.Remove(key);
            return false;
        }
        return true;
    }

    public void ResetModifiersToVanilla(bool respectPins = true)
    {
        bool Keep(string k) => respectPins && PinnedKeys.Contains(k);

        if (!Keep("SpeedMultiplier")) SpeedMultiplier = 1.0f;
        if (!Keep("PushAccelMultiplier")) PushAccelMultiplier = 1.0f;
        if (!Keep("RollingFrictionMultiplier")) RollingFrictionMultiplier = 1.0f;
        if (!Keep("MomentumRetention")) MomentumRetention = 0.0f;
        if (!Keep("ContinuousAcceleration")) ContinuousAcceleration = false;
        if (!Keep("MaxSpeedLimiterEnabled")) MaxSpeedLimiterEnabled = false;
        if (!Keep("GravityMultiplier")) GravityMultiplier = 1.0f;
        if (!Keep("OllieHeightMultiplier")) OllieHeightMultiplier = 1.0f;
        if (!Keep("SpinSpeedMultiplier")) SpinSpeedMultiplier = 1.0f;
        if (!Keep("GrindFrictionMultiplier")) GrindFrictionMultiplier = 1.0f;
        if (!Keep("PumpStrengthMultiplier")) PumpStrengthMultiplier = 1.0f;
        if (!Keep("RunSpeedMultiplier")) RunSpeedMultiplier = 1.0f;
        if (!Keep("LandingAssist")) LandingAssist = false;
        if (!Keep("NoFallDamage")) NoFallDamage = false;
        if (!Keep("NoBail")) NoBail = false;
        if (!Keep("InfiniteAirTimer")) InfiniteAirTimer = false;
        if (!Keep("InfiniteHomDuration")) InfiniteHomDuration = false;
        if (!Keep("RagdollGravityMultiplier")) RagdollGravityMultiplier = 1.0f;
        if (!Keep("RagdollControlMultiplier")) RagdollControlMultiplier = 1.0f;
        if (!Keep("RagdollStiffnessMultiplier")) RagdollStiffnessMultiplier = 1.0f;
        if (!Keep("Skate2Ragdoll")) Skate2Ragdoll = false;
        if (!Keep("FlyMode")) FlyMode = false;
    }

    public static string KeyName(int vk)
    {
        if (vk == 0) return "Unbound";
        if (vk is >= 0x30 and <= 0x39) return ((char)vk).ToString();          // 0-9
        if (vk is >= 0x41 and <= 0x5A) return ((char)vk).ToString();          // A-Z
        if (vk is >= 0x60 and <= 0x69) return $"Numpad {vk - 0x60}";
        if (vk is >= 0x70 and <= 0x87) return $"F{vk - 0x6F}";                 // F1-F24
        return vk switch
        {
            0x2D => "Insert", 0x2E => "Delete", 0x24 => "Home", 0x23 => "End",
            0x21 => "PageUp", 0x22 => "PageDown", 0x13 => "Pause", 0x91 => "Scroll Lock",
            0x6A => "Numpad *", 0x6B => "Numpad +", 0x6D => "Numpad -", 0x6E => "Numpad .", 0x6F => "Numpad /",
            0x20 => "Space", 0x0D => "Enter", 0x09 => "Tab",
            0x25 => "Left", 0x26 => "Up", 0x27 => "Right", 0x28 => "Down",
            0x04 => "Mouse 3", 0x05 => "Mouse 4", 0x06 => "Mouse 5",
            _ => System.Windows.Input.KeyInterop.KeyFromVirtualKey(vk) is var k && k != System.Windows.Input.Key.None
                ? k.ToString() : $"VK 0x{vk:X2}"
        };
    }

    public void ResetHotkeysToDefaults()
    {
        HotkeyBoost = 0x74; HotkeyInstantStop = 0x75; HotkeyJumpImpulse = 0x76;
        HotkeyTriggerHom = 0x77; HotkeyRestoreAll = 0x78;
    }

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public void SaveTo(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOpts));
    }

    public static TrainerConfig LoadFrom(string path)
    {
        if (!File.Exists(path)) return new TrainerConfig();
        return JsonSerializer.Deserialize<TrainerConfig>(File.ReadAllText(path)) ?? new TrainerConfig();
    }
}
