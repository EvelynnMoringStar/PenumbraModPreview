using System.Text.Json;
using System.Text;

namespace PenumbraModPreview.Core.Mods;

/// <summary>Reads the parts of a Penumbra v4 meta.json needed for hover previews.</summary>
public sealed class ModMeta
{
    private ModMeta(string modDirectory, string name, string? imagePath, IReadOnlyList<ModOption> options,
        IReadOnlyList<RedirectFile> defaultFiles, bool defaultHasEquipmentManipulation,
        IReadOnlyList<ImcAttributeManipulation> defaultImcManipulations)
    {
        ModDirectory = modDirectory;
        Name = name;
        ImagePath = imagePath;
        Options = options;
        DefaultFiles = defaultFiles;
        DefaultHasEquipmentManipulation = defaultHasEquipmentManipulation;
        DefaultImcManipulations = defaultImcManipulations;
    }

    public string ModDirectory { get; }
    public string Name { get; }
    public string? ImagePath { get; }
    public IReadOnlyList<ModOption> Options { get; }
    public IReadOnlyList<RedirectFile> DefaultFiles { get; }
    public bool DefaultHasEquipmentManipulation { get; }
    public IReadOnlyList<ImcAttributeManipulation> DefaultImcManipulations { get; }

    public static ModMeta? TryLoad(string modRoot, string modDirectory, out string? error)
    {
        error = null;
        var metaPath = Path.Combine(modRoot, modDirectory, "meta.json");
        if (!File.Exists(metaPath))
        {
            error = $"找不到 {metaPath}";
            return null;
        }

        try
        {
            var bytes = File.ReadAllBytes(metaPath);
            return Parse(bytes, modRoot, modDirectory, out error);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            error = ex.Message;
            return null;
        }
    }

