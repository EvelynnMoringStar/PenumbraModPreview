using System.Text;
using PenumbraModPreview.Core.Mods;

namespace PenumbraModPreview.Tests;

public sealed class ModOverviewTests
{
    [Fact]
    public void AnimationModOverviewAggregatesAllOptionsAndPrefersPapOrder()
    {
        const string json = """
        {
          "Name": "Dance Pack",
          "DefaultData": { "Files": { "chara/human/c0101/animation/a0001/emote/default.pap": "default.pap" } },
          "Groups": [ { "Type": "Single", "Name": "Dance", "Options": [
            { "Name": "A", "Files": { "chara/human/c0101/animation/a0001/emote/a.pap": "a.pap" } },
            { "Name": "B", "Files": { "chara/human/c0101/animation/a0001/emote/b.pap": "b.pap" } }
          ] } ]
        }
        """;
        var meta = ModMeta.Parse(Encoding.UTF8.GetBytes(json), @"C:\mods", "Dance Pack", out _)!;
        var overview = ModOverviewBuilder.Build(meta);

        Assert.Equal(ModOptionKind.Animation, overview.Kind);
        Assert.Equal(3, overview.PapCount);
        Assert.Equal(3, overview.Files.Count(f => f.Extension == ".pap"));
        Assert.Equal("a.pap", overview.Files[0].RelativePath);
        Assert.Equal("b.pap", overview.Files[1].RelativePath);
        Assert.Equal("default.pap", overview.Files[2].RelativePath);
        Assert.Equal(2, overview.PreviewFiles.Count);
        Assert.Contains(overview.PreviewFiles, f => f.RelativePath == "a.pap");
        Assert.Contains(overview.PreviewFiles, f => f.RelativePath == "default.pap");
        Assert.DoesNotContain(overview.PreviewFiles, f => f.RelativePath == "b.pap");
        Assert.Equal("Mod 总览", overview.AsDisplayOption().ModName);
        Assert.Equal("Dance Pack", overview.AsDisplayOption().Option);
    }

    [Fact]
    public void ModelOverviewCollectsMeshAndTexturesFromEveryOption()
    {
        const string json = """
        {
          "Name": "Outfit",
          "Image": "images/preview.png",
          "Groups": [ { "Type": "Single", "Name": "Set", "Options": [
            { "Name": "Top", "Files": { "chara/equipment/e1/model/top.mdl": "top.mdl" } },
            { "Name": "Tex", "Files": { "chara/equipment/e1/texture/top_d.tex": "top_d.tex" } }
          ] } ]
        }
        """;
        var meta = ModMeta.Parse(Encoding.UTF8.GetBytes(json), @"C:\mods", "Outfit", out _)!;
        var overview = ModOverviewBuilder.Build(meta);

        Assert.Equal(ModOptionKind.Model, overview.Kind);
        Assert.Equal(2, overview.OptionCount);
        Assert.Equal(1, overview.ModelCount);
        Assert.Equal(1, overview.TextureCount);
        Assert.Equal(2, overview.Files.Count);
        Assert.Single(overview.PreviewFiles);
        Assert.Equal("top.mdl", overview.PreviewFiles[0].RelativePath);
    }

    [Fact]
    public void EqpOnlyModStillGetsModelOverviewKind()
    {
        const string json = """
        { "Name": "Jumpsuit", "Groups": [ { "Type": "Single", "Name": "Set", "Options": [
          { "Name": "Default", "Manipulations": [ { "Type": "Eqp", "Manipulation": {} } ] }
        ] } ] }
        """;
        var meta = ModMeta.Parse(Encoding.UTF8.GetBytes(json), @"C:\mods", "Jumpsuit", out _)!;
        var overview = ModOverviewBuilder.Build(meta);
        Assert.Equal(ModOptionKind.Model, overview.Kind);
        Assert.Empty(overview.Files);
    }

    [Fact]
    public void DefaultEqpManipulationAlsoGetsModelOverviewKind()
    {
        const string json = """
        { "Name": "Body Swap", "DefaultData": { "Manipulations": [ { "Type": "Eqp", "Manipulation": {} } ] } }
        """;
        var meta = ModMeta.Parse(Encoding.UTF8.GetBytes(json), @"C:\mods", "Body Swap", out _)!;
        var overview = ModOverviewBuilder.Build(meta);
        Assert.True(meta.DefaultHasEquipmentManipulation);
        Assert.Equal(ModOptionKind.Model, overview.Kind);
    }

