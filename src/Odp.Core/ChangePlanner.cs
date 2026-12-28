namespace Odp.Core;

// Given what the monitor reports now and what is wanted, name the next write.
// It is called again after every read-back, so a side effect simply becomes the next step.
// "written" holds the controls already written in this job. A gain is written once at most,
// because another preset may report other gains.
public static class ChangePlanner
{
    public const int Custom = 0x0B;
    static readonly ControlId[] Gains = [ControlId.R, ControlId.G, ControlId.B];
    static readonly ControlId[] Plain = [ControlId.Sharpness, ControlId.Br, ControlId.Bg, ControlId.Bb, ControlId.Volume];

    public static (ControlId Control, int Value)? Next(
        IReadOnlyDictionary<ControlId, int> now, IReadOnlyDictionary<ControlId, int> target,
        IReadOnlySet<ControlId> written, Func<IReadOnlyDictionary<ControlId, int>, ControlId, bool> isLocked)
    {
        bool Wants(ControlId id) => target.TryGetValue(id, out var v) && now.TryGetValue(id, out var n) && n != v;
        var gain = Gains.Where(id => Wants(id) && !written.Contains(id)).Cast<ControlId?>().FirstOrDefault();
        bool toCustom = target.TryGetValue(ControlId.Preset, out var preset) && preset == Custom;

        // 1. Leave a game mode that locks something we must change. It is set again in step 4.
        if (((gain is not null || Wants(ControlId.Preset)) && isLocked(now, ControlId.Preset))
            || (Wants(ControlId.Contrast) && isLocked(now, ControlId.Contrast)))
            return (ControlId.Game, 0);
        // 2. Color. Gains belong to Custom, and sRGB locks them, so enter Custom first in both cases.
        if (gain is { } id)
            return now[ControlId.Preset] != Custom && (toCustom || isLocked(now, id))
                ? (ControlId.Preset, Custom) : (id, target[id]);
        if (Wants(ControlId.Preset)) return (ControlId.Preset, preset);
        // 3. Contrast, before a game mode that fixes it.
        if (Wants(ControlId.Contrast)) return (ControlId.Contrast, target[ControlId.Contrast]);
        // 4. Game mode, then brightness, because preset and game mode both change brightness.
        if (Wants(ControlId.Game)) return (ControlId.Game, target[ControlId.Game]);
        if (Wants(ControlId.Brightness) && !isLocked(now, ControlId.Brightness))
            return (ControlId.Brightness, target[ControlId.Brightness]);
        // 5. Values without known side effects.
        foreach (var p in Plain) if (Wants(p)) return (p, target[p]);
        return null;
    }
}
