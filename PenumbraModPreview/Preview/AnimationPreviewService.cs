using System.Collections.Concurrent;
using Dalamud.Plugin.Services;
using PenumbraModPreview.Core.Animation;
using PenumbraModPreview.Core.Mods;
using PenumbraModPreview.Game;

namespace PenumbraModPreview.Preview;

public sealed record AnimationPreviewResult(StickFigureClip? Clip, string? Error, string PapPath)
{
    public bool Ok => Clip is { IsEmpty: false };
}

public sealed class AnimationPreviewService
{
    private readonly IPluginLog log;
    private readonly Configuration config;
    private readonly LiveSkeletonMap skeletonMap;
    private readonly ConcurrentDictionary<string, AnimationPreviewResult> cache = new(StringComparer.OrdinalIgnoreCase);

    public AnimationPreviewService(IPluginLog log, Configuration config, LiveSkeletonMap skeletonMap)
    {
        this.log = log;
        this.config = config;
        this.skeletonMap = skeletonMap;
    }

    public AnimationPreviewResult Get(string modRoot, ModOption option)
        => GetForFiles(modRoot, option.ModDirectory, option.Files);

    /// <summary>Tries the PAP files in order and returns the first clip that can be sampled.</summary>
    public AnimationPreviewResult GetForFiles(string modRoot, string modDirectory, IEnumerable<RedirectFile> files)
    {
        AnimationPreviewResult? firstError = null;
        var tried = 0;
        foreach (var pap in files.Where(f => f.Extension == ".pap"))
        {
            if (tried++ >= 6) break;
            var path = ModMeta.ResolveLocalFile(modRoot, modDirectory, pap.RelativePath)
                       ?? Path.Combine(modRoot, modDirectory, pap.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(path))
            {
                firstError ??= new AnimationPreviewResult(null, $"找不到动画文件：{pap.RelativePath}", path);
                continue;
            }

            var writeTime = File.GetLastWriteTimeUtc(path).Ticks;
            var key = $"{path}\u001f{writeTime}\u001f{modDirectory}\u001f{config.MaxAnimationFrames}";
            if (cache.TryGetValue(key, out var cached))
            {
                if (cached.Ok) return cached;
                firstError ??= cached;
                continue;
            }

            var liveSkeleton = skeletonMap.TryGet();
            var result = Build(path, liveSkeleton);
            // Do not cache a failure that happened only because the player's skeleton was not readable yet.
            if (result.Ok || liveSkeleton is not null) cache[key] = result;
            if (result.Ok) return result;
            firstError ??= result;
        }

        return firstError ?? new AnimationPreviewResult(null, "该 Mod 没有可读取的 PAP 动画文件", "");
    }

    private AnimationPreviewResult Build(string path, LiveSkeletonSnapshot? liveSkeleton)
    {
        try
        {
            var info = new FileInfo(path);
            if (info.Length > 48L * 1024 * 1024)
                return new AnimationPreviewResult(null, "PAP 文件超过 48 MB，已跳过预览", path);

            var bytes = File.ReadAllBytes(path);
            var pap = PapFile.TryParse(bytes, out var parseError);
            if (pap is null) return new AnimationPreviewResult(null, parseError ?? "PAP 解析失败", path);

            var clip = HavokPapPlayer.TryBuildClip(pap, config.MaxAnimationFrames, liveSkeleton, out var sampleError);
            if (clip is null)
            {
                log.Debug($"Stick-figure preview failed for {path}: {sampleError}");
                return new AnimationPreviewResult(null, sampleError ?? "动画采样失败", path);
            }
            return new AnimationPreviewResult(clip, null, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new AnimationPreviewResult(null, ex.Message, path);
        }
    }

    public void Clear() => cache.Clear();
}
