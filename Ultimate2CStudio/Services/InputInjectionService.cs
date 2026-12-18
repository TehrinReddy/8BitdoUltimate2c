using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Ultimate2CStudio.Services;

public static class InputInjectionService
{
    private const uint INPUT_MOUSE = 0;
    private const uint INPUT_KEYBOARD = 1;

    private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint KEYEVENTF_SCANCODE = 0x0008;

    private const uint MOUSEEVENTF_MOVE = 0x0001;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
    private const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
    private const uint MOUSEEVENTF_XDOWN = 0x0080;
    private const uint MOUSEEVENTF_XUP = 0x0100;
    private const uint MOUSEEVENTF_WHEEL = 0x0800;

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint uCode, uint uMapType);

    [DllImport("user32.dll")]
    public static extern short GetAsyncKeyState(int vKey);

    private static readonly HashSet<int> ExtendedKeys = new()
    {
        0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2D, 0x2E, // PgUp/Dn/End/Home/Arrows/Ins/Del
        0x5B, 0x5C, 0xA3, 0xA5, 0xB0, 0xB1, 0xB2, 0xB3, 0xAD, 0xAE, 0xAF // Win/RCtrl/RAlt/Media
    };

    public static void KeyDown(int vk) => SendKey(vk, false);
    public static void KeyUp(int vk) => SendKey(vk, true);

    public static void SendKey(int vk, bool keyUp)
    {
        uint flags = keyUp ? KEYEVENTF_KEYUP : 0;
        if (ExtendedKeys.Contains(vk)) flags |= KEYEVENTF_EXTENDEDKEY;
        ushort scan = (ushort)MapVirtualKey((uint)vk, 0);

        var input = new INPUT
        {
            type = INPUT_KEYBOARD,
            U = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = (ushort)vk,
                    wScan = scan,
                    dwFlags = flags
                }
            }
        };
        SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>());
    }

    public static void TapKey(int vk, IEnumerable<int>? modifiers = null)
    {
        if (modifiers != null)
            foreach (int mod in modifiers) KeyDown(mod);
        KeyDown(vk);
        KeyUp(vk);
        if (modifiers != null)
            foreach (int mod in modifiers) KeyUp(mod);
    }

    public static void MouseMove(int dx, int dy)
    {
        if (dx == 0 && dy == 0) return;
        var input = new INPUT
        {
            type = INPUT_MOUSE,
            U = new InputUnion { mi = new MOUSEINPUT { dx = dx, dy = dy, dwFlags = MOUSEEVENTF_MOVE } }
        };
        SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>());
    }

    public static void MouseWheel(int delta)
    {
        if (delta == 0) return;
        var input = new INPUT
        {
            type = INPUT_MOUSE,
            U = new InputUnion { mi = new MOUSEINPUT { mouseData = unchecked((uint)delta), dwFlags = MOUSEEVENTF_WHEEL } }
        };
        SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>());
    }

    public static void MouseButton(string button, bool down)
    {
        uint flag = button switch
        {
            "Left" => down ? MOUSEEVENTF_LEFTDOWN : MOUSEEVENTF_LEFTUP,
            "Right" => down ? MOUSEEVENTF_RIGHTDOWN : MOUSEEVENTF_RIGHTUP,
            "Middle" => down ? MOUSEEVENTF_MIDDLEDOWN : MOUSEEVENTF_MIDDLEUP,
            "X1" => down ? MOUSEEVENTF_XDOWN : MOUSEEVENTF_XUP,
            "X2" => down ? MOUSEEVENTF_XDOWN : MOUSEEVENTF_XUP,
            _ => 0
        };
        uint data = button switch { "X1" => 1, "X2" => 2, _ => 0 };
        if (flag == 0) return;
        var input = new INPUT
        {
            type = INPUT_MOUSE,
            U = new InputUnion { mi = new MOUSEINPUT { mouseData = data, dwFlags = flag } }
        };
        SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>());
    }

    public static readonly List<(int Vk, string Name)> CommonKeys = new()
    {
        (0x20, "Space"), (0x0D, "Enter"), (0x1B, "Escape"), (0x09, "Tab"), (0x08, "Backspace"),
        (0x10, "Shift"), (0x11, "Ctrl"), (0x12, "Alt"),
        (0x25, "Left Arrow"), (0x26, "Up Arrow"), (0x27, "Right Arrow"), (0x28, "Down Arrow"),
        (0x57, "W"), (0x41, "A"), (0x53, "S"), (0x44, "D"),
        (0x51, "Q"), (0x45, "E"), (0x52, "R"), (0x46, "F"), (0x47, "G"), (0x43, "C"), (0x56, "V"), (0x58, "X"), (0x5A, "Z"),
        (0x49, "I"), (0x4A, "J"), (0x4B, "K"), (0x4C, "L"), (0x4D, "M"), (0x4E, "N"), (0x50, "P"), (0x54, "T"), (0x55, "U"),
        (0x31, "1"), (0x32, "2"), (0x33, "3"), (0x34, "4"), (0x35, "5"), (0x36, "6"), (0x37, "7"), (0x38, "8"), (0x39, "9"), (0x30, "0"),
        (0x70, "F1"), (0x71, "F2"), (0x72, "F3"), (0x73, "F4"), (0x74, "F5"), (0x75, "F6"),
        (0x76, "F7"), (0x77, "F8"), (0x78, "F9"), (0x79, "F10"), (0x7A, "F11"), (0x7B, "F12"),
        (0x21, "Page Up"), (0x22, "Page Down"), (0x24, "Home"), (0x23, "End"), (0x2D, "Insert"), (0x2E, "Delete"),
    };

    public static readonly List<(int Vk, string Name)> MediaKeys = new()
    {
        (0xB3, "Play / Pause"),
        (0xB0, "Next Track"),
        (0xB1, "Previous Track"),
        (0xB2, "Stop"),
        (0xAF, "Volume Up"),
        (0xAE, "Volume Down"),
        (0xAD, "Mute"),
    };

    public static string GetKeyName(int vk)
    {
        foreach (var k in CommonKeys) if (k.Vk == vk) return k.Name;
        foreach (var k in MediaKeys) if (k.Vk == vk) return k.Name;
        return $"VK_0x{vk:X2}";
    }
}
