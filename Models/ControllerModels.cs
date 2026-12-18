using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Ultimate2CStudio.Models;

public enum ControllerInput
{
    A, B, X, Y,
    LB, RB,
    LT, RT,
    LS, RS,
    Back, Start, Guide,
    DPadUp, DPadDown, DPadLeft, DPadRight,
    // Virtual / composite
    LeftStickUp, LeftStickDown, LeftStickLeft, LeftStickRight,
    RightStickUp, RightStickDown, RightStickLeft, RightStickRight
}

public enum ActionKind
{
    None,
    Key,
    MouseButton,
    MouseWheel,
    MediaKey,
    Macro
}

public enum TriggerBehavior
{
    Hold,
    Toggle,
    Turbo
}

public enum StickMode
{
    PassThrough,
    Wasd,
    ArrowKeys,
    MouseCursor,
    MouseScroll
}

public enum CurvePreset
{
    Linear,
    Aggressive,
    Precision,
    Smooth,
    CustomPower
}

public enum DeadzoneMode
{
    Radial,
    Axial
}

public class MappingAction
{
    public ActionKind Kind { get; set; } = ActionKind.None;
    /// <summary>Virtual-Key code (for Key/MediaKey), or MouseButton name ("Left","Right","Middle","X1","X2"), or Wheel ("Up","Down"), or Macro Id.</summary>
    public string Value { get; set; } = "";
    /// <summary>Optional modifier VK codes for Key combos (e.g., Ctrl=0x11, Shift=0x10, Alt=0x12).</summary>
    public List<int> Modifiers { get; set; } = new();
    public string DisplayName { get; set; } = "None";
    public TriggerBehavior Behavior { get; set; } = TriggerBehavior.Hold;
    /// <summary>Turbo repeats per second (2 - 30).</summary>
    public double TurboRateHz { get; set; } = 12.0;

    public MappingAction Clone() => new()
    {
        Kind = Kind,
        Value = Value,
        Modifiers = new List<int>(Modifiers),
        DisplayName = DisplayName,
        Behavior = Behavior,
        TurboRateHz = TurboRateHz
    };
}

public class StickConfig
{
    public StickMode Mode { get; set; } = StickMode.PassThrough;
    public double InnerDeadzone { get; set; } = 0.08;
    public double OuterDeadzone { get; set; } = 0.98;
    public double AntiDeadzone { get; set; } = 0.0;
    public DeadzoneMode DeadzoneType { get; set; } = DeadzoneMode.Radial;
    public CurvePreset Curve { get; set; } = CurvePreset.Linear;
    public double CurveExponent { get; set; } = 1.0;
    public double Sensitivity { get; set; } = 18.0; // px per tick for MouseCursor or speed factor
    public bool InvertX { get; set; }
    public bool InvertY { get; set; }

    public StickConfig Clone() => new()
    {
        Mode = Mode,
        InnerDeadzone = InnerDeadzone,
        OuterDeadzone = OuterDeadzone,
        AntiDeadzone = AntiDeadzone,
        DeadzoneType = DeadzoneType,
        Curve = Curve,
        CurveExponent = CurveExponent,
        Sensitivity = Sensitivity,
        InvertX = InvertX,
        InvertY = InvertY
    };
}

public class TriggerConfig
{
    public double InnerDeadzone { get; set; } = 0.05;
    public double OuterDeadzone { get; set; } = 0.98;
    public double DigitalThreshold { get; set; } = 0.45;
    public double CurveExponent { get; set; } = 1.0;

    public TriggerConfig Clone() => new()
    {
        InnerDeadzone = InnerDeadzone,
        OuterDeadzone = OuterDeadzone,
        DigitalThreshold = DigitalThreshold,
        CurveExponent = CurveExponent
    };
}

public class MacroStep
{
    public ActionKind Kind { get; set; } = ActionKind.Key;
    public string Value { get; set; } = "65"; // 'A'
    public string DisplayName { get; set; } = "A";
    public bool IsKeyDown { get; set; } = true;
    public int DelayMs { get; set; } = 50;
}

public class MacroDefinition
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "New Macro";
    public List<MacroStep> Steps { get; set; } = new();
    public bool LoopWhileHeld { get; set; }
}

public class Profile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "Default";
    public string Description { get; set; } = "Standard controller profile";
    public string? AutoSwitchProcess { get; set; }
    public Dictionary<ControllerInput, MappingAction> Mappings { get; set; } = new();
    public StickConfig LeftStick { get; set; } = new();
    public StickConfig RightStick { get; set; } = new();
    public TriggerConfig LeftTrigger { get; set; } = new();
    public TriggerConfig RightTrigger { get; set; } = new();
    public List<MacroDefinition> Macros { get; set; } = new();
    public double RumbleScale { get; set; } = 1.0;
}

public class AppSettings
{
    public int TargetPollingHz { get; set; } = 500;
    public bool MappingEnabled { get; set; }
    public bool AutoSwitchProfiles { get; set; }
    public string ActiveProfileId { get; set; } = "";
    public int PanicStopVirtualKey { get; set; } = 0x7B; // F12
}

