using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility;
using PenumbraModPreview.Core.Animation;
using PenumbraModPreview.Core.Mods;

namespace PenumbraModPreview.Preview;

/// <summary>Draws the whole-mod hover overview on ImGui's foreground list.</summary>
public sealed class PreviewRenderer(Configuration config, AnimationPreviewService animations, TextureCache textures, ModelPreviewService modelPreviews)
{
    private static readonly uint CardBg = Color(22, 23, 32, 248);
    private static readonly uint CardBorder = Color(110, 88, 136, 230);
    private static readonly uint Text = Color(244, 238, 248);
    private static readonly uint Muted = Color(166, 158, 180);
    private static readonly uint Faint = Color(96, 92, 112);
    private static readonly uint Accent = Color(244, 142, 190);
    private static readonly uint ViewportBg = Color(12, 13, 20, 235);
    private static readonly uint TorsoColor = Color(228, 218, 244);
    private static readonly uint LeftArmColor = Color(112, 176, 255);
    private static readonly uint RightArmColor = Color(255, 124, 156);
    private static readonly uint LeftLegColor = Color(96, 216, 184);
    private static readonly uint RightLegColor = Color(255, 190, 96);

    public void DrawOverview(ModOverview overview, string modRoot, Vector2 avoidMin = default, Vector2 avoidSize = default)
    {
        var option = overview.AsDisplayOption();
        var scale = MathF.Max(0.8f, ImGuiHelpers.GlobalScale);
        var size = CardSize(overview.Kind, scale);
        var io = ImGui.GetIO();
        var mouse = io.MousePos;
        var display = io.DisplaySize;

        var gap = 12f * scale;
        Vector2 pos;
        if (avoidSize.X > 1f && avoidSize.Y > 1f)
        {
            // Keep the overview outside the Penumbra window/list that owns the hovered row.
            var leftX = avoidMin.X - size.X - gap;
            var rightX = avoidMin.X + avoidSize.X + gap;
            var leftFits = leftX >= 8f * scale;
            var rightFits = rightX + size.X <= display.X - 8f * scale;
            pos = new Vector2(leftFits ? leftX : rightFits ? rightX : leftX, mouse.Y - 18f * scale);
        }
        else
        {
            var rightX = mouse.X + 24f * scale;
            var leftX = mouse.X - size.X - 18f * scale;
            var rightFits = rightX + size.X <= display.X - 8f * scale;
            var leftFits = leftX >= 8f * scale;
            pos = new Vector2(mouse.X > display.X * 0.5f && leftFits ? leftX : rightFits ? rightX : leftX,
                mouse.Y + 18f * scale);
        }
        if (pos.Y + size.Y > display.Y - 8f * scale) pos.Y = display.Y - size.Y - 8f * scale;
        pos.X = Math.Clamp(pos.X, 8f * scale, MathF.Max(8f * scale, display.X - size.X - 8f * scale));
        pos.Y = Math.Clamp(pos.Y, 8f * scale, MathF.Max(8f * scale, display.Y - size.Y - 8f * scale));

        var dl = ImGui.GetForegroundDrawList();
        var end = pos + size;
        dl.AddRectFilled(pos + new Vector2(0, 3f * scale), end + new Vector2(0, 3f * scale), Color(0, 0, 0, 90), 12f * scale);
        dl.AddRectFilled(pos, end, CardBg, 12f * scale);
        dl.AddRect(pos, end, CardBorder, 12f * scale, 1.2f * scale);
        dl.AddRectFilled(pos + new Vector2(12f * scale, 8f * scale), pos + new Vector2(64f * scale, 11f * scale), Accent, 2f * scale);
        DrawHeader(dl, pos, size, option, overview.Kind, scale);

        var contentTop = pos.Y + 66f * scale;
        var contentBottom = end.Y - 34f * scale;
        var left = pos.X + 12f * scale;
        var right = end.X - 12f * scale;
        // A mod's own preview image is the most faithful reference; show it before any generated preview.
        if (!overview.IsOptionSpecificPreview && config.ShowModImage
            && overview.ImagePath is { Length: > 0 } imagePath && textures.GetImage(imagePath) is { } localImage)
        {
            DrawLocalPreviewImage(dl, localImage, contentTop, contentBottom, left, right, scale);
            DrawFooter(dl, option, overview, pos, end, scale);
            return;
        }
        switch (overview.Kind)
        {
            case ModOptionKind.Animation:
                DrawAnimation(dl, option, overview, modRoot, contentTop, contentBottom, left, right, scale);
                break;
            case ModOptionKind.Model:
            case ModOptionKind.Texture:
                DrawModelOverview(dl, option, overview, modRoot, contentTop, contentBottom, left, right, scale);
                break;
            default:
                DrawGeneric(dl, option, contentTop, contentBottom, left, right, scale);
                break;
        }
        DrawFooter(dl, option, overview, pos, end, scale);
    }

