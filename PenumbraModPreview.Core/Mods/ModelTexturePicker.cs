namespace PenumbraModPreview.Core.Mods;

/// <summary>Chooses likely diffuse textures from an option so the model card can show the original material.</summary>
public static class ModelTexturePicker
{
    private static readonly string[] NonDiffuse = ["_norm", "_n", "_mask", "_m", "_s", "_spec", "_emi"];
    private static readonly string[] GarmentHints = ["_top", "_dwn", "_glv", "_sho", "_leg", "_feet", "_face", "_hair"];

    public static IReadOnlyList<RedirectFile> PickDiffuse(IEnumerable<RedirectFile> files, int max = 3)
    {
        return files.Where(f => f.Extension == ".tex")
            .Select(f => (File: f, Score: Score(f)))
            .Where(x => x.Score >= 0)
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.File.GameFileName, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.File)
            .DistinctBy(f => f.GamePath, StringComparer.OrdinalIgnoreCase)
            .Take(max)
            .ToList();
    }

    private static int Score(RedirectFile file)
    {
        var stem = Path.GetFileNameWithoutExtension(file.GameFileName).ToLowerInvariant();
        var score = 100;
        foreach (var suffix in NonDiffuse)
            if (stem.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) score -= 120;
        if (stem.Contains("_id", StringComparison.OrdinalIgnoreCase)) score += 15;
        if (stem.EndsWith("_d", StringComparison.OrdinalIgnoreCase)) score += 25;
        foreach (var hint in GarmentHints)
            if (stem.Contains(hint, StringComparison.OrdinalIgnoreCase)) { score += 20; break; }
        return score;
    }
}