public struct ControllerSnapshot
{
    public bool Connected;
    public int UserIndex;
    public uint PacketNumber;
    public ushort Buttons;
    public byte LeftTriggerRaw;
    public byte RightTriggerRaw;
    public short LeftXRaw;
    public short LeftYRaw;
    public short RightXRaw;
    public short RightYRaw;

    public float LeftTrigger => LeftTriggerRaw / 255f;
    public float RightTrigger => RightTriggerRaw / 255f;
    public float LeftX => NormalizeAxis(LeftXRaw);
    public float LeftY => NormalizeAxis(LeftYRaw);
    public float RightX => NormalizeAxis(RightXRaw);
    public float RightY => NormalizeAxis(RightYRaw);

    public long TimestampTicks;
    public double DeltaMs;

    private static float NormalizeAxis(short raw)
    {
        if (raw >= 0) return raw / 32767f;
        return raw / 32768f;
    }

    public bool IsPressed(ControllerInput input) => input switch
    {
        ControllerInput.DPadUp => (Buttons & 0x0001) != 0,
        ControllerInput.DPadDown => (Buttons & 0x0002) != 0,
        ControllerInput.DPadLeft => (Buttons & 0x0004) != 0,
        ControllerInput.DPadRight => (Buttons & 0x0008) != 0,
        ControllerInput.Start => (Buttons & 0x0010) != 0,
        ControllerInput.Back => (Buttons & 0x0020) != 0,
        ControllerInput.LS => (Buttons & 0x0040) != 0,
        ControllerInput.RS => (Buttons & 0x0080) != 0,
        ControllerInput.LB => (Buttons & 0x0100) != 0,
        ControllerInput.RB => (Buttons & 0x0200) != 0,
        ControllerInput.Guide => (Buttons & 0x0400) != 0,
        ControllerInput.A => (Buttons & 0x1000) != 0,
        ControllerInput.B => (Buttons & 0x2000) != 0,
        ControllerInput.X => (Buttons & 0x4000) != 0,
        ControllerInput.Y => (Buttons & 0x8000) != 0,
        ControllerInput.LT => LeftTrigger > 0.45f,
        ControllerInput.RT => RightTrigger > 0.45f,
        ControllerInput.LeftStickUp => LeftY > 0.5f,
        ControllerInput.LeftStickDown => LeftY < -0.5f,
        ControllerInput.LeftStickLeft => LeftX < -0.5f,
        ControllerInput.LeftStickRight => LeftX > 0.5f,
        ControllerInput.RightStickUp => RightY > 0.5f,
        ControllerInput.RightStickDown => RightY < -0.5f,
        ControllerInput.RightStickLeft => RightX < -0.5f,
        ControllerInput.RightStickRight => RightX > 0.5f,
        _ => false
    };
}

public class BatteryInfo
{
    public string DeviceType { get; set; } = "Unknown";
    public string Level { get; set; } = "Unknown";
    public int PercentEstimate { get; set; } = -1;
}

public class HidDeviceInfo
{
    public ushort VendorId { get; set; }
    public ushort ProductId { get; set; }
    public ushort VersionNumber { get; set; }
    public string ProductName { get; set; } = "";
    public string Manufacturer { get; set; } = "";
    public string SerialNumber { get; set; } = "";
    public ushort UsagePage { get; set; }
    public ushort Usage { get; set; }
    public ushort InputReportLength { get; set; }
    public ushort OutputReportLength { get; set; }
    public ushort FeatureReportLength { get; set; }
    public string DevicePath { get; set; } = "";

    public string Role => (ProductId, UsagePage, Usage) switch
    {
        (0x310A, 0xFF7A, _) => "Vendor Config Channel (MI_02)",
        (0x310A, 0x0001, 0x0005) => "XInput Gamepad (IG_02)",
        (0x310A, 0x0001, 0x0006) => "Hardware Keyboard (MI_01)",
        (0x310A, 0x0001, 0x0002) => "Hardware Mouse (MI_01)",
        (0x310A, 0x000C, 0x0001) => "Consumer Media Keys (MI_01)",
        (0x301C, 0xFFA0, _) => "2.4GHz Wireless Dongle (IDLE/Config)",
        _ => $"HID 0x{UsagePage:X4}:0x{Usage:X4}"
    };

    public string VidPid => $"{VendorId:X4}:{ProductId:X4}";
    public string HexUsage => $"0x{UsagePage:X4} / 0x{Usage:X4}";
    public string Lengths => $"In:{InputReportLength} Out:{OutputReportLength} Feat:{FeatureReportLength}";
    public string VersionFormatted => $"{(VersionNumber >> 8):X}.{(VersionNumber & 0xFF):X2}";
    public bool IsVendorChannel => UsagePage >= 0xFF00;
}

public class PacketLogEntry
{
    public DateTime Timestamp { get; set; } = DateTime.Now;
    public string Direction { get; set; } = "RX";
    public string Device { get; set; } = "";
    public int Length { get; set; }
    public string HexData { get; set; } = "";
    public string AsciiData { get; set; } = "";
    public string TimeText => Timestamp.ToString("HH:mm:ss.fff");
}

public class InputEventEntry
{
    public DateTime Timestamp { get; set; } = DateTime.Now;
    public string Source { get; set; } = "";
    public string State { get; set; } = "";
    public string Detail { get; set; } = "";
    public string TimeText => Timestamp.ToString("HH:mm:ss.fff");
}
