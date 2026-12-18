using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ultimate2CStudio.Models;

namespace Ultimate2CStudio.Services;

public class ProfileStore
{
    private readonly string _baseDir;
    private readonly string _profilesPath;
    private readonly string _settingsPath;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public List<Profile> Profiles { get; private set; } = new();
    public AppSettings Settings { get; private set; } = new();

    public ProfileStore()
    {
        _baseDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Ultimate2CStudio");
        Directory.CreateDirectory(_baseDir);
        _profilesPath = Path.Combine(_baseDir, "profiles.json");
        _settingsPath = Path.Combine(_baseDir, "settings.json");
        Load();
    }

    public string StorageFolder => _baseDir;

    public void Load()
    {
        try
        {
            if (File.Exists(_settingsPath))
                Settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_settingsPath), JsonOpts) ?? new();
        }
        catch { Settings = new(); }

        try
        {
            if (File.Exists(_profilesPath))
                Profiles = JsonSerializer.Deserialize<List<Profile>>(File.ReadAllText(_profilesPath), JsonOpts) ?? new();
        }
        catch { Profiles = new(); }

        if (Profiles.Count == 0)
        {
            Profiles = CreateDefaultProfiles();
            Settings.ActiveProfileId = Profiles[0].Id;
            Save();
        }
        if (string.IsNullOrEmpty(Settings.ActiveProfileId) || !Profiles.Any(p => p.Id == Settings.ActiveProfileId))
        {
            Settings.ActiveProfileId = Profiles[0].Id;
        }
    }

    public void Save()
    {
        try
        {
            File.WriteAllText(_profilesPath, JsonSerializer.Serialize(Profiles, JsonOpts));
            File.WriteAllText(_settingsPath, JsonSerializer.Serialize(Settings, JsonOpts));
        }
        catch { }
    }

    public Profile GetActiveProfile()
    {
        return Profiles.FirstOrDefault(p => p.Id == Settings.ActiveProfileId) ?? Profiles[0];
    }

    public void ExportProfile(Profile profile, string filePath)
    {
        File.WriteAllText(filePath, JsonSerializer.Serialize(profile, JsonOpts));
    }

    public Profile ImportProfile(string filePath)
    {
        var p = JsonSerializer.Deserialize<Profile>(File.ReadAllText(filePath), JsonOpts)
                ?? throw new InvalidDataException("Invalid profile JSON.");
        p.Id = Guid.NewGuid().ToString("N")[..8];
        p.Name += " (Imported)";
        Profiles.Add(p);
        Save();
        return p;
    }

    private static List<Profile> CreateDefaultProfiles()
    {
        var def = new Profile
        {
            Id = "default",
            Name = "Default (Pass-Through)",
            Description = "Zero-interference XInput pass-through with balanced deadzones and live telemetry.",
            LeftStick = new StickConfig { Mode = StickMode.PassThrough, InnerDeadzone = 0.06, OuterDeadzone = 0.98, Curve = CurvePreset.Linear, CurveExponent = 1.0 },
            RightStick = new StickConfig { Mode = StickMode.PassThrough, InnerDeadzone = 0.06, OuterDeadzone = 0.98, Curve = CurvePreset.Linear, CurveExponent = 1.0 },
            Macros = new List<MacroDefinition>
            {
                new()
                {
                    Name = "Double Jump / Tap",
                    Steps = new List<MacroStep>
                    {
                        new() { Kind = ActionKind.Key, Value = "32", DisplayName = "Space", IsKeyDown = true, DelayMs = 35 },
                        new() { Kind = ActionKind.Key, Value = "32", DisplayName = "Space", IsKeyDown = false, DelayMs = 80 },
                        new() { Kind = ActionKind.Key, Value = "32", DisplayName = "Space", IsKeyDown = true, DelayMs = 35 },
                        new() { Kind = ActionKind.Key, Value = "32", DisplayName = "Space", IsKeyDown = false, DelayMs = 10 },
                    }
                }
            }
        };

        var desktop = new Profile
        {
            Id = "desktop-mouse",
            Name = "Desktop Mouse & Media",
            Description = "Left stick moves cursor, Right stick scrolls, A/B = Left/Right click, D-Pad = Volume/Media.",
            LeftStick = new StickConfig { Mode = StickMode.MouseCursor, InnerDeadzone = 0.12, OuterDeadzone = 0.98, Curve = CurvePreset.Smooth, CurveExponent = 1.8, Sensitivity = 14.0 },
            RightStick = new StickConfig { Mode = StickMode.MouseScroll, InnerDeadzone = 0.18, OuterDeadzone = 0.98, Curve = CurvePreset.Linear, Sensitivity = 120.0 },
            Mappings = new Dictionary<ControllerInput, MappingAction>
            {
                [ControllerInput.A] = new() { Kind = ActionKind.MouseButton, Value = "Left", DisplayName = "Mouse Left Click" },
                [ControllerInput.B] = new() { Kind = ActionKind.MouseButton, Value = "Right", DisplayName = "Mouse Right Click" },
                [ControllerInput.X] = new() { Kind = ActionKind.MouseButton, Value = "Middle", DisplayName = "Mouse Middle Click" },
                [ControllerInput.Y] = new() { Kind = ActionKind.Key, Value = "13", DisplayName = "Enter" },
                [ControllerInput.LB] = new() { Kind = ActionKind.MouseButton, Value = "X1", DisplayName = "Browser Back" },
                [ControllerInput.RB] = new() { Kind = ActionKind.MouseButton, Value = "X2", DisplayName = "Browser Forward" },
                [ControllerInput.Back] = new() { Kind = ActionKind.Key, Value = "27", DisplayName = "Escape" },
                [ControllerInput.Start] = new() { Kind = ActionKind.Key, Value = "9", DisplayName = "Tab", Modifiers = new() { 0x12 } },
                [ControllerInput.DPadUp] = new() { Kind = ActionKind.MediaKey, Value = "175", DisplayName = "Volume Up", Behavior = TriggerBehavior.Turbo, TurboRateHz = 10 },
                [ControllerInput.DPadDown] = new() { Kind = ActionKind.MediaKey, Value = "174", DisplayName = "Volume Down", Behavior = TriggerBehavior.Turbo, TurboRateHz = 10 },
                [ControllerInput.DPadLeft] = new() { Kind = ActionKind.MediaKey, Value = "177", DisplayName = "Previous Track" },
                [ControllerInput.DPadRight] = new() { Kind = ActionKind.MediaKey, Value = "176", DisplayName = "Next Track" },
                [ControllerInput.LS] = new() { Kind = ActionKind.MediaKey, Value = "179", DisplayName = "Play / Pause" },
                [ControllerInput.RS] = new() { Kind = ActionKind.MediaKey, Value = "173", DisplayName = "Mute" },
            }
        };

        var fps = new Profile
        {
            Id = "fps-precision",
            Name = "FPS Precision & Turbo",
            Description = "Tight deadzones, precision right-stick aim curve, WASD left stick, and rapid-fire RT turbo preset.",
            LeftStick = new StickConfig { Mode = StickMode.Wasd, InnerDeadzone = 0.05, OuterDeadzone = 0.95, Curve = CurvePreset.Aggressive, CurveExponent = 0.7 },
            RightStick = new StickConfig { Mode = StickMode.MouseCursor, InnerDeadzone = 0.04, OuterDeadzone = 0.98, Curve = CurvePreset.Precision, CurveExponent = 2.0, Sensitivity = 22.0 },
            Mappings = new Dictionary<ControllerInput, MappingAction>
            {
                [ControllerInput.RT] = new() { Kind = ActionKind.MouseButton, Value = "Left", DisplayName = "Fire (Turbo 14Hz)", Behavior = TriggerBehavior.Turbo, TurboRateHz = 14 },
                [ControllerInput.LT] = new() { Kind = ActionKind.MouseButton, Value = "Right", DisplayName = "ADS / Aim" },
                [ControllerInput.A] = new() { Kind = ActionKind.Key, Value = "32", DisplayName = "Space" },
                [ControllerInput.B] = new() { Kind = ActionKind.Key, Value = "67", DisplayName = "C (Crouch)" },
                [ControllerInput.X] = new() { Kind = ActionKind.Key, Value = "82", DisplayName = "R (Reload)" },
                [ControllerInput.Y] = new() { Kind = ActionKind.Key, Value = "49", DisplayName = "1" },
                [ControllerInput.LS] = new() { Kind = ActionKind.Key, Value = "16", DisplayName = "Shift (Sprint)" },
            }
        };

        return new List<Profile> { def, desktop, fps };
    }
}
