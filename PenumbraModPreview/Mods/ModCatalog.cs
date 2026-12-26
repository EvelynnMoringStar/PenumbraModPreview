using System.Collections.Concurrent;
using Dalamud.Plugin.Services;
using PenumbraModPreview.Core.Mods;

namespace PenumbraModPreview.Mods;

public sealed class ModCatalog
{
    private sealed record Entry(DateTime WriteTimeUtc, ModMeta? Meta, ModOptionIndex? Index, string? Error);

    private readonly IPluginLog log;
    private readonly ConcurrentDictionary<string, Entry> cache = new(StringComparer.OrdinalIgnoreCase);

    public ModCatalog(IPluginLog log) => this.log = log;

    public (ModMeta? Meta, ModOptionIndex? Index) Get(string modRoot, string modDirectory)
    {
        var key = $"{modRoot}\u001f{modDirectory}";
        var metaPath = Path.Combine(modRoot, modDirectory, "meta.json");
        var writeTime = File.Exists(metaPath) ? File.GetLastWriteTimeUtc(metaPath) : DateTime.MinValue;
        if (cache.TryGetValue(key, out var cached) && cached.WriteTimeUtc == writeTime) return (cached.Meta, cached.Index);

        var meta = ModMeta.TryLoad(modRoot, modDirectory, out var error);
        if (meta is null && error is not null) log.Debug($"Mod preview could not read {modDirectory}: {error}");
        var index = meta is null ? null : new ModOptionIndex(meta);
        cache[key] = new Entry(writeTime, meta, index, error);
        return (meta, index);
    }

    public void Clear() => cache.Clear();
}
