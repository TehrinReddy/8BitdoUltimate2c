using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Ultimate2CStudio.Models;

namespace Ultimate2CStudio.Services;

public sealed class XInputService : IDisposable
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
    private struct XINPUT_VIBRATION
    {
        public ushort wLeftMotorSpeed;
        public ushort wRightMotorSpeed;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_BATTERY_INFORMATION
    {
        public byte BatteryType;
        public byte BatteryLevel;
    }

    [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
    private static extern uint XInputGetState14(uint dwUserIndex, out XINPUT_STATE pState);

    [DllImport("xinput1_4.dll", EntryPoint = "XInputSetState")]
    private static extern uint XInputSetState14(uint dwUserIndex, ref XINPUT_VIBRATION pVibration);

    [DllImport("xinput1_4.dll", EntryPoint = "XInputGetBatteryInformation")]
    private static extern uint XInputGetBatteryInformation14(uint dwUserIndex, byte devType, out XINPUT_BATTERY_INFORMATION pBatteryInfo);

    private Thread? _pollThread;
    private volatile bool _running;
    private volatile int _targetHz = 500;
    private int _activeUserIndex = 0;

    public ControllerSnapshot LatestSnapshot;
    public event Action<ControllerSnapshot>? SnapshotReceived;

    private long _packetChangesInWindow;
    private long _pollsInWindow;
    private long _windowStartTicks;
    public double EffectivePacketHz { get; private set; }
    public double PollRateHz { get; private set; }
    public double LastPacketDeltaMs { get; private set; }
    public double MinDeltaMs { get; private set; } = double.MaxValue;
    public double MaxDeltaMs { get; private set; }
    public double AvgDeltaMs { get; private set; }
    private double _deltaSum;
    private int _deltaCount;

    public int TargetPollingHz
    {
        get => _targetHz;
        set => _targetHz = Math.Clamp(value, 60, 1000);
    }

    public int ActiveUserIndex => _activeUserIndex;

    public void Start()
    {
        if (_running) return;
        _running = true;
        _windowStartTicks = Stopwatch.GetTimestamp();
        _pollThread = new Thread(PollLoop)
        {
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal,
            Name = "XInputPollThread"
        };
        _pollThread.Start();
    }

    public void Stop()
    {
        _running = false;
        _pollThread?.Join(500);
        SetRumble(0, 0);
    }

    public void ResetJitterStats()
    {
        MinDeltaMs = double.MaxValue;
        MaxDeltaMs = 0;
        AvgDeltaMs = 0;
        _deltaSum = 0;
        _deltaCount = 0;
    }

    public void SetRumble(double left01, double right01)
    {
        var vib = new XINPUT_VIBRATION
        {
            wLeftMotorSpeed = (ushort)(Math.Clamp(left01, 0, 1) * 65535),
            wRightMotorSpeed = (ushort)(Math.Clamp(right01, 0, 1) * 65535)
        };
        try { XInputSetState14((uint)_activeUserIndex, ref vib); } catch { }
    }

    public BatteryInfo QueryBattery()
    {
        var info = new BatteryInfo();
        try
        {
            uint res = XInputGetBatteryInformation14((uint)_activeUserIndex, 0, out var bat);
            if (res == 0)
            {
                info.DeviceType = bat.BatteryType switch
                {
                    0x00 => "Disconnected",
                    0x01 => "Wired / USB Power",
                    0x02 => "Alkaline",
                    0x03 => "NiMH",
                    _ => "Unknown"
                };
                info.Level = bat.BatteryLevel switch
                {
                    0x00 => "Empty",
                    0x01 => "Low",
                    0x02 => "Medium",
                    0x03 => "Full",
                    _ => "Unknown"
                };
                info.PercentEstimate = bat.BatteryLevel switch
                {
                    0x00 => 5,
                    0x01 => 25,
                    0x02 => 60,
                    0x03 => 100,
                    _ => -1
                };
            }
        }
        catch { }
        return info;
    }

    private void PollLoop()
    {
        uint lastPacket = uint.MaxValue;
        long lastPacketTicks = Stopwatch.GetTimestamp();
        double freq = Stopwatch.Frequency;
        long nextTick = Stopwatch.GetTimestamp();

        while (_running)
        {
            long now = Stopwatch.GetTimestamp();
            double intervalTicks = freq / _targetHz;

            bool found = false;
            XINPUT_STATE state = default;
            int foundIdx = _activeUserIndex;

            // Try current index first, then scan all 4
            if (SafeGetState((uint)_activeUserIndex, out state))
            {
                found = true;
                foundIdx = _activeUserIndex;
            }
            else
            {
                for (uint i = 0; i < 4; i++)
                {
                    if (SafeGetState(i, out state))
                    {
                        found = true;
                        foundIdx = (int)i;
                        _activeUserIndex = foundIdx;
                        break;
                    }
                }
            }

            _pollsInWindow++;
            double deltaMs = 0;

            if (found)
            {
                if (state.dwPacketNumber != lastPacket)
                {
                    if (lastPacket != uint.MaxValue)
                    {
                        deltaMs = (now - lastPacketTicks) * 1000.0 / freq;
                        LastPacketDeltaMs = deltaMs;
                        if (deltaMs > 0.05 && deltaMs < 200)
                        {
                            if (deltaMs < MinDeltaMs) MinDeltaMs = deltaMs;
                            if (deltaMs > MaxDeltaMs) MaxDeltaMs = deltaMs;
                            _deltaSum += deltaMs;
                            _deltaCount++;
                            AvgDeltaMs = _deltaSum / _deltaCount;
                        }
                    }
                    lastPacket = state.dwPacketNumber;
                    lastPacketTicks = now;
                    _packetChangesInWindow++;
                }
            }

            var snap = new ControllerSnapshot
            {
                Connected = found,
                UserIndex = foundIdx,
                PacketNumber = state.dwPacketNumber,
                Buttons = state.Gamepad.wButtons,
                LeftTriggerRaw = state.Gamepad.bLeftTrigger,
                RightTriggerRaw = state.Gamepad.bRightTrigger,
                LeftXRaw = state.Gamepad.sThumbLX,
                LeftYRaw = state.Gamepad.sThumbLY,
                RightXRaw = state.Gamepad.sThumbRX,
                RightYRaw = state.Gamepad.sThumbRY,
                TimestampTicks = now,
                DeltaMs = deltaMs
            };

            LatestSnapshot = snap;
            SnapshotReceived?.Invoke(snap);

            double elapsedSec = (now - _windowStartTicks) / freq;
            if (elapsedSec >= 0.5)
            {
                EffectivePacketHz = _packetChangesInWindow / elapsedSec;
                PollRateHz = _pollsInWindow / elapsedSec;
                _packetChangesInWindow = 0;
                _pollsInWindow = 0;
                _windowStartTicks = now;
            }

            nextTick += (long)intervalTicks;
            long remaining = nextTick - Stopwatch.GetTimestamp();
            if (remaining > 0)
            {
                double remMs = remaining * 1000.0 / freq;
                if (remMs >= 2.0)
                    Thread.Sleep((int)(remMs - 1.0));
                while (Stopwatch.GetTimestamp() < nextTick && _running)
                    Thread.SpinWait(10);
            }
            else
            {
                nextTick = Stopwatch.GetTimestamp();
            }
        }
    }

    private static bool SafeGetState(uint index, out XINPUT_STATE state)
    {
        try
        {
            return XInputGetState14(index, out state) == 0;
        }
        catch
        {
            state = default;
            return false;
        }
    }

    public void Dispose()
    {
        Stop();
    }
}