    private void DrawHeader(ImDrawListPtr dl, Vector2 pos, Vector2 size, ModOption option, ModOptionKind kind, float scale)
    {
        dl.AddText(pos + new Vector2(14f * scale, 14f * scale), Muted, Fit(option.ModName, size.X - 28f * scale, 0.86f));
        dl.AddText(pos + new Vector2(14f * scale, 31f * scale), Text, Fit(option.Option, size.X - 28f * scale, 1.05f));
        var badge = KindName(kind);
        var badgeWidth = ImGui.CalcTextSize(badge).X + 14f * scale;
        var badgeMin = new Vector2(pos.X + size.X - badgeWidth - 12f * scale, pos.Y + 10f * scale);
        var badgeMax = badgeMin + new Vector2(badgeWidth, 18f * scale);
        dl.AddRectFilled(badgeMin, badgeMax, Color(84, 52, 96, 220), 9f * scale);
        dl.AddText(badgeMin + new Vector2(7f * scale, 1f * scale), Accent, badge);
        dl.AddLine(new Vector2(pos.X + 12f * scale, pos.Y + 58f * scale), new Vector2(pos.X + size.X - 12f * scale, pos.Y + 58f * scale), Color(96, 82, 118, 150), 1f * scale);
    }

    private static void DrawFooter(ImDrawListPtr dl, ModOption option, ModOverview overview, Vector2 pos, Vector2 end, float scale)
    {
        var summary = overview.Kind switch
        {
            ModOptionKind.Animation => $"PAP {overview.PapCount}  ·  火柴人四视角 GIF 循环预览",
            ModOptionKind.Model or ModOptionKind.Texture => $"模型 {overview.ModelCount}  ·  贴图 {overview.TextureCount}  ·  完整模型 + 贴图渲染",
            _ => $"文件 {overview.Files.Count}  ·  Mod 总览  ·  不修改角色",
        };
        dl.AddLine(new Vector2(pos.X + 12f * scale, end.Y - 26f * scale), new Vector2(end.X - 12f * scale, end.Y - 26f * scale), Color(96, 82, 118, 100), 1f * scale);
        dl.AddText(new Vector2(pos.X + 14f * scale, end.Y - 20f * scale), Faint, Fit(summary, end.X - pos.X - 28f * scale, 0.84f));
    }

