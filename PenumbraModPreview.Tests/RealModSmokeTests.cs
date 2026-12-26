using PenumbraModPreview.Core.Animation;
using PenumbraModPreview.Core.Mods;

namespace PenumbraModPreview.Tests;

public sealed class RealModSmokeTests
{
    [Fact]
    public void ParsesEveryRealPapAndMetaWhenConfigured()
    {
        var root = Environment.GetEnvironmentVariable("PMP_REAL_MODS");
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return;

        var paps = Directory.EnumerateFiles(root, "*.pap", SearchOption.AllDirectories).ToList();
        var parsed = 0;
        foreach (var path in paps)
        {
            var bytes = File.ReadAllBytes(path);
            var pap = PapFile.TryParse(bytes, out var error);
            Assert.True(pap is not null, $"{path}: {error}");
            Assert.True(pap!.Animations.Count >= 0);
            Assert.True(pap.HavokData.Length > 0);
            parsed++;
        }
        Assert.True(parsed > 0, "No PAP files found under PMP_REAL_MODS");

        var metas = 0;
        foreach (var metaFile in Directory.EnumerateFiles(root, "meta.json", SearchOption.AllDirectories))
        {
            var modDir = Path.GetDirectoryName(metaFile)!;
            var relative = Path.GetRelativePath(root, modDir);
            if (relative.Contains(Path.DirectorySeparatorChar)) continue;
            var meta = ModMeta.TryLoad(root, relative, out var error);
            Assert.True(meta is not null, $"{metaFile}: {error}");
            foreach (var option in meta!.Options)
            {
                Assert.NotNull(option.Option);
                Assert.NotNull(option.Files);
            }
            metas++;
        }
        Assert.True(metas > 0);
    }
}