    public static ModMeta? Parse(ReadOnlySpan<byte> json, string modRoot, string modDirectory, out string? error)
    {
        error = null;
        try
        {
            using var doc = ParseJson(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "meta.json 的根节点不是对象";
                return null;
            }

            var name = root.TryGetProperty("Name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String
                ? nameEl.GetString() ?? modDirectory
                : modDirectory;

            string? imagePath = null;
            if (root.TryGetProperty("Image", out var imageEl) && imageEl.ValueKind == JsonValueKind.String)
            {
                var relative = imageEl.GetString() ?? "";
                if (relative.Length > 0)
                {
                    var candidate = Path.Combine(modRoot, modDirectory, NormalizeRelative(relative));
                    if (File.Exists(candidate)) imagePath = candidate;
                }
            }

            var defaultFiles = new List<RedirectFile>();
            var defaultHasEquipmentManipulation = false;
            var defaultImcManipulations = new List<ImcAttributeManipulation>();
            if (root.TryGetProperty("DefaultData", out var defaultData) && defaultData.ValueKind == JsonValueKind.Object &&
                defaultData.TryGetProperty("Files", out var defaultFileEl))
            {
                ReadFiles(defaultFileEl, defaultFiles);
            }
            if (root.TryGetProperty("DefaultData", out var defaultDataForManip) && defaultDataForManip.ValueKind == JsonValueKind.Object)
            {
                defaultHasEquipmentManipulation = HasEquipmentManipulation(defaultDataForManip);
                defaultImcManipulations.AddRange(ReadImcManipulations(defaultDataForManip));
            }

            if (imagePath is null)
            {
                var coverDir = Path.Combine(modRoot, modDirectory, "CoverImage");
                if (Directory.Exists(coverDir))
                {
                    imagePath = Directory.EnumerateFiles(coverDir)
                        .Where(f => IsImageExtension(Path.GetExtension(f)))
                        .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
                        .FirstOrDefault();
                }
            }

            var options = new List<ModOption>();
            var groupIndex = 0;
            if (root.TryGetProperty("Groups", out var groups) && groups.ValueKind == JsonValueKind.Array)
            {
                foreach (var group in groups.EnumerateArray())
                {
                    if (group.ValueKind != JsonValueKind.Object) { groupIndex++; continue; }
                    var groupName = ReadString(group, "Name");
                    var type = ReadString(group, "Type");
                    var isMulti = string.Equals(type, "Multi", StringComparison.OrdinalIgnoreCase);
                    var isImc = string.Equals(type, "Imc", StringComparison.OrdinalIgnoreCase);
                    var isBitmask = isMulti
                        || string.Equals(type, "Combining", StringComparison.OrdinalIgnoreCase)
                        || isImc;
                    var containers = ReadContainers(group);
                    if (!group.TryGetProperty("Options", out var optionsEl) || optionsEl.ValueKind != JsonValueKind.Array) continue;

                    var imcIdentifierSlot = isImc ? ReadImcIdentifierSlot(group) : null;
                    var imcDefaultAttributeMask = isImc ? ReadImcDefaultAttributeMask(group) : -1;
                    var imcDefaultSettings = isImc ? ReadInt(group, "DefaultSettings") : 0;

                    var optionIndex = 0;
                    foreach (var option in optionsEl.EnumerateArray())
                    {
                        if (option.ValueKind != JsonValueKind.Object) { optionIndex++; continue; }
                        var optionName = ReadString(option, "Name");
                        var description = ReadString(option, "Description");
                        var files = new List<RedirectFile>();
                        var optionAttributeMask = ReadInt(option, "AttributeMask");
                        var optionImcManipulations = ReadImcManipulations(option);

                        if (string.Equals(type, "Combining", StringComparison.OrdinalIgnoreCase) && containers.Length > 0)
                        {
                            for (var c = 0; c < containers.Length; c++)
                            {
                                if (c >= 63) break;
                                if ((c & (1L << optionIndex)) != 0) files.AddRange(containers[c]);
                            }
                        }

                        if (files.Count == 0 && option.TryGetProperty("Files", out var optionFiles))
                            ReadFiles(optionFiles, files);

                        if (optionName.Length == 0) optionName = $"选项 {optionIndex + 1}";
                        var kind = Classify(files);
                        if (kind == ModOptionKind.Other && HasEquipmentManipulation(option)) kind = ModOptionKind.Model;
                        options.Add(new ModOption(modDirectory, name, groupName, optionName, description, files,
                            kind, imagePath, groupIndex, isMulti, isBitmask, optionAttributeMask,
                            optionImcManipulations, isImc, imcIdentifierSlot, imcDefaultAttributeMask,
                            imcDefaultSettings, optionIndex));
                        optionIndex++;
                    }
                    groupIndex++;
                }
            }

            return new ModMeta(modDirectory, name, imagePath, options, defaultFiles, defaultHasEquipmentManipulation,
                defaultImcManipulations);
        }
        catch (JsonException ex)
        {
            error = ex.Message;
            return null;
        }
    }

    private static string ReadString(JsonElement element, string propertyName)
        => element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private static int ReadInt(JsonElement element, string propertyName, int fallback = 0)
        => element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.Number
           && value.TryGetInt32(out var number) ? number : fallback;

    private static List<ImcAttributeManipulation> ReadImcManipulations(JsonElement container)
    {
        var result = new List<ImcAttributeManipulation>();
        if (!container.TryGetProperty("Manipulations", out var manipulations) || manipulations.ValueKind != JsonValueKind.Array)
            return result;
        foreach (var manipulation in manipulations.EnumerateArray())
        {
            if (manipulation.ValueKind != JsonValueKind.Object) continue;
            if (!ReadString(manipulation, "Type").Equals("Imc", StringComparison.OrdinalIgnoreCase)) continue;
            if (!manipulation.TryGetProperty("Manipulation", out var body) || body.ValueKind != JsonValueKind.Object) continue;
            var slot = NormalizeImcSlot(ReadString(body, "EquipSlot"));
            if (slot.Length == 0) continue;
            if (!body.TryGetProperty("Entry", out var entry) || entry.ValueKind != JsonValueKind.Object) continue;
            result.Add(new ImcAttributeManipulation(slot, ReadInt(entry, "AttributeMask")));
        }
        return result;
    }

    private static string? ReadImcIdentifierSlot(JsonElement group)
    {
        if (!group.TryGetProperty("Identifier", out var identifier) || identifier.ValueKind != JsonValueKind.Object)
            return null;
        var slot = NormalizeImcSlot(ReadString(identifier, "EquipSlot"));
        return slot.Length > 0 ? slot : null;
    }

    private static int ReadImcDefaultAttributeMask(JsonElement group)
    {
        if (!group.TryGetProperty("DefaultEntry", out var entry) || entry.ValueKind != JsonValueKind.Object)
            return -1;
        return ReadInt(entry, "AttributeMask");
    }

    public static string NormalizeImcSlot(string slot)
    {
        var key = slot.Trim().ToLowerInvariant();
        return key switch
        {
            "body" or "top" or "chest" => "Body",
            "legs" or "leg" or "dwn" or "pants" or "bottom" => "Legs",
            "hands" or "hand" or "glv" or "gloves" => "Hands",
            "feet" or "foot" or "sho" or "shoes" or "boots" => "Feet",
            "head" or "met" or "hat" => "Head",
            "ears" or "ear" => "Ears",
            "neck" or "necklace" or "nek" => "Neck",
            "wrists" or "wrist" or "wrs" => "Wrists",
            "rfinger" or "rf" => "RFinger",
            "lfinger" or "lf" => "LFinger",
            _ => slot.Trim(),
        };
    }

    private static JsonDocument ParseJson(ReadOnlySpan<byte> json, JsonDocumentOptions options)
    {
        // Penumbra and mod authors write both BOM-prefixed UTF-8 and occasional UTF-16 meta.json files.
        if (json.Length >= 3 && json[0] == 0xEF && json[1] == 0xBB && json[2] == 0xBF)
            json = json[3..];
        if (json.Length >= 2 && json[0] == 0xFF && json[1] == 0xFE)
            return JsonDocument.Parse(Encoding.Unicode.GetString(json[2..]).TrimStart('\uFEFF'), options);
        if (json.Length >= 2 && json[0] == 0xFE && json[1] == 0xFF)
            return JsonDocument.Parse(Encoding.BigEndianUnicode.GetString(json[2..]).TrimStart('\uFEFF'), options);
        return JsonDocument.Parse(json.ToArray(), options);
    }

    private static List<RedirectFile>[] ReadContainers(JsonElement group)
    {
        if (!group.TryGetProperty("Containers", out var containersEl) || containersEl.ValueKind != JsonValueKind.Array)
            return [];

        var result = new List<List<RedirectFile>>();
        foreach (var container in containersEl.EnumerateArray())
        {
            var files = new List<RedirectFile>();
            if (container.ValueKind == JsonValueKind.Object && container.TryGetProperty("Files", out var filesEl))
                ReadFiles(filesEl, files);
            result.Add(files);
        }
        return result.ToArray();
    }

    private static void ReadFiles(JsonElement filesEl, List<RedirectFile> target)
    {
        if (filesEl.ValueKind != JsonValueKind.Object) return;
        foreach (var property in filesEl.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.String) continue;
            var gamePath = property.Name.Replace('\\', '/').TrimStart('/');
            var relative = (property.Value.GetString() ?? "").Replace('\\', '/').TrimStart('/');
            if (gamePath.Length == 0 || relative.Length == 0) continue;
            if (!IsGamePath(gamePath)) continue;
            target.Add(new RedirectFile(gamePath, relative));
        }
    }

