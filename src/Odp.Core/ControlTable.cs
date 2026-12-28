using System.Globalization;

namespace Odp.Core;

/// <summary>Which monitor controls one display offers, their codes and names, and which are fixed right now.</summary>
public sealed class ControlTable
{
    static readonly (ControlId Id, byte Code)[] Known =
    [
        (ControlId.Brightness, 0x10), (ControlId.Contrast, 0x12), (ControlId.Sharpness, 0x87), (ControlId.Preset, 0x14),
        (ControlId.R, 0x16), (ControlId.G, 0x18), (ControlId.B, 0x1A), (ControlId.Br, 0x6C), (ControlId.Bg, 0x6E),
        (ControlId.Bb, 0x70), (ControlId.Volume, 0x62), (ControlId.Input, 0x60),
    ];

    // General names from the MCCS standard, for monitors without a model file.
    static readonly Dictionary<int, string> PresetNames = new()
    {
        [0x01] = "sRGB", [0x02] = "Native", [0x03] = "4000K", [0x04] = "5000K", [0x05] = "6500K", [0x06] = "7500K",
        [0x07] = "8200K", [0x08] = "9300K", [0x09] = "10000K", [0x0A] = "11500K", [0x0B] = "User 1", [0x0C] = "User 2", [0x0D] = "User 3",
    };
    static readonly Dictionary<int, string> InputNames = new()
    {
        [0x01] = "VGA 1", [0x02] = "VGA 2", [0x03] = "DVI 1", [0x04] = "DVI 2", [0x0F] = "DisplayPort 1",
        [0x10] = "DisplayPort 2", [0x11] = "HDMI 1", [0x12] = "HDMI 2", [0x1B] = "USB-C",
    };

    readonly Dictionary<ControlId, ControlSpec> _controls = [];

    public ModelProfile? Model { get; }

    /// <summary>With a model file, everything it lists. Otherwise only codes the display itself reports.</summary>
    public ControlTable(ModelProfile? model, string? capabilities)
    {
        Model = model;
        if (model is not null)
        {
            foreach (var (id, spec) in model.Controls) _controls[id] = spec;
            return;
        }
        var offered = Capabilities.Parse(capabilities).Codes;
        foreach (var (id, code) in Known)
        {
            if (!offered.TryGetValue(code, out var values)) continue;
            var names = id switch { ControlId.Preset => PresetNames, ControlId.Input => InputNames, _ => null };
            if (names is null) { _controls[id] = new(new(code), "range", "Untested"); continue; }
            var list = values.Where(names.ContainsKey).Select(v => new ValueName(new(v), names[v])).ToList();
            if (list.Count > 0) _controls[id] = new(new(code), "list", "Untested", Values: list);
        }
    }

    public bool Offers(ControlId id) => _controls.ContainsKey(id);
    public ControlSpec Spec(ControlId id) => _controls[id];
    public IEnumerable<ControlId> Readable => _controls.Where(c => c.Value.Kind != "command").Select(c => c.Key);
    public bool IsList(ControlId id) => _controls[id].Kind == "list";
    public IReadOnlyList<ValueName> Values(ControlId id) => _controls.TryGetValue(id, out var s) ? s.Values ?? [] : [];
    public string? Name(ControlId id, int value) => Values(id).FirstOrDefault(v => v.Value == value)?.Name;

    /// <summary>True if the value may be sent at all.</summary>
    public bool Accepts(ControlId id, int value, int? maximum) => _controls.TryGetValue(id, out var spec) && spec.Kind switch
    {
        "range" => value >= 0 && value <= (maximum is > 0 ? maximum : 100),
        "list" => spec.Values!.Any(v => v.Value == value),
        _ => false,
    };

    public LockInfo? LockOf(IReadOnlyDictionary<ControlId, int> now, ControlId id)
    {
        // Game mode comes first: while it is on, color warmth is fixed too, so it is the only way out.
        foreach (var rule in Model?.Locks.OrderBy(l => l.When.Control == ControlId.Game ? 0 : 1) ?? Enumerable.Empty<LockRule>())
        {
            if (rule.Controls.Contains(id) && now.TryGetValue(rule.When.Control, out var value) && rule.When.Values.Any(v => v == value))
            {
                // If the way out is fixed as well, point to what fixes it. Example: sRGB while a game mode is on.
                var blocked = rule.WayOut.Control != rule.When.Control || rule.When.Control != ControlId.Game
                    ? LockOf(now, rule.WayOut.Control) : null;
                return new(rule.When.Control, value, blocked?.WayOut ?? rule.WayOut.Control, blocked?.WayOutValue ?? rule.WayOut.Values[0]);
            }
        }
        return null;
    }

    public bool IsLocked(IReadOnlyDictionary<ControlId, int> now, ControlId id) => LockOf(now, id) is not null;
}

/// <summary>Reads the capability text a monitor sends, for example <c>model(24G2)vcp(10 12 14(05 06))</c>.</summary>
public sealed record Capabilities(string? Model, IReadOnlyDictionary<byte, IReadOnlyList<int>> Codes, string? Version = null)
{
    public static Capabilities Parse(string? text)
    {
        var codes = new Dictionary<byte, IReadOnlyList<int>>();
        if (Section(text, "vcp") is { } vcp)
        {
            for (int i = 0; i < vcp.Length;)
            {
                if (!char.IsAsciiHexDigit(vcp[i])) { i++; continue; }
                int start = i;
                while (i < vcp.Length && char.IsAsciiHexDigit(vcp[i])) i++;
                bool ok = byte.TryParse(vcp.AsSpan(start, i - start), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code);
                while (i < vcp.Length && vcp[i] == ' ') i++;
                List<int> values = [];
                if (i < vcp.Length && vcp[i] == '(')
                {
                    int end = Close(vcp, i);
                    foreach (var part in vcp[(i + 1)..end].Split([' ', '(', ')'], StringSplitOptions.RemoveEmptyEntries))
                        if (int.TryParse(part, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var v)) values.Add(v);
                    i = Math.Min(end + 1, vcp.Length);
                }
                if (ok) codes[code] = values;
            }
        }
        return new(Section(text, "model"), codes, Section(text, "mccs_ver"));
    }

    static string? Section(string? text, string name)
    {
        if (text is null) return null;
        int at = text.IndexOf(name + "(", StringComparison.OrdinalIgnoreCase);
        if (at < 0) return null;
        int open = at + name.Length;
        return text[(open + 1)..Close(text, open)];
    }

    static int Close(string text, int open)
    {
        int depth = 0;
        for (int i = open; i < text.Length; i++)
        {
            if (text[i] == '(') depth++;
            else if (text[i] == ')' && --depth == 0) return i;
        }
        return text.Length;
    }
}