    private void DrawAnimation(ImDrawListPtr dl, ModOption option, ModOverview overview, string modRoot, float top, float bottom, float left, float right, float scale)
    {
        var boxMin = new Vector2(left, top);
        var boxMax = new Vector2(right, bottom);
        dl.AddRectFilled(boxMin, boxMax, ViewportBg, 8f * scale);
        dl.AddRect(boxMin, boxMax, Color(78, 69, 98, 180), 8f * scale, 1f * scale);

        var animationFiles = overview.PreviewFiles.Any(f => f.Extension == ".pap") ? overview.PreviewFiles : overview.Files;
        var preview = animations.GetForFiles(modRoot, overview.ModDirectory, animationFiles);
        if (preview.Clip is not { IsEmpty: false } clip)
        {
            DrawWrappedText(dl, preview.Error ?? "无法生成该动画的预览", boxMin + new Vector2(14f * scale, 16f * scale), boxMax.X - boxMin.X - 28f * scale, Muted, scale);
            return;
        }

        var now = (float)ImGui.GetTime();
        var contentBottom = boxMax.Y - 24f * scale;
        var views = clip.Views;
        if (views.Count >= 2)
        {
            var midX = MathF.Round(boxMin.X + (boxMax.X - boxMin.X) * 0.5f);
            var midY = MathF.Round((boxMin.Y + contentBottom) * 0.5f);
            dl.AddLine(new Vector2(midX, boxMin.Y + 6f * scale), new Vector2(midX, contentBottom - 4f * scale), Color(255, 255, 255, 18), 1f);
            dl.AddLine(new Vector2(boxMin.X + 6f * scale, midY), new Vector2(boxMax.X - 6f * scale, midY), Color(255, 255, 255, 18), 1f);

            var rows = (views.Count + 1) / 2;
            var panelW = (boxMax.X - boxMin.X) / 2f;
            var panelH = (contentBottom - boxMin.Y) / rows;
            for (var i = 0; i < views.Count; i++)
            {
                var px = boxMin.X + (i % 2) * panelW;
                var py = boxMin.Y + (i / 2) * panelH;
                var panelMax = new Vector2(px + panelW, py + panelH);
                dl.AddText(new Vector2(px + 8f * scale, py + 4f * scale), Muted,
                    Fit(views[i].Label, panelW - 16f * scale, 0.78f));
                var groundY = panelMax.Y - 5f * scale;
                dl.AddLine(new Vector2(px + 10f * scale, groundY), new Vector2(panelMax.X - 10f * scale, groundY), Color(160, 140, 180, 60), 1f * scale);
                DrawPose(dl, views[i].FrameAt(now),
                    new Vector2(px + 4f * scale, py + 17f * scale),
                    new Vector2(panelMax.X - 4f * scale, groundY - 3f * scale), scale);
            }
        }
        else
        {
            for (var i = 1; i < 4; i++)
            {
                var x = MathF.Round(boxMin.X + (boxMax.X - boxMin.X) * i / 4f);
                dl.AddLine(new Vector2(x, boxMin.Y + 8f * scale), new Vector2(x, contentBottom - 4f * scale), Color(255, 255, 255, 10), 1f);
            }
            var groundY = contentBottom - 6f * scale;
            dl.AddLine(new Vector2(boxMin.X + 18f * scale, groundY), new Vector2(boxMax.X - 18f * scale, groundY), Color(160, 140, 180, 70), 1f * scale);
            DrawPose(dl, clip.FrameAt(now),
                new Vector2(boxMin.X + 12f * scale, boxMin.Y + 8f * scale),
                new Vector2(boxMax.X - 12f * scale, groundY - 4f * scale), scale);
        }

        var caption = $"{clip.Name}  ·  {clip.Duration:0.0}s  ·  {clip.Frames.Count} 帧  ·  {(views.Count >= 2 ? "四视角循环" : "循环")}";
        dl.AddText(new Vector2(boxMin.X + 10f * scale, boxMax.Y - 22f * scale), Muted, Fit(caption, boxMax.X - boxMin.X - 20f * scale, 0.8f));
        DrawGifBadge(dl, boxMin, boxMax, scale);
    }