    private static readonly HashSet<string> GameRoots = new(StringComparer.OrdinalIgnoreCase)
    {
        "chara", "common", "bgcommon", "bg", "vfx", "ui", "music", "sound", "exd", "game",
        "cut_scene", "gpose", "ffxiv", "shader", "sequencer", "test",
    };

    private static bool IsGamePath(string path)
    {
        var slash = path.IndexOf('/');
        return slash > 0 && GameRoots.Contains(path[..slash]);
    }

    public static ModOptionKind Classify(IReadOnlyList<RedirectFile> files)
    {
        if (files.Any(f => f.Extension == ".pap")) return ModOptionKind.Animation;
        if (files.Any(f => f.Extension == ".mdl")) return ModOptionKind.Model;
        if (files.Any(f => f.Extension == ".avfx")) return ModOptionKind.Vfx;
        if (files.Any(f => f.GamePath.StartsWith("ui/", StringComparison.OrdinalIgnoreCase) || f.GamePath.Contains("/ui/"))) return ModOptionKind.Ui;
        if (files.Any(f => f.Extension is ".tex" or ".mtrl")) return ModOptionKind.Texture;
        return ModOptionKind.Other;
    }

    private static bool HasEquipmentManipulation(JsonElement option)
    {
        if (!option.TryGetProperty("Manipulations", out var manipulations) || manipulations.ValueKind != JsonValueKind.Array)
            return false;
        foreach (var manipulation in manipulations.EnumerateArray())
        {
            if (manipulation.ValueKind != JsonValueKind.Object) continue;
            var type = ReadString(manipulation, "Type");
            if (type.Equals("Eqp", StringComparison.OrdinalIgnoreCase) ||
                type.Equals("Gmp", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>Case-insensitive lookup that also tolerates meta.json paths using either slash.</summary>
    public static string? ResolveLocalFile(string modRoot, string modDirectory, string relativePath)
    {
        var normalized = NormalizeRelative(relativePath);
        var candidate = Path.Combine(modRoot, modDirectory, normalized);
        if (File.Exists(candidate)) return candidate;

        // Some archives use a different case than the on-disk folder. Windows resolves it, but
        // explicit enumeration keeps the preview working on case-sensitive mounts too.
        try
        {
            var dir = Path.GetDirectoryName(candidate);
            var file = Path.GetFileName(candidate);
            var current = Path.Combine(modRoot, modDirectory);
            var parts = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
            foreach (var part in parts.SkipLast(1))
            {
                if (!Directory.Exists(current)) return null;
                var next = Directory.EnumerateDirectories(current).FirstOrDefault(d => string.Equals(Path.GetFileName(d), part, StringComparison.OrdinalIgnoreCase));
                if (next is null) return null;
                current = next;
            }
            if (!Directory.Exists(current)) return null;
            return Directory.EnumerateFiles(current).FirstOrDefault(f => string.Equals(Path.GetFileName(f), file, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string NormalizeRelative(string relativePath)
        => relativePath.Replace('\\', '/').TrimStart('/').Replace('/', Path.DirectorySeparatorChar);

    private static bool IsImageExtension(string extension)
        => extension.Equals(".png", StringComparison.OrdinalIgnoreCase) ||
           extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase) ||
           extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) ||
           extension.Equals(".webp", StringComparison.OrdinalIgnoreCase) ||
           extension.Equals(".bmp", StringComparison.OrdinalIgnoreCase);
}
