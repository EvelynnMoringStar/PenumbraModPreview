using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Services;
using Lumina;
using Lumina.Data.Files;

namespace PenumbraModPreview.Preview;

/// <summary>Loads original textures from a mod folder into GPU wraps for the mannequin card.</summary>
public sealed class TextureCache : IDisposable
{
    private sealed record ImageEntry(DateTime WriteTimeUtc, ISharedImmediateTexture Texture);
    private sealed record TexEntry(DateTime WriteTimeUtc, IDalamudTextureWrap Wrap);

    private readonly ITextureProvider textures;
    private readonly GameData gameData;
    private readonly IPluginLog log;
    private readonly Dictionary<string, ImageEntry> images = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TexEntry> texWraps = new(StringComparer.OrdinalIgnoreCase);

    public TextureCache(ITextureProvider textures, GameData gameData, IPluginLog log)
    {
        this.textures = textures;
        this.gameData = gameData;
        this.log = log;
    }

    public IDalamudTextureWrap? GetImage(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        try
        {
            var writeTime = File.GetLastWriteTimeUtc(path);
            if (!images.TryGetValue(path, out var entry) || entry.WriteTimeUtc != writeTime)
            {
                entry = new ImageEntry(writeTime, textures.GetFromFileAbsolute(path));
                images[path] = entry;
            }
            if (entry.Texture.TryGetWrap(out var wrap, out _) && wrap is not null) return wrap;
            return null;
        }
        catch (Exception ex)
        {
            log.Debug($"Preview image load failed for {path}: {ex.Message}");
            return null;
        }
    }

    public IDalamudTextureWrap? GetTex(string? path, string? originalPath = null)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        try
        {
            var info = new FileInfo(path);
            if (info.Length > 24L * 1024 * 1024) return null;

            var writeTime = info.LastWriteTimeUtc;
            if (texWraps.TryGetValue(path, out var entry) && entry.WriteTimeUtc == writeTime) return entry.Wrap;

            var tex = gameData.GetFileFromDisk<TexFile>(path, originalPath ?? path);
            if (tex is null) return null;
            var wrap = textures.CreateFromTexFile(tex);
            if (wrap is null) return null;

            if (entry is not null) DisposeWrap(entry.Wrap);
            texWraps[path] = new TexEntry(writeTime, wrap);
            return wrap;
        }
        catch (Exception ex)
        {
            log.Debug($"Preview texture load failed for {path}: {ex.Message}");
            return null;
        }
    }

    public void Clear()
    {
        foreach (var entry in texWraps.Values) DisposeWrap(entry.Wrap);
        texWraps.Clear();
        images.Clear();
    }

    public void Dispose() => Clear();

    private void DisposeWrap(IDalamudTextureWrap wrap)
    {
        try { (wrap as IDisposable)?.Dispose(); }
        catch { /* texture may already be owned by Dalamud */ }
    }
}
