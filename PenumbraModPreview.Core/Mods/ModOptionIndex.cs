namespace PenumbraModPreview.Core.Mods;

/// <summary>Maps labels captured from Penumbra's widgets back to a mod option.</summary>
public sealed class ModOptionIndex
{
    private readonly Dictionary<string, ModOption> byName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ModOption> byFullLabel = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string Group, string Option), ModOption> byGroupOption = new();
    private readonly IReadOnlyList<ModOption> allOptions;

    public ModOptionIndex(ModMeta meta)
    {
        allOptions = meta.Options;
        foreach (var option in meta.Options)
        {
            byName.TryAdd(option.Option, option);
            byFullLabel.TryAdd(option.DisplayLabel, option);
            byGroupOption.TryAdd((option.Group, option.Option), option);

            var normalized = NormalizeLabel(option.Option);
            if (normalized.Length > 0) byName.TryAdd(normalized, option);
        }
    }

    public ModOption? FindByLabel(string? label)
    {
        var normalized = NormalizeLabel(label);
        if (normalized.Length == 0) return null;
        if (byName.TryGetValue(normalized, out var byOption)) return byOption;
        if (byFullLabel.TryGetValue(normalized, out var byFull)) return byFull;
        // Penumbra may append a disambiguating suffix when two options share a name.
        var suffixed = allOptions.Where(o => normalized.StartsWith(o.Option + " (", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(o => o.Option.Length)
            .FirstOrDefault();
        if (suffixed is not null) return suffixed;
        return null;
    }

    public ModOption? Find(string group, string option)
    {
        if (byGroupOption.TryGetValue((group, option), out var exact)) return exact;
        var normalized = NormalizeLabel(option);
        return byName.GetValueOrDefault(normalized);
    }

    /// <summary>Strips ImGui's hidden-ID suffix and trims the label before matching.</summary>
    public static string NormalizeLabel(string? label)
    {
        if (string.IsNullOrEmpty(label)) return "";
        var value = label;
        var hidden = value.IndexOf("##", StringComparison.Ordinal);
        if (hidden >= 0) value = value[..hidden];
        return value.Trim();
    }
}