    private static void DrawPose(ImDrawListPtr dl, StickFigureFrame frame, Vector2 areaMin, Vector2 areaMax, float scale)
    {
        var points = new Dictionary<StickJoint, Vector2>();
        foreach (var (joint, p) in frame.Points)
            points[joint] = new Vector2(areaMin.X + p.X * (areaMax.X - areaMin.X), areaMin.Y + p.Y * (areaMax.Y - areaMin.Y));

        foreach (var (from, to, width) in StickFigureSkeleton.Segments)
        {
            if (!points.TryGetValue(from, out var a) || !points.TryGetValue(to, out var b)) continue;
            var color = SegmentColor(from, to);
            dl.AddLine(a, b, Color(8, 9, 15, 210), (width + 3f) * scale);
            dl.AddLine(a, b, color, width * scale);
        }
        foreach (var (joint, p) in points)
        {
            if (joint is StickJoint.Head or StickJoint.Neck) continue;
            var endpoint = joint is StickJoint.LeftHand or StickJoint.RightHand
                or StickJoint.LeftFoot or StickJoint.RightFoot or StickJoint.LeftToe or StickJoint.RightToe;
            var color = joint switch
            {
                StickJoint.LeftHand => LeftArmColor,
                StickJoint.RightHand => RightArmColor,
                StickJoint.LeftFoot or StickJoint.LeftToe => LeftLegColor,
                StickJoint.RightFoot or StickJoint.RightToe => RightLegColor,
                _ => Color(255, 255, 255, 230),
            };
            var radius = (endpoint ? 4.3f : 3.1f) * scale;
            dl.AddCircleFilled(p, radius, color, 14);
            dl.AddCircle(p, radius + 0.4f * scale, endpoint ? Color(8, 9, 15, 210) : Accent, 14, 1f * scale);
        }
        if (points.TryGetValue(StickJoint.Head, out var head))
        {
            var radius = 10f * scale;
            if (points.TryGetValue(StickJoint.Neck, out var neck)) radius = Math.Clamp(Vector2.Distance(head, neck) * 0.55f, 6f * scale, 15f * scale);
            dl.AddCircleFilled(head, radius + 2f * scale, Color(8, 9, 15, 230), 24);
            dl.AddCircleFilled(head, radius, Color(246, 222, 232), 24);
            dl.AddCircle(head, radius, Accent, 24, 1.3f * scale);
        }
    }

    private static uint SegmentColor(StickJoint from, StickJoint to)
    {
        if (IsLeftArm(from) || IsLeftArm(to)) return LeftArmColor;
        if (IsRightArm(from) || IsRightArm(to)) return RightArmColor;
        if (IsLeftLeg(from) || IsLeftLeg(to)) return LeftLegColor;
        if (IsRightLeg(from) || IsRightLeg(to)) return RightLegColor;
        return TorsoColor;
    }

    private static bool IsLeftArm(StickJoint joint)
        => joint is StickJoint.LeftShoulder or StickJoint.LeftElbow or StickJoint.LeftHand;

    private static bool IsRightArm(StickJoint joint)
        => joint is StickJoint.RightShoulder or StickJoint.RightElbow or StickJoint.RightHand;

    private static bool IsLeftLeg(StickJoint joint)
        => joint is StickJoint.LeftUpperLeg or StickJoint.LeftKnee or StickJoint.LeftFoot or StickJoint.LeftToe;

    private static bool IsRightLeg(StickJoint joint)
        => joint is StickJoint.RightUpperLeg or StickJoint.RightKnee or StickJoint.RightFoot or StickJoint.RightToe;

    private static void DrawGifBadge(ImDrawListPtr dl, Vector2 boxMin, Vector2 boxMax, float scale)
    {
        const string label = "GIF 循环";
        var width = ImGui.CalcTextSize(label).X + 10f * scale;
        var min = new Vector2(boxMax.X - width - 8f * scale, boxMin.Y + 8f * scale);
        dl.AddRectFilled(min, min + new Vector2(width, 17f * scale), Color(72, 42, 90, 210), 8f * scale);
        dl.AddText(min + new Vector2(5f * scale, 0f), Accent, label);
    }

