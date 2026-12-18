# Ultimate2C Studio

Ultimate2C Studio is a Windows desktop control center for the 8BitDo Ultimate 2C Wireless Controller. It combines live XInput telemetry, button remapping, stick and trigger tuning, macro recording, rumble testing, HID inspection, and profile management in a WPF application.

## Features

- **Live dashboard** - View controller state, button presses, trigger positions, stick axes, packet rate, input interval, battery status, and XInput polling statistics.
- **Button remapper** - Map controller inputs to keyboard keys, mouse buttons, mouse wheel actions, media keys, or macros.
- **Trigger behaviors** - Configure hold, toggle, or turbo behavior.
- **Stick and trigger tuning** - Adjust deadzones, response curves, sensitivity, axis inversion, and analog-to-digital thresholds.
- **Stick modes** - Use pass-through, WASD, arrow keys, mouse cursor movement, or mouse scrolling.
- **Macro Studio** - Create macros, record controller input sequences, and test them with loop-while-held support.
- **Telemetry** - Analyze stick circularity and drift, display stick response curves, and test rumble patterns.
- **HID and packet lab** - Enumerate 8BitDo HID interfaces, passively listen for reports, inspect raw packets, and send raw vendor reports.
- **Profiles** - Create, duplicate, import, export, and automatically switch profiles based on the focused application process.

## Requirements

- Windows 10 or later
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- An 8BitDo Ultimate 2C controller connected through USB or the 2.4 GHz wireless dongle
- XInput-compatible controller support

## Build and Run

From the repository root:

```powershell
dotnet restore
dotnet build .\Ultimate2CStudio\Ultimate2CStudio.csproj
dotnet run --project .\Ultimate2CStudio\Ultimate2CStudio.csproj
```

To build a release executable:

```powershell
dotnet publish .\Ultimate2CStudio\Ultimate2CStudio.csproj -c Release -r win-x64 --self-contained false
```

## Usage

1. Connect the controller.
2. Start the application and verify that it appears in the sidebar as connected.
3. Select or create a profile.
4. Enable the mapping engine with **Engine: OFF**.
5. Use F12 at any time as the panic stop to release injected inputs and disable the engine.

The default app settings are set to a 500 Hz polling target. Polling rates from 125 Hz to 1000 Hz are available in **Profiles & Settings**.

## Data Storage

Profiles and settings are stored in JSON under:

```text
%APPDATA%\Ultimate2CStudio
```

- `profiles.json` contains saved profiles and macros.
- `settings.json` contains application settings and the active profile ID.

Profiles can also be imported from or exported to JSON files.

## HID Safety

The HID and Packet Lab can send raw vendor reports. Use this section only with commands and payloads you understand. Raw HID writes may change controller behavior or produce unexpected results.

## Project Structure

```text
Ultimate2CStudio/
  Models/         Controller, profile, macro, snapshot, and HID data models
  Services/       XInput, HID, mapping, input injection, profile, and telemetry services
  App.xaml        WPF application resources
  MainWindow.xaml WPF interface
```
