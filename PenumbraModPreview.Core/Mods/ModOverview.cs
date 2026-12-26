namespace PenumbraModPreview.Core.Mods;

/// <summary>A whole-mod preview summary, built from every option and the default data.</summary>
public sealed record ModOverview(
    string ModDirectory,
    string ModName,
    ModOptionKind Kind,
    string? ImagePath,
    IReadOnlyList<RedirectFile> Files,
    IReadOnlyList<RedirectFile> PreviewFiles,
    int OptionCount,
    int PapCount,
    int ModelCount,
    int TextureCount)
{
    /// <summary>Effective IMC AttributeMask per equipment slot after selected option manipulations.</summary>
    public IReadOnlyDictionary<string, int> ImcAttributeMasks { get; init; }
        = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

    /// <summary>True when this overview was built for a hovered sub-option rather than the mod row.</summary>
    public bool IsOptionSpecificPreview { get; init; }

    /// <summary>Local color/id texture file of the hovered texture option, rendered as the raw texture view.</summary>
    public string? OptionTexturePreviewPath { get; init; }

    /// <summary>Display wrapper: muted caption is "Mod 总览", bold title is the mod name.</summary>
    public ModOption AsDisplayOption()
        => new(ModDirectory, "Mod 总览", "", ModName, "", Files, Kind, ImagePath);

    public static ModOverview Fallback(string modDirectory, string modName)
        => new(modDirectory, modName, ModOptionKind.Other, null, [], [], 0, 0, 0, 0);
}

public static class ModOverviewBuilder
{
    private static readonly string[] StandardImcSlots =
        ["Body", "Legs", "Hands", "Feet", "Head", "Ears", "Neck", "Wrists", "RFinger", "LFinger"];

    public static ModOverview Build(ModMeta meta, IReadOnlyDictionary<string, IReadOnlyList<string>>? selectedOptions = null)
    {
        var allFiles = new List<RedirectFile>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddRange(IEnumerable<RedirectFile> files)
        {
            foreach (var file in files)
            {
                var key = file.GamePath + "\u001f" + file.RelativePath;
                if (seen.Add(key)) allFiles.Add(file);
            }
        }

        // Animation files first so the overview preview tries a real action before any incidental PAP.
        foreach (var option in meta.Options.Where(o => o.Kind == ModOptionKind.Animation)) AddRange(option.Files);
        AddRange(meta.DefaultFiles);
        foreach (var option in meta.Options) AddRange(option.Files);

        var animationOptionCount = meta.Options.Count(o => o.Kind == ModOptionKind.Animation);
        var modelOptionCount = meta.Options.Count(o => o.Kind is ModOptionKind.Model or ModOptionKind.Texture);
        var defaultHasPap = meta.DefaultFiles.Any(f => f.Extension == ".pap");
        var isAnimation = animationOptionCount > 0
            ? modelOptionCount == 0 || animationOptionCount >= 2
            : defaultHasPap && meta.Options.Count == 0;

        var kind = isAnimation
            ? ModOptionKind.Animation
            : ModMeta.Classify(allFiles.Where(f => f.Extension != ".pap").ToList());
        if (kind == ModOptionKind.Other)
        {
            kind = meta.Options.Select(o => o.Kind).FirstOrDefault(k => k != ModOptionKind.Other);
            if (kind == ModOptionKind.Other && meta.DefaultHasEquipmentManipulation) kind = ModOptionKind.Model;
        }

        // Build the effective redirect set for one previewed option configuration. Later groups override earlier
        // groups on the same game path, matching how Penumbra applies a mod's option stack.
        var previewFiles = new List<RedirectFile>();
        var previewIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        void SetPreview(IEnumerable<RedirectFile> files)
        {
            foreach (var file in files)
            {
                var key = file.GamePath.Replace('\\', '/').TrimStart('/');
                if (previewIndex.TryGetValue(key, out var index)) previewFiles[index] = file;
                else
                {
                    previewIndex[key] = previewFiles.Count;
                    previewFiles.Add(file);
                }
            }
        }
        SetPreview(meta.DefaultFiles);
        const int fullImcMask = 0x3FF;
        var slotMasks = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var slot in StandardImcSlots) slotMasks[slot] = fullImcMask;
        foreach (var manipulation in meta.DefaultImcManipulations) slotMasks[manipulation.Slot] = manipulation.AttributeMask;