    private void DrawModelOverview(ImDrawListPtr dl, ModOption option, ModOverview overview, string modRoot, float top, float bottom, float left, float right, float scale)
    {
        var boxMin = new Vector2(left, top);
        var boxMax = new Vector2(right, bottom);
        var state = modelPreviews.Request(overview, modRoot);
        if (state.Ready && state.Texture is { } wrap)
        {
            var availableW = boxMax.X - boxMin.X;
            var availableH = boxMax.Y - boxMin.Y;
            var size = MathF.Min(availableW, availableH);
            var imageMin = new Vector2(boxMin.X + (availableW - size) * 0.5f, boxMin.Y + (availableH - size) * 0.5f);
            var imageMax = imageMin + new Vector2(size, size);
            dl.AddImage(wrap.Handle, imageMin, imageMax, Vector2.Zero, Vector2.One, Color(255, 255, 255, 255));
            if (overview.OptionTexturePreviewPath is { Length: > 0 } texturePath
                && modelPreviews.GetRawTexturePreview(texturePath) is { } rawTexture)
                DrawRawTextureQuadrant(dl, rawTexture, imageMin, size, scale);
            dl.AddRect(imageMin, imageMax, Color(185, 170, 205, 190), 6f * scale, 1f * scale);
            return;
        }

        if (state.Loading)
        {
            dl.AddRectFilled(boxMin, boxMax, ViewportBg, 8f * scale);
            dl.AddRect(boxMin, boxMax, Color(78, 69, 98, 180), 8f * scale, 1f * scale);
            DrawCenteredMessage(dl, "正在渲染完整模型与贴图…", boxMin, boxMax, Muted, scale);
            return;
        }

        // Render failed or there are no meshes: prefer the mod's own cover/preview image, otherwise show the reason.
        if (config.ShowModImage && textures.GetImage(overview.ImagePath) is { } cover)
        {
            var availableW = boxMax.X - boxMin.X;
            var availableH = boxMax.Y - boxMin.Y;
            var size = FitImage(cover, availableW, availableH);
            var imageMin = new Vector2(boxMin.X + (availableW - size.X) * 0.5f, boxMin.Y + (availableH - size.Y) * 0.5f);
            var imageMax = imageMin + size;
            dl.AddImage(cover.Handle, imageMin, imageMax, Vector2.Zero, Vector2.One, Color(255, 255, 255, 255));
            dl.AddRect(imageMin, imageMax, Color(185, 170, 205, 190), 6f * scale, 1f * scale);
            dl.AddText(new Vector2(boxMin.X + 8f * scale, boxMax.Y - 20f * scale), Muted, "使用 Mod 自带预览图");
            return;
        }

        dl.AddRectFilled(boxMin, boxMax, ViewportBg, 8f * scale);
        dl.AddRect(boxMin, boxMax, Color(78, 69, 98, 180), 8f * scale, 1f * scale);
        var message = string.IsNullOrWhiteSpace(state.Error) ? "无法生成模型效果图" : $"模型渲染失败：{state.Error}";
        DrawWrappedText(dl, message + "\n\n该 Mod 可能没有可供渲染的 .mdl 模型，或缺少材质/贴图映射。", boxMin + new Vector2(14f * scale, 16f * scale), boxMax.X - boxMin.X - 28f * scale, Muted, scale);
    }

