using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Odp.Core;

/// <summary>What is known about one monitor model. One JSON file per model, built into this library.</summary>
public sealed record ModelProfile(int Format, ModelMatch Match, string DisplayName, string Tested,
    IReadOnlyDictionary<ControlId, ControlSpec> Controls, IReadOnlyList<LockRule> Locks,
    IReadOnlyList<SideEffectRule> SideEffects, ButtonSection Buttons,
    IReadOnlyList<SampleProfile>? SampleProfiles = null)
{
    static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, false), new HexConverter() },
    };

    public static ModelProfile Parse(string json) => JsonSerializer.Deserialize<ModelProfile>(json, Options)!;

    /// <summary>All built-in models. Files on disk are never loaded, so a download cannot send codes to a monitor.</summary>
    public static IReadOnlyList<ModelProfile> BuiltIn { get; } = LoadBuiltIn();

    static List<ModelProfile> LoadBuiltIn()
    {
        var assembly = typeof(ModelProfile).Assembly;
        return [.. assembly.GetManifestResourceNames().Where(n => n.EndsWith(".json", StringComparison.Ordinal)).Order().Select(name =>
        {
            using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
            return Parse(reader.ReadToEnd());
        })];
    }

    /// <summary>EDID id and name must both match, because makers reuse ids for several models.</summary>
    public static ModelProfile? Find(string edidId, string? edidName) =>
        BuiltIn.FirstOrDefault(m => m.Match.EdidId == edidId && m.Match.EdidName == edidName);
}

public sealed record ModelMatch(string EdidId, string EdidName, string CapabilityModel);
public sealed record ControlSpec(Hex Code, string Kind, string Evidence, bool Advertised = true,
    IReadOnlyList<ValueName>? Values = null, Hex? WriteValue = null);
public sealed record ValueName(Hex Value, string Name, string? MenuName = null);
public sealed record Condition(ControlId Control, IReadOnlyList<Hex> Values);
public sealed record LockRule(Condition When, IReadOnlyList<ControlId> Controls, Condition WayOut,
    string Evidence, int? FixedBrightness = null, string? FixedBrightnessEvidence = null);
public sealed record SideEffectRule(IReadOnlyList<ControlId> Writing, string Evidence, ControlId Changes,
    IReadOnlyList<Hex>? To = null, Hex? Becomes = null, bool PutBack = false);
public sealed record SampleProfile(string Name, IReadOnlyDictionary<ControlId, int> Values);
public sealed record ButtonSection(string Where, string Evidence, IReadOnlyList<ButtonName> Order,
    IReadOnlyList<ButtonStep> MenuPath, IReadOnlyDictionary<ControlId, ButtonGuideSpec> Guides);
public sealed record ButtonName(string Id, string Label);
public sealed record ButtonStep(IReadOnlyList<string> Press, string Text);

public sealed record ButtonGuideSpec(string? Menu = null, string? Item = null, string? Change = null,
    IReadOnlyList<ButtonStep>? Steps = null)
{
    /// <summary>The steps to show: the guide's own, or the shared menu path filled in.</summary>
    public IReadOnlyList<ButtonStep> Resolve(ButtonSection section) => Steps ??
        [.. section.MenuPath.Select(s => s with
        {
            Text = s.Text.Replace("{menu}", Menu).Replace("{item}", Item).Replace("{change}", Change),
        })];
}

[JsonConverter(typeof(HexConverter))]
public readonly record struct Hex(int Value)
{
    public static implicit operator int(Hex h) => h.Value;
}

public sealed class HexConverter : JsonConverter<Hex>
{
    public override Hex Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
        new(int.Parse(reader.GetString()!, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture));
    public override void Write(Utf8JsonWriter writer, Hex value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.Value.ToString("X2", CultureInfo.InvariantCulture));
}