        foreach (var group in meta.Options.GroupBy(o => o.GroupIndex))
        {
            var options = group.ToList();
            var groupName = options[0].Group;
            var isImcGroup = options[0].IsImcGroup;
            HashSet<string>? wanted = null;
            if (selectedOptions is not null && selectedOptions.TryGetValue(groupName, out var enabledNames))
                wanted = new HashSet<string>(enabledNames ?? [], StringComparer.OrdinalIgnoreCase);

            List<ModOption> selectedForFiles;
            if (wanted is not null)
                selectedForFiles = options.Where(o => wanted.Contains(o.Option)).ToList();
            else if (selectedOptions is not null)
                selectedForFiles = options[0].MultiGroup ? [] : [options[0]];
            else if (options[0].MultiGroup)
                selectedForFiles = [];
            else
            {
                var first = group.FirstOrDefault(o => o.Files.Count > 0);
                selectedForFiles = first is not null ? [first] : [];
            }
            foreach (var option in selectedForFiles) SetPreview(option.Files);

            List<ModOption> selectedForMasks;
            if (wanted is not null)
                selectedForMasks = selectedForFiles;
            else if (options[0].IsImcGroup)
            {
                var defaults = options[0].ImcDefaultSettings;
                selectedForMasks = options.Where(o => (defaults & (1 << o.ImcOptionIndex)) != 0).ToList();
            }
            else if (selectedOptions is not null)
                selectedForMasks = options[0].BitmaskGroup ? [] : [options[0]];
            else
                // Without a saved selection, keep Single defaults (some carry IMC manipulations),
                // but do not force optional bitmask/Imc groups on.
                selectedForMasks = options[0].BitmaskGroup ? [] : [options[0]];

            if (isImcGroup)
            {
                var slot = options[0].ImcIdentifierSlot ?? SlotsForGroup(groupName).FirstOrDefault() ?? "Body";
                var mask = options[0].ImcDefaultAttributeMask >= 0
                    ? options[0].ImcDefaultAttributeMask
                    : slotMasks.TryGetValue(slot, out var existing) ? existing : 0x3FF;
                foreach (var option in selectedForMasks) mask ^= option.AttributeMask;
                slotMasks[slot] = mask & 0x3FF;
                continue;
            }

            foreach (var option in selectedForMasks)
                foreach (var manipulation in option.ImcMasks)
                    slotMasks[manipulation.Slot] = manipulation.AttributeMask;
        }

        return new ModOverview(
            meta.ModDirectory,
            meta.Name,
            kind,
            meta.ImagePath,
            allFiles,
            previewFiles,
            meta.Options.Count,
            allFiles.Count(f => f.Extension == ".pap"),
            allFiles.Count(f => f.Extension == ".mdl"),
            allFiles.Count(f => f.Extension == ".tex"))
        {
            ImcAttributeMasks = slotMasks,
        };
    }

    private static IReadOnlyList<string> SlotsForGroup(string groupName)
    {
        var lower = groupName.ToLowerInvariant();
        var slots = new List<string>();
        if (lower.Contains("top") || lower.Contains("body") || lower.Contains("chest")) slots.Add("Body");
        if (lower.Contains("leg") || lower.Contains("pants") || lower.Contains("bottom") || lower.Contains("dwn")) slots.Add("Legs");
        if (lower.Contains("hand") || lower.Contains("glove") || lower.Contains("glv")) slots.Add("Hands");
        if (lower.Contains("foot") || lower.Contains("feet") || lower.Contains("shoe") || lower.Contains("boot")) slots.Add("Feet");
        if (lower.Contains("head") || lower.Contains("hat")) slots.Add("Head");
        return slots.Count > 0 ? slots : StandardImcSlots;
    }
}
