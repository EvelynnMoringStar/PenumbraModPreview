using System.Text;
using PenumbraModPreview.Core.Mods;

namespace PenumbraModPreview.Tests;

public sealed class ModMetaTests
{
    private const string SampleJson = """
    {
      "FileVersion": 4,
      "Name": "Sample Mod",
      "Image": "images/preview.png",
      "DefaultData": {
        "Files": { "chara/equipment/e0001/model/c0101e0001_top.mdl": "default/top.mdl" }
      },
      "Groups": [
        {
          "Type": "Single",
          "Name": "Style",
          "Options": [
            { "Name": "Dance", "Description": "A dance", "Files": { "chara/human/c0101/animation/a0001/emote/j_dance.pap": "dance.pap" } },
            { "Name": "Top", "Files": { "chara/equipment/e0001/model/c0101e0001_top.mdl": "top.mdl" } }
          ]
        },
        {
          "Type": "Combining",
          "Name": "Parts",
          "Options": [ { "Name": "A" }, { "Name": "B" } ],
          "Containers": [
            { "Files": { "chara/common/a.tex": "a0.tex" } },
            { "Files": { "chara/common/b.tex": "b1.tex" } },
            { "Files": { "chara/common/c.tex": "c2.tex" } },
            { "Files": { "chara/common/d.tex": "d3.tex" } }
          ]
        }
      ]
    }
    """;

    [Fact]
    public void ReadsOptionsAndCombiningContainers()
    {
        var meta = ModMeta.Parse(Encoding.UTF8.GetBytes(SampleJson), @"C:\mods", "Sample", out var error);
        Assert.Null(error);
        Assert.NotNull(meta);
        Assert.Equal("Sample Mod", meta!.Name);
        Assert.Equal(4, meta.Options.Count);
        Assert.Equal(ModOptionKind.Animation, meta.Options[0].Kind);
        Assert.Equal(ModOptionKind.Model, meta.Options[1].Kind);
        var a = meta.Options[2];
        var b = meta.Options[3];
        Assert.Equal(["b1.tex", "d3.tex"], a.Files.Select(f => f.RelativePath).ToArray());
        Assert.Equal(["c2.tex", "d3.tex"], b.Files.Select(f => f.RelativePath).ToArray());
        Assert.Equal(ModOptionKind.Texture, a.Kind);
        Assert.Single(meta.DefaultFiles);
    }

    [Fact]
    public void FindsImageOnlyWhenItExistsOnDisk()
    {
        var root = Path.Combine(Path.GetTempPath(), "pmp-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var mod = Path.Combine(root, "Mod");
            Directory.CreateDirectory(Path.Combine(mod, "images"));
            File.WriteAllBytes(Path.Combine(mod, "images", "preview.png"), [1, 2, 3]);
            File.WriteAllText(Path.Combine(mod, "meta.json"), SampleJson);
            var meta = ModMeta.TryLoad(root, "Mod", out var error);
            Assert.Null(error);
            Assert.NotNull(meta);
            Assert.Equal(Path.Combine(mod, "images", "preview.png"), meta!.ImagePath);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public void ReadsUtf8BomMeta()
    {
        var payload = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes(SampleJson)).ToArray();
        var meta = ModMeta.Parse(payload, @"C:\mods", "Sample", out var error);
        Assert.Null(error);
        Assert.NotNull(meta);
        Assert.Equal(4, meta!.Options.Count);
    }

    [Fact]
    public void EquipmentManipulationWithoutMeshesStillCountsAsModelOption()
    {
        const string json = """
        { "Name": "Outfit", "Groups": [ { "Type": "Single", "Name": "Style", "Options": [
          { "Name": "Jacket", "Manipulations": [ { "Type": "Eqp", "Manipulation": {} } ] }
        ] } ] }
        """;
        var meta = ModMeta.Parse(Encoding.UTF8.GetBytes(json), @"C:\mods", "Outfit", out var error)!;
        Assert.Null(error);
        Assert.Equal(ModOptionKind.Model, meta.Options[0].Kind);
    }

    [Fact]
    public void OptionIndexMatchesImGuiHiddenIdAndTrimmedLabels()
    {
        var meta = ModMeta.Parse(Encoding.UTF8.GetBytes(SampleJson), @"C:\mods", "Sample", out _)!;
        var index = new ModOptionIndex(meta);
        Assert.Equal("Dance", index.FindByLabel("Dance##widget-12")!.Option);
        Assert.Equal("Top", index.FindByLabel("  Top  ")!.Option);
        Assert.Equal("A", index.Find("Parts", "A")!.Option);
        Assert.Null(index.FindByLabel("Style"));
    }

    [Fact]
    public void TexturePickerPrefersDiffuseAndSkipsNormalsAndMasks()
    {
        var files = new[]
        {
            new RedirectFile("chara/equipment/e1/texture/body_norm.tex", "n.tex"),
            new RedirectFile("chara/equipment/e1/texture/body_mask.tex", "m.tex"),
            new RedirectFile("chara/equipment/e1/texture/top_id.tex", "t.tex"),
            new RedirectFile("chara/equipment/e1/texture/top_d.tex", "d.tex"),
        };
        var picked = ModelTexturePicker.PickDiffuse(files, 2);
        Assert.Equal(2, picked.Count);
        Assert.All(picked, f => Assert.DoesNotContain("norm", f.GamePath));
        Assert.All(picked, f => Assert.DoesNotContain("mask", f.GamePath));
        Assert.Contains(picked, f => f.GamePath.EndsWith("top_d.tex"));
    }
}
