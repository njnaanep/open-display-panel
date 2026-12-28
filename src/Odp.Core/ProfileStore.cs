namespace Odp.Core;

/// <summary>The user's profiles. Names are unique, ignoring case.</summary>
public sealed class ProfileStore(JsonFile<List<Profile>> file)
{
    public const int MaxName = 30;
    static readonly ControlId[] Allowed = [ControlId.Game, ControlId.Preset, ControlId.Brightness, ControlId.Contrast, ControlId.R, ControlId.G, ControlId.B];

    public LoadResult Result => file.Result;
    public IReadOnlyList<Profile> Profiles => file.Value;
    public event Action? Changed;

    public bool Exists(string name) => file.Value.Any(p => string.Equals(p.Name, name, StringComparison.CurrentCultureIgnoreCase));

    /// <summary>Removes entries a person could have broken by editing the file.</summary>
    public void DropInvalid() => file.Value.RemoveAll(p => p is null || string.IsNullOrWhiteSpace(p.Name) || p.Name.Length > MaxName
        || p.Values is null || p.Values.Count == 0 || p.Values.Any(v => !Allowed.Contains(v.Key) || v.Value is < 0 or > 0xFFFF));

    public void Insert(int index, Profile profile)
    {
        file.Value.Insert(Math.Clamp(index, 0, file.Value.Count), profile);
        Save();
    }

    public void Add(Profile profile) => Insert(file.Value.Count, profile);

    /// <summary>Returns where it was, so undo can put it back there.</summary>
    public int Remove(string name)
    {
        int index = file.Value.FindIndex(p => p.Name == name);
        if (index < 0) return index;
        file.Value.RemoveAt(index);
        Save();
        return index;
    }

    /// <summary>Adds a model's sample profiles the first time its display is seen. Deleted samples do not return.</summary>
    public void AddSamplesOnce(ModelProfile model, DisplayMemory memory, Action saveMemory)
    {
        if (memory.SamplesAdded) return;
        memory.SamplesAdded = true;
        saveMemory();
        foreach (var s in model.SampleProfiles ?? [])
            if (!Exists(s.Name)) file.Value.Add(new(s.Name, model.Match.EdidName, null, s.Values));
        Save();
    }

    void Save()
    {
        file.SaveSoon();
        Changed?.Invoke();
    }

    /// <summary>The settings on screen now, as a profile. Brightness held by a mode is saved as the user's own.</summary>
    public static Profile Capture(string name, string model, MonitorState state)
    {
        var values = new Dictionary<ControlId, int>();
        foreach (var id in new[] { ControlId.Game, ControlId.Preset, ControlId.Brightness, ControlId.Contrast })
            if (state[id].Value is { } v) values[id] = v;
        if (state.OwnBrightness is { } own) values[ControlId.Brightness] = own;
        bool custom = values.GetValueOrDefault(ControlId.Preset) == ChangePlanner.Custom;
        if (custom)
            foreach (var id in new[] { ControlId.R, ControlId.G, ControlId.B })
                if (state[id].Value is { } v) values[id] = v;
        return new(name, model, custom ? state.CustomBase : null, values);
    }
}