    private static void DrawLocalPreviewImage(ImDrawListPtr dl, IDalamudTextureWrap image, float top, float bottom, float left, float right, float scale)
    {
        var boxMin = new Vector2(left, top);
        var boxMax = new Vector2(right, bottom);
        dl.AddRectFilled(boxMin, boxMax, ViewportBg, 8f * scale);
        dl.AddRect(boxMin, boxMax, Color(78, 69, 98, 180), 8f * scale, 1f * scale);

        var padding = 4f * scale;
        var availableW = MathF.Max(1f, boxMax.X - boxMin.X - 2f * padding);
        var availableH = MathF.Max(1f, boxMax.Y - boxMin.Y - 2f * padding);
        var imageSize = FitImage(image, availableW, availableH);
        var imageMin = new Vector2(boxMin.X + (boxMax.X - boxMin.X - imageSize.X) * 0.5f,
            boxMin.Y + (boxMax.Y - boxMin.Y - imageSize.Y) * 0.5f);
        var imageMax = imageMin + imageSize;
        dl.AddImage(image.Handle, imageMin, imageMax, Vector2.Zero, Vector2.One, Color(255, 255, 255, 255));
        dl.AddRect(imageMin, imageMax, Color(185, 170, 205, 190), 4f * scale, 1f * scale);

        const string label = "本地预览图";
        var badgeMin = new Vector2(boxMin.X + 8f * scale, boxMin.Y + 8f * scale);
        var badgeMax = badgeMin + new Vector2(ImGui.CalcTextSize(label).X + 10f * scale, 18f * scale);
        dl.AddRectFilled(badgeMin, badgeMax, Color(72, 42, 90, 215), 8f * scale);
        dl.AddText(badgeMin + new Vector2(5f * scale, 0f), Accent, label);
    }

    private static void DrawRawTextureQuadrant(ImDrawListPtr dl, IDalamudTextureWrap texture, Vector2 imageMin, float imageSize, float scale)
    {
        var half = imageSize * 0.5f;
        var panelMin = imageMin + new Vector2(half, half);
        var panelMax = panelMin + new Vector2(half, half);
        dl.AddRectFilled(panelMin, panelMax, Color(12, 13, 20, 255));
        dl.AddLine(panelMin, new Vector2(panelMax.X, panelMin.Y), Color(255, 255, 255, 28), 1f * scale);
        dl.AddLine(panelMin, new Vector2(panelMin.X, panelMax.Y), Color(255, 255, 255, 28), 1f * scale);

        var padding = 4f * scale;
        var fit = FitImage(texture, MathF.Max(1f, half - 2f * padding), MathF.Max(1f, half - 2f * padding));
        var texMin = panelMin + new Vector2((half - fit.X) * 0.5f, (half - fit.Y) * 0.5f);
        var texMax = texMin + fit;
        dl.AddImage(texture.Handle, texMin, texMax, Vector2.Zero, Vector2.One, Color(255, 255, 255, 255));
        dl.AddRect(texMin, texMax, Color(185, 170, 205, 190), 3f * scale, 1f * scale);

        const string label = "贴图原图";
        var badgeMin = panelMin + new Vector2(6f * scale, 6f * scale);
        var badgeMax = badgeMin + new Vector2(ImGui.CalcTextSize(label).X + 8f * scale, 16f * scale);
        dl.AddRectFilled(badgeMin, badgeMax, Color(72, 42, 90, 215), 6f * scale);
        dl.AddText(badgeMin + new Vector2(4f * scale, 0f), Accent, label);
    }

    private void DrawGeneric(ImDrawListPtr dl, ModOption option, float top, float bottom, float left, float right, float scale)
    {
        var boxMin = new Vector2(left, top);
        var boxMax = new Vector2(right, bottom);
        dl.AddRectFilled(boxMin, boxMax, ViewportBg, 8f * scale);
        dl.AddRect(boxMin, boxMax, Color(78, 69, 98, 180), 8f * scale, 1f * scale);

        var previewImage = config.ShowModImage ? textures.GetImage(option.ModImagePath) : null;
        var textWidth = boxMax.X - boxMin.X - 28f * scale;
        if (previewImage is not null)
        {
            var boxHeight = boxMax.Y - boxMin.Y;
            var imageSize = FitImage(previewImage, 120f * scale, MathF.Max(24f * scale, boxHeight - 16f * scale));
            var imageMin = new Vector2(boxMax.X - imageSize.X - 8f * scale, boxMin.Y + (boxHeight - imageSize.Y) * 0.5f);
            var imageMax = imageMin + imageSize;
            dl.AddImage(previewImage.Handle, imageMin, imageMax, Vector2.Zero, Vector2.One, Color(255, 255, 255, 255));
            dl.AddRect(imageMin, imageMax, Color(180, 160, 200, 140), 5f * scale, 1f * scale);
            textWidth -= imageSize.X + 8f * scale;
        }
        var text = option.Kind switch
        {
            ModOptionKind.Vfx => "特效替换 Mod。\n当前卡片显示文件摘要；实际效果由游戏内 VFX 渲染。",
            ModOptionKind.Ui => "界面 / 图标替换 Mod。\n实际效果会在对应界面中按原渲染显示。",
            _ => "该 Mod 没有可实时渲染的模型文件。\n卡片显示 Mod 原始预览图与文件摘要。",
        };
        DrawWrappedText(dl, text, boxMin + new Vector2(14f * scale, 14f * scale), MathF.Max(80f * scale, textWidth), Muted, scale);
        dl.AddText(new Vector2(boxMin.X + 14f * scale, boxMax.Y - 24f * scale), Faint, $"重定向 {option.Files.Count} 个文件");
    }

