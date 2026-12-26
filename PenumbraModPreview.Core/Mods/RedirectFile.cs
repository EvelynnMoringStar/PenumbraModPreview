namespace PenumbraModPreview.Core.Mods;

/// <summary>One game path redirected to a file inside the mod folder.</summary>
public sealed record RedirectFile(string GamePath, string RelativePath)
{
    public string Extension => Path.GetExtension(GamePath).ToLowerInvariant();
    public string GameFileName => Path.GetFileName(GamePath);
    public string RelativeFileName => Path.GetFileName(RelativePath.Replace('\\', '/'));
}

public enum ModOptionKind
{
    Other,
    Animation,
    Model,
    Texture,
    Vfx,
    Ui,
}
