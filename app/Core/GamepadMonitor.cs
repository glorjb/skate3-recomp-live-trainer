using System.Runtime.InteropServices;

namespace Skate3LiveTrainer.Core;

public readonly record struct GamepadSnapshot(
    bool Connected,
    string DeviceLabel,
    float LeftX, float LeftY,
    float RightX, float RightY,
    float LeftTrigger, float RightTrigger,
    ushort Buttons);

public sealed class GamepadMonitor
{
    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_GAMEPAD
    {
        public ushort wButtons;
        public byte bLeftTrigger;
        public byte bRightTrigger;
        public short sThumbLX;
        public short sThumbLY;
        public short sThumbRX;
        public short sThumbRY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_STATE
    {
        public uint dwPacketNumber;
        public XINPUT_GAMEPAD Gamepad;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOYINFOEX
    {
        public uint dwSize;
        public uint dwFlags;
        public uint dwXpos;
        public uint dwYpos;
        public uint dwZpos;
        public uint dwRpos;
        public uint dwUpos;
        public uint dwVpos;
        public uint dwButtons;
        public uint dwButtonNumber;
        public uint dwPOV;
        public uint dwReserved1;
        public uint dwReserved2;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct JOYCAPSW
    {
        public ushort wMid;
        public ushort wPid;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szPname;
        public uint wXmin, wXmax, wYmin, wYmax, wZmin, wZmax;
        public uint wNumButtons, wPeriodMin, wPeriodMax;
        public uint wRmin, wRmax, wUmin, wUmax, wVmin, wVmax;
        public uint wCaps, wMaxAxes, wNumAxes, wMaxButtons;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szRegKey;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szOEMVxD;
    }

    [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
    private static extern uint XInputGetState(uint dwUserIndex, out XINPUT_STATE pState);

    [DllImport("winmm.dll")]
    private static extern uint joyGetNumDevs();

    [DllImport("winmm.dll")]
    private static extern uint joyGetPosEx(uint uJoyID, ref JOYINFOEX pji);

    [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
    private static extern uint joyGetDevCapsW(uint uJoyID, out JOYCAPSW pjc, uint cbjc);

    private const uint JOY_RETURNALL = 0x00FF;

    public const ushort DPAD_UP = 0x0001;
    public const ushort DPAD_DOWN = 0x0002;
    public const ushort DPAD_LEFT = 0x0004;
    public const ushort DPAD_RIGHT = 0x0008;
    public const ushort START = 0x0010;
    public const ushort BACK = 0x0020;
    public const ushort LTHUMB = 0x0040;
    public const ushort RTHUMB = 0x0080;
    public const ushort LB = 0x0100;
    public const ushort RB = 0x0200;
    public const ushort A = 0x1000;
    public const ushort B = 0x2000;
    public const ushort X = 0x4000;
    public const ushort Y = 0x8000;

    private ushort _prevButtons;
    private int _preferredJoySlot = -1;
    private bool _joyIsSony;
    private string _joyLabel = "HID PAD";
    private uint _joyRestU = 0;
    private uint _joyRestV = 0;
    private bool _joyCalibrated;

    public List<string> InputHistory { get; } = new();
    public Queue<(float X, float Y)> RightStickTrail { get; } = new();
    private const int MaxTrail = 28;
    private const int MaxHistory = 14;

    private static float NormShort(short v)
    {
        float f = v < 0 ? v / 32768f : v / 32767f;
        return MathF.Abs(f) < 0.07f ? 0f : f;
    }

    private static float NormU16(uint v, bool invert = false)
    {
        float f = (v - 32767.5f) / 32767.5f;
        if (invert) f = -f;
        return MathF.Abs(f) < 0.07f ? 0f : Math.Clamp(f, -1f, 1f);
    }

    public GamepadSnapshot Poll(string style = "Xbox")
    {
        // 1. Try XInput first (Xbox 360 / One / Series / DS4Windows)
        try
        {
            for (uint i = 0; i < 4; i++)
            {
                if (XInputGetState(i, out var st) == 0)
                {
                    var g = st.Gamepad;
                    return FinalizeSnapshot(
                        "XINPUT PAD",
                        NormShort(g.sThumbLX), NormShort(g.sThumbLY),
                        NormShort(g.sThumbRX), NormShort(g.sThumbRY),
                        g.bLeftTrigger / 255f, g.bRightTrigger / 255f,
                        g.wButtons, style);
                }
            }
        }
        catch { }

        // 2. Fallback to WinMM HID joystick (Sony DualSense, DualShock 4, Switch Pro, DirectInput)
        try
        {
            if (_preferredJoySlot < 0)
                DiscoverJoySlot();

            if (_preferredJoySlot >= 0)
            {
                var ji = new JOYINFOEX { dwSize = (uint)Marshal.SizeOf<JOYINFOEX>(), dwFlags = JOY_RETURNALL };
                if (joyGetPosEx((uint)_preferredJoySlot, ref ji) == 0)
                {
                    float lx = NormU16(ji.dwXpos, invert: false);
                    float ly = NormU16(ji.dwYpos, invert: true);
                    float rx = NormU16(ji.dwZpos, invert: false);
                    float ry = NormU16(ji.dwRpos, invert: true);

                    ushort btns = 0;
                    uint raw = ji.dwButtons;
                    if (_joyIsSony)
                    {
                        // Standard Sony DualSense / DualShock 4 Windows HID bit mapping
                        if ((raw & (1u << 0)) != 0) btns |= X;      // Square
                        if ((raw & (1u << 1)) != 0) btns |= A;      // Cross
                        if ((raw & (1u << 2)) != 0) btns |= B;      // Circle
                        if ((raw & (1u << 3)) != 0) btns |= Y;      // Triangle
                        if ((raw & (1u << 4)) != 0) btns |= LB;     // L1
                        if ((raw & (1u << 5)) != 0) btns |= RB;     // R1
                        if ((raw & (1u << 8)) != 0) btns |= BACK;   // Create/Share
                        if ((raw & (1u << 9)) != 0) btns |= START;  // Options
                        if ((raw & (1u << 10)) != 0) btns |= LTHUMB;
                        if ((raw & (1u << 11)) != 0) btns |= RTHUMB;
                    }
                    else
                    {
                        if ((raw & (1u << 0)) != 0) btns |= A;
                        if ((raw & (1u << 1)) != 0) btns |= B;
                        if ((raw & (1u << 2)) != 0) btns |= X;
                        if ((raw & (1u << 3)) != 0) btns |= Y;
                        if ((raw & (1u << 4)) != 0) btns |= LB;
                        if ((raw & (1u << 5)) != 0) btns |= RB;
                        if ((raw & (1u << 6)) != 0) btns |= BACK;
                        if ((raw & (1u << 7)) != 0) btns |= START;
                        if ((raw & (1u << 8)) != 0) btns |= LTHUMB;
                        if ((raw & (1u << 9)) != 0) btns |= RTHUMB;
                    }

                    // D-Pad from POV hat (hundredths of degree; 65535 = centered)
                    if (ji.dwPOV < 36000)
                    {
                        if (ji.dwPOV >= 31500 || ji.dwPOV <= 4500) btns |= DPAD_UP;
                        if (ji.dwPOV >= 4500 && ji.dwPOV <= 13500) btns |= DPAD_RIGHT;
                        if (ji.dwPOV >= 13500 && ji.dwPOV <= 22500) btns |= DPAD_DOWN;
                        if (ji.dwPOV >= 22500 && ji.dwPOV <= 31500) btns |= DPAD_LEFT;
                    }

                    // Auto-calibrate trigger rest values (0 or 32767 depending on HID report)
                    bool l2Dig = _joyIsSony && (raw & (1u << 6)) != 0;
                    bool r2Dig = _joyIsSony && (raw & (1u << 7)) != 0;
                    if (!_joyCalibrated && !l2Dig && !r2Dig)
                    {
                        _joyRestU = ji.dwUpos;
                        _joyRestV = ji.dwVpos;
                        _joyCalibrated = true;
                    }

                    float lt = ComputeTrigger(ji.dwUpos, _joyRestU, l2Dig);
                    float rt = ComputeTrigger(ji.dwVpos, _joyRestV, r2Dig);

                    return FinalizeSnapshot(_joyLabel, lx, ly, rx, ry, lt, rt, btns, style);
                }
                else
                {
                    _preferredJoySlot = -1;
                    _joyCalibrated = false;
                }
            }
        }
        catch { }

        _prevButtons = 0;
        return new GamepadSnapshot(false, "NO CONTROLLER", 0, 0, 0, 0, 0, 0, 0);
    }

    private static float ComputeTrigger(uint cur, uint rest, bool digitalPressed)
    {
        float analog;
        if (rest > 20000)
            analog = Math.Clamp((cur - (float)rest) / MathF.Max(1f, 65535f - rest), 0f, 1f);
        else
            analog = Math.Clamp(cur / 65535f, 0f, 1f);
        if (digitalPressed && analog < 0.25f) return 1.0f;
        return analog < 0.04f ? 0f : analog;
    }

    private void DiscoverJoySlot()
    {
        uint count = Math.Min(joyGetNumDevs(), 16u);
        int bestSlot = -1;
        bool bestSony = false;
        string bestLabel = "HID PAD";

        for (uint i = 0; i < count; i++)
        {
            var ji = new JOYINFOEX { dwSize = (uint)Marshal.SizeOf<JOYINFOEX>(), dwFlags = JOY_RETURNALL };
            if (joyGetPosEx(i, ref ji) != 0) continue;

            if (joyGetDevCapsW(i, out var caps, (uint)Marshal.SizeOf<JOYCAPSW>()) == 0)
            {
                // Skip virtual vJoy (0x1234:0xBEAD) if a real controller exists
                bool isVjoy = caps.wMid == 0x1234 && caps.wPid == 0xBEAD;
                bool isSony = caps.wMid == 0x054C;
                string label = isSony
                    ? (caps.wPid is 0x0CE6 or 0x0DF2 ? "DUALSENSE (HID)" : "DUALSHOCK (HID)")
                    : $"HID PAD ({caps.wMid:X4}:{caps.wPid:X4})";

                if (isSony)
                {
                    bestSlot = (int)i;
                    bestSony = true;
                    bestLabel = label;
                    break;
                }
                if (bestSlot < 0 || (!isVjoy && bestLabel.Contains("1234")))
                {
                    bestSlot = (int)i;
                    bestSony = false;
                    bestLabel = label;
                }
            }
        }

        _preferredJoySlot = bestSlot;
        _joyIsSony = bestSony;
        _joyLabel = bestLabel;
        _joyCalibrated = false;
    }

    private GamepadSnapshot FinalizeSnapshot(string label, float lx, float ly, float rx, float ry, float lt, float rt, ushort buttons, string style)
    {
        RightStickTrail.Enqueue((rx, ry));
        while (RightStickTrail.Count > MaxTrail) RightStickTrail.Dequeue();

        ushort pressed = (ushort)(buttons & ~_prevButtons);
        if (pressed != 0) RecordPressed(pressed, style);
        _prevButtons = buttons;

        return new GamepadSnapshot(true, label, lx, ly, rx, ry, lt, rt, buttons);
    }

    private void RecordPressed(ushort mask, string style)
    {
        bool ps = style == "PlayStation" || _joyIsSony;
        void Add(ushort bit, string xb, string psName)
        {
            if ((mask & bit) != 0)
            {
                InputHistory.Insert(0, $"{DateTime.Now:HH:mm:ss}  {(ps ? psName : xb)}");
                if (InputHistory.Count > MaxHistory) InputHistory.RemoveAt(InputHistory.Count - 1);
            }
        }
        Add(A, "A (Push)", "Cross (Push)");
        Add(X, "X (Mongo Push)", "Square (Mongo)");
        Add(B, "B (Brake)", "Circle (Brake)");
        Add(Y, "Y (Get Off)", "Triangle (Get Off)");
        Add(LB, "LB (Grab)", "L1 (Grab)");
        Add(RB, "RB (Grab)", "R1 (Grab)");
        Add(DPAD_UP, "D-Up (Marker)", "D-Up (Marker)");
        Add(DPAD_DOWN, "D-Down", "D-Down");
        Add(LTHUMB, "L3", "L3");
        Add(RTHUMB, "R3", "R3");
    }
}
