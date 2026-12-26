using PenumbraModPreview.Core.Mods;
using PenumbraModPreview.Ipc;
using PenumbraModPreview.Mods;
using System.Numerics;

namespace PenumbraModPreview.Preview;

/// <summary>Maps a hovered Penumbra mod-list row to a whole-mod overview card.</summary>
public sealed class PreviewCoordinator
{
    private static readonly TimeSpan HoverFresh = TimeSpan.FromMilliseconds(180);
    private static readonly TimeSpan HoverGrace = TimeSpan.FromMilliseconds(220);

    private readonly Configuration config;
    private readonly PenumbraIpc penumbra;
    private readonly ModCatalog catalog;
    private readonly ImGuiModRowProbe probe;
    private readonly PreviewRenderer renderer;
    private readonly ModelPreviewService modelPreviews;

    private readonly Dictionary<string, string> directoryByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (ModMeta? Meta, string Signature, ModOverview Overview)> overviewCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (ModMeta? Meta, string Signature, ModOverview Overview)> optionOverviewCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (DateTime Fetched, Dictionary<string, IReadOnlyList<string>>? Settings)> settingsCache = new(StringComparer.OrdinalIgnoreCase);
    private DateTime nextModListRefresh = DateTime.MinValue;
    private string? modRoot;
    private string? lastModDirectory;
    private ModOverview? hovered;
    private DateTime hoveredUntilUtc;
    private DateTime hoveredHoldUntilUtc;
    private bool hoveredWasLoading;

    public PreviewCoordinator(Configuration config, PenumbraIpc penumbra, ModCatalog catalog, ImGuiModRowProbe probe,
        AnimationPreviewService animations, TextureCache textures, ModelPreviewService modelPreviews)
    {
        this.config = config;
        this.penumbra = penumbra;
        this.catalog = catalog;
        this.probe = probe;
        this.modelPreviews = modelPreviews;
        renderer = new PreviewRenderer(config, animations, textures, modelPreviews);
    }

    public void Update(DateTime now)
    {
        modRoot = penumbra.TryGetModRoot();
        if (config.Enabled && !string.IsNullOrEmpty(modRoot))
        {
            RefreshModDirectoryMap(now);
            var label = probe.TryGetHovered(HoverFresh);
            if (label is not null && directoryByName.TryGetValue(ModOptionIndex.NormalizeLabel(label), out var directory))
            {
                lastModDirectory = directory;
                var resolved = ResolveOverview(modRoot, directory, label, now);
                Show(resolved, now);
                return;
            }

            string? optionLabel = label;
            if (optionLabel is null && probe.TryGetHoveredOption(HoverFresh, out var probeLabel, out _, out _))
                optionLabel = probeLabel;
            if (!string.IsNullOrWhiteSpace(optionLabel) && lastModDirectory is not null)
            {
                var resolved = ResolveOverviewForOption(modRoot, lastModDirectory, optionLabel, now);
                if (resolved is not null)
                {
                    Show(resolved, now);
                    return;
                }
            }
        }

        if (hovered is not null && now > hoveredUntilUtc)
        {
            var pending = hovered.Kind is ModOptionKind.Model or ModOptionKind.Texture
                          && modelPreviews.IsPending(hovered);
            if (pending && now < hoveredHoldUntilUtc)
            {
                hoveredWasLoading = true;
                hoveredUntilUtc = now + HoverGrace;
            }
            else if (hoveredWasLoading && !pending)
            {
                // Keep the finished render on screen briefly even if the pointer already left the row.
                hoveredWasLoading = false;
                hoveredUntilUtc = now + TimeSpan.FromMilliseconds(600);
            }
            else hovered = null;
        }
    }

    private void Show(ModOverview resolved, DateTime now)
    {
        if (!ReferenceEquals(hovered, resolved))
        {
            hovered = resolved;
            hoveredHoldUntilUtc = now + TimeSpan.FromSeconds(8);
            hoveredWasLoading = false;
        }
        hoveredUntilUtc = now + HoverGrace;
    }

    public void DrawOverlay()
    {
        if (!config.Enabled || hovered is null || string.IsNullOrEmpty(modRoot)) return;
        probe.TryGetHoveredWindowRect(HoverFresh, out var avoidPos, out var avoidSize);
        renderer.DrawOverview(hovered, modRoot, avoidPos, avoidSize);
    }

    public void Clear()
    {
        hovered = null;
        directoryByName.Clear();
        overviewCache.Clear();
        optionOverviewCache.Clear();
        settingsCache.Clear();
        lastModDirectory = null;
        nextModListRefresh = DateTime.MinValue;
    }

    private void RefreshModDirectoryMap(DateTime now)
    {
        if (now < nextModListRefresh) return;
        var list = penumbra.TryGetModList();
        nextModListRefresh = now + TimeSpan.FromSeconds(list is null ? 1 : 5);
        if (list is null || list.Count == 0) return;

        directoryByName.Clear();
        foreach (var (directory, name) in list)
        {
            var key = ModOptionIndex.NormalizeLabel(name);
            if (key.Length > 0) directoryByName.TryAdd(key, directory);
            var dirKey = ModOptionIndex.NormalizeLabel(directory);
            if (dirKey.Length > 0) directoryByName.TryAdd(dirKey, directory);
        }
    }