    [Fact]
    public void OutfitWithOneIncidentalPapOptionStaysNonAnimation()
    {
        const string json = """
        { "Name": "Fox Outfit", "Groups": [
          { "Type": "Single", "Name": "Weapon Anim", "Options": [ { "Name": "On", "Files": { "chara/human/c0801/animation/a0001/bt_bld/emote/a.pap": "a.pap" } } ] },
          { "Type": "Single", "Name": "Jacket", "Options": [ { "Name": "On", "Files": { "chara/equipment/e1/model/top.mdl": "top.mdl" } } ] }
        ] }
        """;
        var meta = ModMeta.Parse(Encoding.UTF8.GetBytes(json), @"C:\mods", "Fox Outfit", out _)!;
        var overview = ModOverviewBuilder.Build(meta);
        Assert.Equal(ModOptionKind.Model, overview.Kind);
    }

    [Fact]
    public void PosePackWithDefaultPapAndPropStaysAnimation()
    {
        const string json = """
        { "Name": "Bullwhip", "DefaultData": { "Files": {
          "chara/human/c0101/animation/a0001/bt_bld/emote/a.pap": "a.pap",
          "chara/weapon/w1/model/w1.mdl": "w1.mdl"
        } } }
        """;
        var meta = ModMeta.Parse(Encoding.UTF8.GetBytes(json), @"C:\mods", "Bullwhip", out _)!;
        var overview = ModOverviewBuilder.Build(meta);
        Assert.Equal(ModOptionKind.Animation, overview.Kind);
    }

    [Fact]
    public void MultiGroupOptionsAreNotForcedIntoRepresentativePreview()
    {
        const string json = """
        { "Name": "Latex Outfit", "Groups": [
          { "Type": "Single", "Name": "Core", "Options": [ { "Name": "Default", "Files": { "chara/equipment/e1/model/top.mdl": "top.mdl" } } ] },
          { "Type": "Multi", "Name": "Extra", "Options": [ { "Name": "Socks Instead of Heels", "Files": { "chara/equipment/e1/model/sho.mdl": "sho.mdl" } } ] }
        ] }
        """;
        var meta = ModMeta.Parse(Encoding.UTF8.GetBytes(json), @"C:\mods", "Latex Outfit", out _)!;
        var overview = ModOverviewBuilder.Build(meta);

        Assert.Equal(2, overview.Files.Count);
        Assert.Single(overview.PreviewFiles);
        Assert.Equal("top.mdl", overview.PreviewFiles[0].RelativePath);
        Assert.True(meta.Options.Single(o => o.Option == "Socks Instead of Heels").MultiGroup);
    }

    [Fact]
    public void CurrentSelectedOptionsOverrideTheRepresentativePreviewChoice()
    {
        const string json = """
        { "Name": "Outfit", "Groups": [
          { "Type": "Single", "Name": "Set", "Options": [
            { "Name": "Top", "Files": { "chara/equipment/e1/model/top.mdl": "top.mdl" } },
            { "Name": "Tex", "Files": { "chara/equipment/e1/texture/top.tex": "top.tex" } }
          ] },
          { "Type": "Multi", "Name": "Extra", "Options": [
            { "Name": "Shoes", "Files": { "chara/equipment/e1/model/sho.mdl": "sho.mdl" } },
            { "Name": "Gloves", "Files": { "chara/equipment/e1/model/glv.mdl": "glv.mdl" } }
          ] }
        ] }
        """;
        var meta = ModMeta.Parse(Encoding.UTF8.GetBytes(json), @"C:\mods", "Outfit", out _)!;
        var selected = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["Set"] = ["Tex"],
            ["Extra"] = ["Shoes", "Gloves"],
        };
        var overview = ModOverviewBuilder.Build(meta, selected);

