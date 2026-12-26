namespace PenumbraModPreview.Core.Mods;

/// <summary>A selectable Penumbra mod option and the files it redirects.</summary>
public sealed record ModOption(
    string ModDirectory,
    string ModName,
    string Group,
    string Option,
    string Description,
    IReadOnlyList<RedirectFile> Files,
    ModOptionKind Kind,
    string? ModImagePath,
    int GroupIndex = 0,
    bool MultiGroup = false,
    bool BitmaskGroup = false,
    int AttributeMask = 0,
    IReadOnlyList<ImcAttributeManipulation>? ImcManipulations = null,
    bool IsImcGroup = false,
    string? ImcIdentifierSlot = null,
    int ImcDefaultAttributeMask = -1,
    int ImcDefaultSettings = 0,
    int ImcOptionIndex = 0)
{
    public string Key => $"{ModDirectory}\u001f{Group}\u001f{Option}";
    public string DisplayLabel => Group.Length == 0 ? Option : $"{Group} / {Option}";
    public int PapCount => Files.Count(f => f.Extension == ".pap");
    public int ModelCount => Files.Count(f => f.Extension == ".mdl");
    public int TextureCount => Files.Count(f => f.Extension == ".tex");
    public IReadOnlyList<ImcAttributeManipulation> ImcMasks => ImcManipulations ?? [];
}

/// <summary>An IMC AttributeMask override targeting one equipment slot.</summary>
public sealed record ImcAttributeManipulation(string Slot, int AttributeMask);