    private ModOverview ResolveOverview(string root, string directory, string label, DateTime now)
    {
        var (meta, _) = catalog.Get(root, directory);
        var selected = GetSelectedSettings(directory, meta, now);
        var signature = SettingsSignature(selected);
        if (overviewCache.TryGetValue(directory, out var cached) && ReferenceEquals(cached.Meta, meta) && cached.Signature == signature)
            return cached.Overview;

        var overview = meta is null ? ModOverview.Fallback(directory, ModOptionIndex.NormalizeLabel(label)) : ModOverviewBuilder.Build(meta, selected);
        overviewCache[directory] = (meta, signature, overview);
        return overview;
    }

    private Dictionary<string, IReadOnlyList<string>>? GetSelectedSettings(string directory, ModMeta? meta, DateTime now)
    {
        if (meta is null) return null;
        if (!settingsCache.TryGetValue(directory, out var cachedSettings)
            || (now - cachedSettings.Fetched) > TimeSpan.FromMilliseconds(500))
        {
            var selected = penumbra.TryGetCurrentModSettings(meta, out var fetched) ? fetched : null;
            settingsCache[directory] = (now, selected);
            return selected;
        }
        return cachedSettings.Settings;
    }

    private static string SettingsSignature(Dictionary<string, IReadOnlyList<string>>? selected)
        => selected is null
            ? "none"
            : string.Join("\u001f", selected.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
                .Select(p => p.Key + "=" + string.Join(",", p.Value)));

    private ModOverview? ResolveOverviewForOption(string root, string directory, string optionLabel, DateTime now)
    {
        var (meta, _) = catalog.Get(root, directory);
        if (meta is null) return null;
        var optionKey = ModOptionIndex.NormalizeLabel(optionLabel);
        if (optionKey.Length == 0) return null;
        var matches = meta.Options.Where(o => ModOptionIndex.NormalizeLabel(o.Option) == optionKey).ToList();
        if (matches.Count == 0) return null;

        var selected = GetSelectedSettings(directory, meta, now);
        var option = SelectOptionMatch(matches, selected);
        var combined = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        if (selected is not null)
            foreach (var pair in selected) combined[pair.Key] = pair.Value;
        var current = combined.TryGetValue(option.Group, out var enabled) ? enabled.ToList() : new List<string>();
        if (option.BitmaskGroup)
        {
            if (!current.Any(name => string.Equals(name, option.Option, StringComparison.OrdinalIgnoreCase)))
                current.Add(option.Option);
        }
        else current = [option.Option];
        combined[option.Group] = current;

        var signature = "option:" + option.Group + "\u001f" + option.Option + "\u001f" + SettingsSignature(combined);
        if (optionOverviewCache.TryGetValue(directory, out var cached) && ReferenceEquals(cached.Meta, meta)
            && cached.Signature == signature)
            return cached.Overview;

        var overview = ModOverviewBuilder.Build(meta, combined) with
        {
            IsOptionSpecificPreview = true,
            OptionTexturePreviewPath = PickOptionTexturePath(root, directory, option),
        };
        optionOverviewCache[directory] = (meta, signature, overview);
        return overview;
    }

    private static string? PickOptionTexturePath(string root, string directory, ModOption option)
    {
        var textures = option.Files.Where(f => f.Extension == ".tex").ToList();
        if (textures.Count == 0) return null;
        foreach (var file in textures.OrderBy(TexturePreviewRank))
        {
            var local = ModMeta.ResolveLocalFile(root, directory, file.RelativePath);
            if (local is not null && File.Exists(local)) return local;
        }
        return null;
    }

    private static int TexturePreviewRank(RedirectFile file)
    {
        var stem = Path.GetFileNameWithoutExtension(file.GamePath).ToLowerInvariant();
        var tokens = stem.Split(['_', '-', '.', ' '], StringSplitOptions.RemoveEmptyEntries);
        bool Has(string token) => tokens.Any(t => string.Equals(t, token, StringComparison.OrdinalIgnoreCase));
        if (Has("d") || Has("diffuse") || Has("albedo") || Has("basecolor") || stem.EndsWith("_d") || stem.Contains("_d_")) return 0;
        if (Has("id") || stem.EndsWith("_id") || stem.Contains("_id_")) return 1;
        if (Has("n") || Has("normal") || Has("norm") || stem.EndsWith("_n") || stem.Contains("_norm")) return 4;
        if (Has("m") || Has("mask") || Has("spec") || Has("specular") || Has("s")
            || stem.EndsWith("_m") || stem.EndsWith("_s") || stem.Contains("_mask") || stem.Contains("_spec")) return 5;
        return 2;
    }

    private static ModOption SelectOptionMatch(List<ModOption> matches, Dictionary<string, IReadOnlyList<string>>? selected)
    {
        if (matches.Count == 1 || selected is null) return matches[0];
        foreach (var option in matches)
        {
            if (selected.TryGetValue(option.Group, out var current)
                && current.Any(name => string.Equals(name, option.Option, StringComparison.OrdinalIgnoreCase)))
                return option;
        }
        return matches[0];
    }
}
