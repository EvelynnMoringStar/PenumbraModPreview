using Dalamud.Configuration;

namespace PenumbraModPreview;

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    /// <summary>Master switch for hover previews.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Prefer the mod's own meta.json Image / CoverImage preview when it ships one.</summary>
    public bool ShowModImage { get; set; } = true;

    /// <summary>Upper bound for sampled stick-figure frames per clip.</summary>
    public int MaxAnimationFrames { get; set; } = 240;

    public void Save() => Plugin.PluginInterface.SavePluginConfig(this);
}
