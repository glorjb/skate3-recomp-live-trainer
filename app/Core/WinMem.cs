using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Skate3LiveTrainer.Core;

public sealed class WinMem : IDisposable
{
    public const ulong GuestBase = 0x100000000UL;
    private const uint PROCESS_VM_OPERATION = 0x0008;
    private const uint PROCESS_VM_READ = 0x0010;
    private const uint PROCESS_VM_WRITE = 0x0020;
    private const uint PROCESS_QUERY_INFORMATION = 0x0400;
    private const uint STILL_ACTIVE = 259;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, [Out] byte[] lpBuffer, nuint nSize, out nuint lpNumberOfBytesRead);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, nuint nSize, out nuint lpNumberOfBytesWritten);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref uint lpdwSize);

    [DllImport("user32.dll")]
    public static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    // True when the game window (this attached process) has keyboard focus.
    public bool IsForeground()
    {
        IntPtr h = GetForegroundWindow();
        if (h == IntPtr.Zero) return false;
        GetWindowThreadProcessId(h, out uint pid);
        return pid == (uint)Pid;
    }

    private IntPtr _handle;
    public int Pid { get; }
    public string ExePath { get; }

    public WinMem(int pid)
    {
        Pid = pid;
        _handle = OpenProcess(PROCESS_QUERY_INFORMATION | PROCESS_VM_OPERATION | PROCESS_VM_READ | PROCESS_VM_WRITE, false, pid);
        if (_handle == IntPtr.Zero)
            throw new IOException($"OpenProcess failed for PID {pid} (Win32 {Marshal.GetLastWin32Error()}).");

        var sb = new StringBuilder(1024);
        uint sz = (uint)sb.Capacity;
        if (!QueryFullProcessImageNameW(_handle, 0, sb, ref sz))
        {
            Close();
            throw new IOException($"QueryFullProcessImageNameW failed (Win32 {Marshal.GetLastWin32Error()}).");
        }
        ExePath = sb.ToString();
        if (!string.Equals(Path.GetFileName(ExePath), "skate3.exe", StringComparison.OrdinalIgnoreCase))
        {
            Close();
            throw new InvalidOperationException($"Refusing to attach to non-Skate3 process: {ExePath}");
        }
    }

    public static int? FindSkate3Pid()
    {
        foreach (var p in Process.GetProcessesByName("skate3"))
        {
            try
            {
                if (!p.HasExited) return p.Id;
            }
            catch { }
            finally { p.Dispose(); }
        }
        return null;
    }

    public bool IsAlive => _handle != IntPtr.Zero && GetExitCodeProcess(_handle, out uint code) && code == STILL_ACTIVE;

    public static bool ValidGuestPtr(uint addr) => addr >= 0x10000 && addr < 0xFFFF0000 && (addr & 3) == 0;

    public bool TryRead(uint guestAddr, byte[] buffer)
    {
        if (_handle == IntPtr.Zero || guestAddr < 0x10000 || (ulong)guestAddr + (ulong)buffer.Length > 0x100000000UL)
            return false;
        return ReadProcessMemory(_handle, (IntPtr)(GuestBase + guestAddr), buffer, (nuint)buffer.Length, out nuint got)
               && got == (nuint)buffer.Length;
    }

    public byte[] ReadExact(uint guestAddr, int size)
    {
        var buf = new byte[size];
        if (!TryRead(guestAddr, buf))
            throw new IOException($"ReadProcessMemory failed at guest 0x{guestAddr:X8} ({size}B)");
        return buf;
    }

    public bool TryWrite(uint guestAddr, byte[] data)
    {
        if (_handle == IntPtr.Zero || guestAddr < 0x10000 || (ulong)guestAddr + (ulong)data.Length > 0x100000000UL)
            return false;
        return WriteProcessMemory(_handle, (IntPtr)(GuestBase + guestAddr), data, (nuint)data.Length, out nuint written)
               && written == (nuint)data.Length;
    }

    public void WriteExact(uint guestAddr, byte[] data)
    {
        if (!TryWrite(guestAddr, data))
            throw new IOException($"WriteProcessMemory failed at guest 0x{guestAddr:X8} ({data.Length}B, Win32 {Marshal.GetLastWin32Error()})");
    }

    public uint ReadU32(uint addr) => BinaryPrimitives.ReadUInt32BigEndian(ReadExact(addr, 4));
    public float ReadF32(uint addr) => BinaryPrimitives.ReadSingleBigEndian(ReadExact(addr, 4));
    public byte ReadU8(uint addr) => ReadExact(addr, 1)[0];

    public void WriteU32(uint addr, uint val)
    {
        var b = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(b, val);
        WriteExact(addr, b);
    }

    public void WriteF32(uint addr, float val)
    {
        var b = new byte[4];
        BinaryPrimitives.WriteSingleBigEndian(b, val);
        WriteExact(addr, b);
    }

    public void WriteU8(uint addr, byte val) => WriteExact(addr, new[] { val });

    public (float X, float Y, float Z) ReadVec3(uint addr)
    {
        var b = ReadExact(addr, 12);
        return (
            BinaryPrimitives.ReadSingleBigEndian(b.AsSpan(0, 4)),
            BinaryPrimitives.ReadSingleBigEndian(b.AsSpan(4, 4)),
            BinaryPrimitives.ReadSingleBigEndian(b.AsSpan(8, 4))
        );
    }

    public void WriteVec3(uint addr, float x, float y, float z)
    {
        var b = new byte[12];
        BinaryPrimitives.WriteSingleBigEndian(b.AsSpan(0, 4), x);
        BinaryPrimitives.WriteSingleBigEndian(b.AsSpan(4, 4), y);
        BinaryPrimitives.WriteSingleBigEndian(b.AsSpan(8, 4), z);
        WriteExact(addr, b);
    }

    public float[] ReadFloats(uint addr, int count)
    {
        var b = ReadExact(addr, count * 4);
        var res = new float[count];
        for (int i = 0; i < count; i++)
            res[i] = BinaryPrimitives.ReadSingleBigEndian(b.AsSpan(i * 4, 4));
        return res;
    }

    public void WriteFloats(uint addr, float[] vals)
    {
        var b = new byte[vals.Length * 4];
        for (int i = 0; i < vals.Length; i++)
            BinaryPrimitives.WriteSingleBigEndian(b.AsSpan(i * 4, 4), vals[i]);
        WriteExact(addr, b);
    }

    public void Close()
    {
        if (_handle != IntPtr.Zero)
        {
            CloseHandle(_handle);
            _handle = IntPtr.Zero;
        }
    }

    public void Dispose() => Close();
}
