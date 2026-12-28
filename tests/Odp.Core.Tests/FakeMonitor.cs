using Odp.Core;

namespace Odp.Core.Tests;

/// <summary>
/// Behaves like the measured AOC 24G2W1G4. Behavior that was not measured is a setting, so tests can try each possibility.
/// </summary>
public sealed class FakeMonitor : IMonitorTransport
{
    public const int Warm = 5, Normal = 6, Cool = 8, Srgb = 1, Custom = 11;
    public const int Off = 0, Fps = 11, Rts = 12, Racing = 13, Gamer1 = 14, Gamer2 = 15, Gamer3 = 16;

    readonly Lock _gate = new();
    readonly Dictionary<int, int> _presetBrightness = new() { [Warm] = 0, [Normal] = 90, [Cool] = 90, [Custom] = 90 };
    readonly Dictionary<(int Preset, byte Code), int> _gains = [];
    readonly Dictionary<byte, int> _plain = new() { [0x12] = 50, [0x87] = 50, [0x6C] = 80, [0x6E] = 80, [0x70] = 80, [0x62] = 50, [0x60] = 0x0F };
    readonly ManualResetEventSlim _release = new(true);
    int _brightness, _preset = Warm, _game, _calls;

    // Not measured
    public bool GainsPerPreset { get; init; }
    public int SrgbWithGame { get; init; } = 90;
    public int CustomBrightness { init => _presetBrightness[Custom] = value; }

    // Faults
    public HashSet<byte> Refuse { get; } = [];
    public Dictionary<byte, int> Instead { get; } = [];
    public HashSet<byte> Unreadable { get; } = [];
    public bool Dead { get; set; }
    /// <summary>The monitor goes silent before this call, counted from now.</summary>
    public int? DieAfterCalls { set { lock (_gate) { _calls = 0; _dieAt = value; } } }
    int? _dieAt;
    /// <summary>Silent while another input is shown, and for this many reads after a request to come back. Each new request starts over. Assumed, not measured.</summary>
    public int? SilentReadsAfterInput { get; init; }
    int _silentReads;
    public bool LoseEveryFifthWrite { get; set; }
    int _writeCount;
    /// <summary>Runs before each call, for example to move a fake clock or to wait.</summary>
    public Action? OnCall { get; set; }
    public bool Hang { set { if (value) _release.Reset(); else _release.Set(); } }

    public string? CapabilityText { get; set; } = "(prot(monitor)type(LCD)model(24G2)cmds(01 02 03)vcp(02 04 10 12 14(01 05 06 08 0B) 16 18 1A 60(01 0F 11 12) DC(00 0B 0C 0D 0E 0F 10))mccs_ver(2.2))";
    public bool Disposed { get; private set; }

    /// <summary>Every write that arrived, including refused ones.</summary>
    public List<(byte Code, int Value)> Writes { get; } = [];
    /// <summary>Writes to a control that the monitor holds fixed. Must stay empty.</summary>
    public List<string> WritesToFixed { get; } = [];

    public int Get(byte code) { lock (_gate) return Value(code); }
    /// <summary>Someone presses the monitor's buttons.</summary>
    public void Buttons(byte code, int value) { lock (_gate) Apply(code, value); }

    static bool Holds(int game) => game is Fps or Rts or Racing;

    int Value(byte code) => code switch
    {
        0x10 => _brightness,
        0x14 => _preset,
        0xDC => _game,
        0x16 or 0x18 or 0x1A => _gains.GetValueOrDefault((GainsPerPreset ? _preset : 0, code), 50),
        _ => _plain.GetValueOrDefault(code, -1),
    };

    bool Silent()
    {
        lock (_gate) { if (_dieAt is { } at && _calls++ >= at) Dead = true; }
        return Dead;
    }

    public VcpReply Read(byte code)
    {
        OnCall?.Invoke();
        _release.Wait();
        if (Silent()) return new(VcpStatus.Failed, 0, 0, unchecked((int)0xC0262582));
        lock (_gate)
        {
            if (SilentReadsAfterInput is not null && (Value(0x60) != 0x0F || _silentReads-- > 0)) return new(VcpStatus.Failed, 0, 0, unchecked((int)0xC0262589));
            int value = Value(code);
            if (value < 0 || Unreadable.Contains(code)) return new(VcpStatus.Failed, 0, 0, unchecked((int)0xC0262589));
            return new(VcpStatus.Ok, value, code is 0x14 or 0xDC or 0x60 ? 0xFFFF : 100, 0);
        }
    }

    public VcpStatus Write(byte code, int value)
    {
        OnCall?.Invoke();
        _release.Wait();
        if (Silent()) return VcpStatus.Failed;
        lock (_gate)
        {
            Writes.Add((code, value));
            if (code == 0x60) _silentReads = SilentReadsAfterInput ?? 0;
            bool held = _preset == Srgb || Holds(_game);
            bool isFixed = code switch
            {
                0x10 => held,
                0x12 => Holds(_game),
                0x14 => _game != Off,
                0x16 or 0x18 or 0x1A => _game != Off || _preset == Srgb,
                _ => false,
            };
            if (isFixed) WritesToFixed.Add($"{code:X2}={value} in preset {_preset}, game {_game}");
            if (Refuse.Contains(code)) return VcpStatus.Ok; // looks successful, as measured in sRGB
            if (LoseEveryFifthWrite && ++_writeCount % 5 == 0) return VcpStatus.Ok;
            if (code == 0x10 && Holds(_game)) { _game = Off; return VcpStatus.Ok; } // measured in FPS
            if (isFixed) return VcpStatus.Ok;
            Apply(code, Instead.GetValueOrDefault(code, value));
            return VcpStatus.Ok;
        }
    }

    void Apply(byte code, int value)
    {
        switch (code)
        {
            case 0x10:
                _brightness = value;
                Store();
                break;
            case 0x14:
                Store();
                _preset = value;
                _brightness = value == Srgb ? 90 : _presetBrightness[value];
                break;
            case 0xDC:
                _game = value;
                if (value != Off) _brightness = _preset == Srgb && !Holds(value) ? SrgbWithGame : 100;
                else if (_preset == Srgb) _brightness = 90;
                break; // otherwise turning a mode off leaves brightness where it is
            case 0x16 or 0x18 or 0x1A:
                _preset = Custom;
                _gains[(GainsPerPreset ? _preset : 0, code)] = value;
                Store();
                break;
            case 0x04:
                _brightness = 90; _preset = Warm; _game = Off; _gains.Clear();
                _plain[0x12] = 50;
                break;
            default:
                _plain[code] = value;
                break;
        }
    }

    void Store() { if (_preset != Srgb && !Holds(_game)) _presetBrightness[_preset] = _brightness; }

    public string? ReadCapabilities() { OnCall?.Invoke(); return Dead ? null : CapabilityText; }
    public void Dispose() => Disposed = true;
}