    private static Vector2 CardSize(ModOptionKind kind, float scale) => kind switch
    {
        ModOptionKind.Animation or ModOptionKind.Model or ModOptionKind.Texture => new Vector2(460f, 536f) * scale,
        _ => new Vector2(340f, 220f) * scale,
    };

    private static Vector2 FitImage(IDalamudTextureWrap image, float maxWidth, float maxHeight)
    {
        var width = MathF.Max(1f, image.Width);
        var height = MathF.Max(1f, image.Height);
        var factor = MathF.Min(maxWidth / width, maxHeight / height);
        return new Vector2(width * factor, height * factor);
    }

    private static string KindName(ModOptionKind kind) => kind switch
    {
        ModOptionKind.Animation => "动画 Mod",
        ModOptionKind.Model => "模型替换",
        ModOptionKind.Texture => "贴图 / 材质",
        ModOptionKind.Vfx => "特效 Mod",
        ModOptionKind.Ui => "界面 Mod",
        _ => "其他 Mod",
    };

    private static string Fit(string text, float maxWidth, float sizeFactor)
    {
        if (string.IsNullOrEmpty(text)) return "";
        if (ImGui.CalcTextSize(text).X * sizeFactor <= maxWidth) return text;
        var trimmed = text;
        while (trimmed.Length > 1 && ImGui.CalcTextSize(trimmed + "…").X * sizeFactor > maxWidth) trimmed = trimmed[..^1];
        return trimmed + "…";
    }

    private static void DrawWrappedText(ImDrawListPtr dl, string text, Vector2 at, float maxWidth, uint color, float scale)
    {
        var y = at.Y;
        var lineHeight = ImGui.GetTextLineHeight() + 3f * scale;
        foreach (var raw in text.Split('\n'))
        {
            var line = "";
            foreach (var ch in raw)
            {
                var next = line + ch;
                if (line.Length > 0 && ImGui.CalcTextSize(next).X > maxWidth)
                {
                    dl.AddText(new Vector2(at.X, y), color, line);
                    y += lineHeight;
                    line = ch.ToString();
                }
                else line = next;
            }
            if (line.Length > 0) { dl.AddText(new Vector2(at.X, y), color, line); y += lineHeight; }
        }
    }

    private static void DrawCenteredMessage(ImDrawListPtr dl, string text, Vector2 min, Vector2 max, uint color, float scale)
    {
        var size = ImGui.CalcTextSize(text);
        var pos = new Vector2(min.X + (max.X - min.X - size.X) * 0.5f, min.Y + (max.Y - min.Y) * 0.5f - size.Y * 0.5f);
        dl.AddText(pos, color, text);
        var t = (float)ImGui.GetTime();
        var dots = (int)(t * 2f) % 4;
        dl.AddText(pos + new Vector2(size.X * 0.5f - 6f * scale, size.Y + 6f * scale), Faint, new string('.', dots));
    }

    private static uint Color(byte r, byte g, byte b, byte a = 255)
        => ((uint)a << 24) | ((uint)b << 16) | ((uint)g << 8) | r;
}