        Assert.Equal(3, overview.PreviewFiles.Count);
        Assert.Contains(overview.PreviewFiles, f => f.RelativePath == "top.tex");
        Assert.Contains(overview.PreviewFiles, f => f.RelativePath == "sho.mdl");
        Assert.Contains(overview.PreviewFiles, f => f.RelativePath == "glv.mdl");
        Assert.DoesNotContain(overview.PreviewFiles, f => f.RelativePath == "top.mdl");
    }

    [Fact]
    public void ImcGroupXorsSelectedAttributeBitsIntoDefaultEntry()
    {
        const string json = """
        { "Name": "Outfit", "Groups": [
          { "Type": "Imc", "Name": "Top Toggle",
            "Identifier": { "EquipSlot": "Body" },
            "DefaultEntry": { "AttributeMask": 984 }, "DefaultSettings": 15,
            "Options": [
            { "Name": "Sleeve", "AttributeMask": 1 },
            { "Name": "Bands", "AttributeMask": 2 },
            { "Name": "D Ring Bands", "AttributeMask": 4 },
            { "Name": "Top (NSFW)", "AttributeMask": 32 }
          ] }
        ] }
        """;
        var meta = ModMeta.Parse(Encoding.UTF8.GetBytes(json), @"C:\mods", "Outfit", out _)!;
        var selected = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["Top Toggle"] = ["Sleeve", "Bands", "D Ring Bands"],
        };
        var overview = ModOverviewBuilder.Build(meta, selected);

        Assert.Equal(984 ^ 1 ^ 2 ^ 4, overview.ImcAttributeMasks["Body"]);
        Assert.Equal(0x3FF, overview.ImcAttributeMasks["Legs"]);

        var allSelected = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["Top Toggle"] = ["Sleeve", "Bands", "D Ring Bands", "Top (NSFW)"],
        };
        Assert.Equal(1023, ModOverviewBuilder.Build(meta, allSelected).ImcAttributeMasks["Body"]);
    }

    [Fact]
    public void ImcGroupOffOptionsToggleBitsOffFromFullDefaultEntry()
    {
        const string json = """
        { "Name": "Outfit", "Groups": [
          { "Type": "Imc", "Name": "Robe Toggles",
            "Identifier": { "EquipSlot": "Body" },
            "DefaultEntry": { "AttributeMask": 1023 },
            "Options": [
            { "Name": "Silver Heart OFF", "AttributeMask": 2 },
            { "Name": "Shoulder Drapes OFF", "AttributeMask": 4 },
            { "Name": "Loincloth OFF", "AttributeMask": 1 },
            { "Name": "Dress Back OFF", "AttributeMask": 8 }
          ] }
        ] }
        """;
        var meta = ModMeta.Parse(Encoding.UTF8.GetBytes(json), @"C:\mods", "Outfit", out _)!;
        var selected = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["Robe Toggles"] = ["Silver Heart OFF", "Shoulder Drapes OFF", "Loincloth OFF"],
        };
        var overview = ModOverviewBuilder.Build(meta, selected);

        Assert.Equal(1023 ^ 2 ^ 4 ^ 1, overview.ImcAttributeMasks["Body"]);
    }

    [Fact]
    public void ImcGroupUsesDefaultSettingsWhenNoSelectionIsSaved()
    {
        const string json = """
        { "Name": "Outfit", "Groups": [
          { "Type": "Imc", "Name": "Bottom Options",
            "Identifier": { "EquipSlot": "Legs" },
            "DefaultEntry": { "AttributeMask": 0 }, "DefaultSettings": 7,
            "Options": [
            { "Name": "Skirt", "AttributeMask": 2 },
            { "Name": "Anklets", "AttributeMask": 4 },
            { "Name": "Panties", "AttributeMask": 1 }
          ] }
        ] }
        """;
        var meta = ModMeta.Parse(Encoding.UTF8.GetBytes(json), @"C:\mods", "Outfit", out _)!;
        var overview = ModOverviewBuilder.Build(meta);

        Assert.Equal(7, overview.ImcAttributeMasks["Legs"]);
    }

    [Fact]
    public void ImcManipulationFromSelectedOptionSetsSlotMask()
    {
        const string json = """
        { "Name": "Outfit", "Groups": [
          { "Type": "Single", "Name": "Top Metadata", "Options": [
            { "Name": "No Sleeves", "Manipulations": [
              { "Type": "Imc", "Manipulation": { "EquipSlot": "Body", "Entry": { "AttributeMask": 484 } } } ] },
            { "Name": "Default", "Manipulations": [
              { "Type": "Imc", "Manipulation": { "EquipSlot": "Body", "Entry": { "AttributeMask": 500 } } } ] }
          ] },
          { "Type": "Single", "Name": "Leg Toggles", "Options": [
            { "Name": "No Panties", "Manipulations": [
              { "Type": "Imc", "Manipulation": { "EquipSlot": "Legs", "Entry": { "AttributeMask": 510 } } } ] }
          ] }
        ] }
        """;
        var meta = ModMeta.Parse(Encoding.UTF8.GetBytes(json), @"C:\mods", "Outfit", out _)!;
        var selected = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["Top Metadata"] = ["No Sleeves"],
            ["Leg Toggles"] = ["No Panties"],
        };
        var overview = ModOverviewBuilder.Build(meta, selected);

        Assert.Equal(484, overview.ImcAttributeMasks["Body"]);
        Assert.Equal(510, overview.ImcAttributeMasks["Legs"]);
    }

    [Fact]
    public void DefaultSingleOptionImcManipulationAppliesWithoutSavedSelection()
    {
        const string json = """
        { "Name": "Outfit", "Groups": [
          { "Type": "Single", "Name": "Top Metadata", "Options": [
            { "Name": "No Sleeves", "Manipulations": [
              { "Type": "Imc", "Manipulation": { "EquipSlot": "Body", "Entry": { "AttributeMask": 484 } } } ] }
          ] },
          { "Type": "Imc", "Name": "Imc Top Toggle", "Options": [
            { "Name": "Sleeve", "AttributeMask": 1 }
          ] }
        ] }
        """;
        var meta = ModMeta.Parse(Encoding.UTF8.GetBytes(json), @"C:\mods", "Outfit", out _)!;
        var overview = ModOverviewBuilder.Build(meta);

        Assert.Equal(484, overview.ImcAttributeMasks["Body"]);
    }
}
