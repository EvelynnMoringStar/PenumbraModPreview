using Dalamud.Bindings.ImGui;
using Dalamud.Game.Command;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using PenumbraModPreview.Ipc;
using PenumbraModPreview.Mods;
using PenumbraModPreview.Preview;
using PenumbraModPreview.Game;

namespace PenumbraModPreview;

public sealed class Plugin : IDalamudPlugin
{
    private const string ShortCommand = "/pmp";
    private const string LongCommand = "/pmodpreview";

    internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;

    private readonly Configuration config;
    private readonly PenumbraIpc penumbra;
    private readonly ModCatalog catalog;
    private readonly ImGuiModRowProbe probe;
    private readonly AnimationPreviewService animations;
    private readonly TextureCache textures;
    private readonly ModelPreviewService modelPreviews;
    private readonly PreviewCoordinator coordinator;
    private readonly ICommandManager commands;
    private readonly IPluginLog log;
    private bool configOpen;

    public Plugin(IDalamudPluginInterface pluginInterface, ICommandManager commands, ITextureProvider textureProvider,
        IGameInteropProvider gameInterop, IDataManager dataManager, IObjectTable objects, IPluginLog log)
    {
        PluginInterface = pluginInterface;
        this.commands = commands;
        this.log = log;

        config = pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        penumbra = new PenumbraIpc(pluginInterface, log);
        catalog = new ModCatalog(log);
        probe = new ImGuiModRowProbe(gameInterop, log);
        animations = new AnimationPreviewService(log, config, new LiveSkeletonMap(objects));
        textures = new TextureCache(textureProvider, dataManager.GameData, log);
        modelPreviews = new ModelPreviewService(textureProvider, dataManager.GameData, log);
        coordinator = new PreviewCoordinator(config, penumbra, catalog, probe, animations, textures, modelPreviews);

        pluginInterface.UiBuilder.Draw += Draw;
        pluginInterface.UiBuilder.OpenConfigUi += ToggleConfig;
        pluginInterface.UiBuilder.OpenMainUi += ToggleConfig;
        commands.AddHandler(ShortCommand, new CommandInfo(OnCommand)
        {
            HelpMessage = "切换 Penumbra Mod 悬停预览设置窗口。用法：/pmp [on|off|refresh]"
        });
        commands.AddHandler(LongCommand, new CommandInfo(OnCommand)
        {
            HelpMessage = "切换 Penumbra Mod 悬停预览设置窗口。用法：/pmodpreview [on|off|refresh]"
        });
    }

    private void Draw()
    {
        penumbra.Update();
        if (config.Enabled)
        {
            coordinator.Update(DateTime.UtcNow);
            coordinator.DrawOverlay();
        }
        if (configOpen) DrawConfigWindow();
    }

    private void ToggleConfig() => configOpen = !configOpen;

    private void OnCommand(string command, string args)
    {
        var verb = args.Trim().ToLowerInvariant();
        if (verb.Length == 0)
        {
            ToggleConfig();
            return;
        }

        if (verb is "on" or "off")
        {
            config.Enabled = verb == "on";
            config.Save();
            if (!config.Enabled) coordinator.Clear();
            log.Information($"Penumbra Mod Preview {(config.Enabled ? "enabled" : "disabled")}.");
            return;
        }

        if (verb is "refresh" or "reload")
        {
            catalog.Clear();
            animations.Clear();
            textures.Clear();
            modelPreviews.Clear();
            coordinator.Clear();
            log.Information("Penumbra Mod Preview caches cleared.");
            return;
        }

        log.Warning("Unknown /pmp argument. Use: /pmp [on|off|refresh]");
    }

    private void DrawConfigWindow()
    {
        ImGui.SetNextWindowSize(new System.Numerics.Vector2(430, 290), ImGuiCond.FirstUseEver);
        if (!ImGui.Begin("Penumbra Mod Preview###PMPConfig", ref configOpen))
        {
            ImGui.End();
            return;
        }

        var enabled = config.Enabled;
        if (ImGui.Checkbox("启用选项悬停预览", ref enabled))
        {
            config.Enabled = enabled;
            if (!enabled) coordinator.Clear();
            config.Save();
        }
        ImGui.TextWrapped("在 Penumbra 的模组列表这一列悬停即可看到 Mod 总览。动画 Mod 显示四视角循环火柴人；模型/贴图 Mod 在后台渲染实际模型与贴图效果图。不会应用 Mod，也不会修改角色。");
        ImGui.Separator();

        var showImage = config.ShowModImage;
        if (ImGui.Checkbox("优先显示 Mod 自带预览图 / CoverImage", ref showImage))
        {
            config.ShowModImage = showImage;
            config.Save();
        }

        ImGui.Separator();
        ImGui.Text($"Penumbra IPC：{(penumbra.IsAvailable ? "已连接" : "未连接")}");
        ImGui.Text($"模组列表悬停钩子：{(probe.Available ? "已启用" : "不可用")}");
        ImGui.TextWrapped("说明：动画 Mod 在卡片中以正视 / 右侧 / 背视 / 顶视四视角循环播放关键骨骼火柴人（GIF 效果）；模型替换/贴图 Mod 在后台渲染实际模型与贴图效果图，不修改当前角色。");
        if (ImGui.Button("清理预览缓存"))
        {
            catalog.Clear();
            animations.Clear();
            textures.Clear();
            modelPreviews.Clear();
            coordinator.Clear();
        }
        ImGui.End();
    }

    public void Dispose()
    {
        PluginInterface.UiBuilder.Draw -= Draw;
        PluginInterface.UiBuilder.OpenConfigUi -= ToggleConfig;
        PluginInterface.UiBuilder.OpenMainUi -= ToggleConfig;
        commands.RemoveHandler(ShortCommand);
        commands.RemoveHandler(LongCommand);
        config.Save();
        probe.Dispose();
        penumbra.Dispose();
        textures.Dispose();
        modelPreviews.Dispose();
        coordinator.Clear();
        animations.Clear();
    }
}
