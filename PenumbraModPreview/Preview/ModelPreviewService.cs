using System.Buffers.Binary;
using System.Collections;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Services;
using Lumina;
using Lumina.Data.Files;
using PenumbraModPreview.Core.Mods;

namespace PenumbraModPreview.Preview;

public sealed record ModelPreviewState(bool Ready, bool Loading, IDalamudTextureWrap? Texture, string? Error)
{
    public static readonly ModelPreviewState Empty = new(false, false, null, null);
}

/// <summary>
/// Renders the actual meshes and textures of a non-animation mod into a cached 512x512 preview image.
/// MDL/MTRL parsing reuses Penumbra.GameData's mature parsers through cached reflection so this plugin does not
/// take a compile-time dependency or redistribute Penumbra assemblies. Body materials that are not part of the
/// mod render as a neutral mannequin; mod-provided clothing keeps its colorset/texture lookup.
/// </summary>
public sealed class ModelPreviewService : IDisposable
{
    private const int CanvasSize = 512;
    private const int MaxCachedEntries = 32;

    private sealed class Entry
    {
        public required string Key;
        public required ModOverview Overview;
        public required string ModRoot;
        public bool Loading = true;
        public bool Cancelled;
        public byte[]? Pixels;
        public int Width;
        public int Height;
        public IDalamudTextureWrap? Texture;
        public string? Error;
        public long LastAccess;
    }

    private sealed class PenumbraTypes
    {
        public required Type MdlType;
        public required Type MtrlType;
        public required PropertyInfo MdlValid;
        public required FieldInfo MdlRemainingData;
        public required FieldInfo MdlVertexOffset;
        public required FieldInfo MdlIndexOffset;
        public required FieldInfo MdlIndexBufferSize;
        public required FieldInfo MdlLods;
        public required FieldInfo MdlMeshes;
        public required FieldInfo MdlVertexDeclarations;
        public required FieldInfo MdlMaterials;
        public required FieldInfo MdlSubMeshes;
        public required FieldInfo MdlAttributes;
        public required FieldInfo LodMeshIndex;
        public required FieldInfo LodMeshCount;
        public required FieldInfo MeshVertexCount;
        public required FieldInfo MeshIndexCount;
        public required FieldInfo MeshMaterialIndex;
        public required FieldInfo MeshStartIndex;
        public required FieldInfo MeshSubMeshIndex;
        public required FieldInfo MeshSubMeshCount;
        public required FieldInfo SubMeshIndexOffset;
        public required FieldInfo SubMeshIndexCount;
        public required FieldInfo SubMeshAttributeIndexMask;
        public required PropertyInfo MeshVbo1;
        public required PropertyInfo MeshVbo2;
        public required PropertyInfo MeshVbo3;
        public required PropertyInfo MeshVbs1;
        public required PropertyInfo MeshVbs2;
        public required PropertyInfo MeshVbs3;
        public required FieldInfo DeclarationElements;
        public required FieldInfo ElementStream;
        public required FieldInfo ElementOffset;
        public required FieldInfo ElementType;
        public required FieldInfo ElementUsage;
        public required FieldInfo ElementUsageIndex;
        public required FieldInfo MtrlTextures;
        public required FieldInfo MtrlTexturePath;
        public required FieldInfo MtrlTable;
        public required FieldInfo MtrlShaderPackage;
        public required FieldInfo ShaderPackageName;
        public required FieldInfo ShaderPackageFlags;
        public required FieldInfo ShaderConstants;
        public required FieldInfo ShaderConstantId;
        public required FieldInfo ShaderConstantOffset;
        public required FieldInfo ShaderConstantSize;
        public required FieldInfo ShaderValues;
        public required FieldInfo ShaderKeys;
        public required FieldInfo ShaderKeyId;
        public required FieldInfo ShaderKeyValue;
        public required PropertyInfo RowDiffuseColor;
        public required FieldInfo HalfRed;
        public required FieldInfo HalfGreen;
        public required FieldInfo HalfBlue;
    }

    private sealed class TexData
    {
        public int W;
        public int H;
        public byte[] Bgra = [];
        public bool HasAlpha;

        public static TexData Create(int width, int height, byte[] bgra)
        {
            const int max = 512;
            if (width <= max && height <= max) return Finish(new TexData { W = width, H = height, Bgra = bgra });
            var nw = Math.Min(width, max);
            var nh = Math.Min(height, max);
            var dst = new byte[nw * nh * 4];
            for (var y = 0; y < nh; y++)
            {
                var sy = (int)((long)y * height / nh);
                for (var x = 0; x < nw; x++)
                {
                    var sx = (int)((long)x * width / nw);
                    Buffer.BlockCopy(bgra, (sy * width + sx) * 4, dst, (y * nw + x) * 4, 4);
                }
            }
            return Finish(new TexData { W = nw, H = nh, Bgra = dst });
        }

        private static TexData Finish(TexData data)
        {
            for (var i = 3; i < data.Bgra.Length; i += 4)
                if (data.Bgra[i] < 250) { data.HasAlpha = true; break; }
            return data;
        }

        public void Sample(float u, float v, out float b, out float g, out float r, out float a)
        {
            u -= MathF.Floor(u);
            v -= MathF.Floor(v);
            var fx = u * W - 0.5f;
            var fy = v * H - 0.5f;
            var x0 = (int)MathF.Floor(fx);
            var y0 = (int)MathF.Floor(fy);
            var tx = fx - x0;
            var ty = fy - y0;
            var x1 = x0 + 1;
            var y1 = y0 + 1;
            x0 = Math.Clamp(x0, 0, W - 1);
            x1 = Math.Clamp(x1, 0, W - 1);
            y0 = Math.Clamp(y0, 0, H - 1);
            y1 = Math.Clamp(y1, 0, H - 1);
            var i00 = (y0 * W + x0) * 4;
            var i10 = (y0 * W + x1) * 4;
            var i01 = (y1 * W + x0) * 4;
            var i11 = (y1 * W + x1) * 4;
            b = LerpBgra(Bgra, i00, i10, i01, i11, 0, tx, ty) / 255f;
            g = LerpBgra(Bgra, i00, i10, i01, i11, 1, tx, ty) / 255f;
            r = LerpBgra(Bgra, i00, i10, i01, i11, 2, tx, ty) / 255f;
            a = LerpBgra(Bgra, i00, i10, i01, i11, 3, tx, ty) / 255f;
        }

        private static float LerpBgra(byte[] data, int i00, int i10, int i01, int i11, int c, float tx, float ty)
        {
            var top = data[i00 + c] * (1f - tx) + data[i10 + c] * tx;
            var bottom = data[i01 + c] * (1f - tx) + data[i11 + c] * tx;
            return top * (1f - ty) + bottom * ty;
        }
    }

    private readonly record struct Vertex(Vector3 P, Vector3 N, Vector2 UV);
    private readonly record struct Tri(int A, int B, int C, int Mat);
    private readonly record struct ColorRow(float R, float G, float B);
    private readonly record struct ElementSpec(byte Stream, byte Offset, byte Type, byte Usage, byte UsageIndex, bool Valid);

    private sealed class MaterialData
    {
        public TexData? IdTexture;
        public TexData? DiffuseTexture;
        public TexData? NormalTexture;
        public bool UseBlueOpacity;
        public bool HasAlphaThreshold;
        public float AlphaThreshold = 1f;
        public bool HasTransparency;
        public bool CullBackfaces = true;
        public bool UseDiffuseTexture;
        public List<ColorRow>? Rows;

        public Vector3 Sample(float u, float v, out float opacity)
        {
            opacity = 1f;
            if (UseBlueOpacity && NormalTexture is not null)
            {
                NormalTexture.Sample(u, v, out var blue, out _, out _, out _);
                opacity = Math.Clamp(blue / MathF.Max(AlphaThreshold, 0.001f), 0f, 1f);
            }
            if (UseDiffuseTexture && DiffuseTexture is not null)
            {
                DiffuseTexture.Sample(u, v, out var db, out var dg, out var dr, out var da);
                if (HasAlphaThreshold && DiffuseTexture.HasAlpha) opacity *= Math.Clamp(da / AlphaThreshold, 0f, 1f);
                return new Vector3(dr, dg, db);
            }
            if (IdTexture is not null && Rows is { Count: >= 16 })
            {
                IdTexture.Sample(u, v, out var b, out var g, out var r, out _);
                _ = b;
                var pair = Math.Clamp((int)MathF.Round(r * 15f), 0, 15);
                float blendA = g;
                ColorRow ra, rb;
                if (Rows.Count >= 32)
                {
                    // All Dawntrail (and upgraded characterlegacy) color tables use 16 consecutive pairs:
                    // pair n = row 2n (color A) / 2n+1 (color B).
                    ra = Rows[pair * 2];
                    rb = Rows[pair * 2 + 1];
                }
                else
                {
                    ra = Rows[pair % Rows.Count];
                    rb = Rows[(pair + 1) % Rows.Count];
                }
                var cr = ra.R * blendA + rb.R * (1f - blendA);
                var cg = ra.G * blendA + rb.G * (1f - blendA);
                var cb = ra.B * blendA + rb.B * (1f - blendA);
                return new Vector3(MathF.Pow(MathF.Max(0, cr), 1f / 2.2f), MathF.Pow(MathF.Max(0, cg), 1f / 2.2f), MathF.Pow(MathF.Max(0, cb), 1f / 2.2f));
            }
            if (IdTexture is not null)
            {
                IdTexture.Sample(u, v, out var b, out var g, out var r, out _);
                return new Vector3(r, g, b);
            }
            if (DiffuseTexture is not null)
            {
                DiffuseTexture.Sample(u, v, out var b, out var g, out var r, out var a);
                if (HasAlphaThreshold && DiffuseTexture.HasAlpha) opacity *= Math.Clamp(a / AlphaThreshold, 0f, 1f);
                return new Vector3(r, g, b);
            }
            if (Rows is { Count: > 0 })
            {
                // Materials without an id/diffuse map still carry the item's default color in row 0.
                var row = Rows[0];
                return new Vector3(MathF.Pow(MathF.Max(0, row.R), 1f / 2.2f), MathF.Pow(MathF.Max(0, row.G), 1f / 2.2f), MathF.Pow(MathF.Max(0, row.B), 1f / 2.2f));
            }
            // Unresolved body material: neutral mannequin torso/limbs.
            return new Vector3(0.64f, 0.63f, 0.66f);
        }
    }

    private readonly ITextureProvider textureProvider;
    private readonly GameData gameData;
    private readonly IPluginLog log;
    private readonly object sync = new();
    private readonly Dictionary<string, Entry> cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (DateTime WriteTime, IDalamudTextureWrap Wrap)> rawTexCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConditionalWeakTable<ModOverview, string> keys = new();
    private readonly SemaphoreSlim gate = new(2);
    private readonly CancellationTokenSource cancel = new();
    private readonly Lazy<PenumbraTypes?> types;
    private readonly Lazy<OtterTexHelper?> otterTex;
    private readonly Dictionary<Type, MethodInfo?> convertMethods = new();
    private long accessCounter;
    private bool disposed;

    public ModelPreviewService(ITextureProvider textureProvider, GameData gameData, IPluginLog log)
    {
        this.textureProvider = textureProvider;
        this.gameData = gameData;
        this.log = log;
        types = new Lazy<PenumbraTypes?>(LoadTypes);
        otterTex = new Lazy<OtterTexHelper?>(OtterTexHelper.TryCreate);
    }

    public ModelPreviewState Request(ModOverview overview, string modRoot)
    {
        if (disposed) return ModelPreviewState.Empty;
        var key = keys.GetValue(overview, o => $"{o.ModDirectory}#{RuntimeHelpers.GetHashCode(o)}");

        Entry entry;
        bool startJob = false;
        lock (sync)
        {
            if (!cache.TryGetValue(key, out entry!))
            {
                entry = new Entry { Key = key, Overview = overview, ModRoot = modRoot };
                cache[key] = entry;
                startJob = true;
            }
            entry.LastAccess = ++accessCounter;
        }

        if (startJob) StartJob(entry);

        byte[]? pendingPixels = null;
        int w = 0, h = 0;
        lock (sync)
        {
            if (!entry.Loading && entry.Texture is null && entry.Error is null && entry.Pixels is not null)
            {
                pendingPixels = entry.Pixels;
                w = entry.Width;
                h = entry.Height;
                entry.Pixels = null;
            }
        }
        if (pendingPixels is not null)
        {
            try
            {
                var wrap = textureProvider.CreateFromRaw(RawImageSpecification.Bgra32(w, h), pendingPixels, "PMP model preview");
                lock (sync) entry.Texture = wrap;
            }
            catch (Exception ex)
            {
                lock (sync) entry.Error = "无法上传预览图：" + ex.Message;
            }
        }

        lock (sync)
        {
            TrimCache();
            if (entry.Loading) return new ModelPreviewState(false, true, null, null);
            if (entry.Texture is not null) return new ModelPreviewState(true, false, entry.Texture, null);
            return new ModelPreviewState(false, false, null, entry.Error);
        }
    }

    public bool IsPending(ModOverview overview)
    {
        if (disposed) return false;
        lock (sync)
        {
            if (!keys.TryGetValue(overview, out var key)) return false;
            return cache.TryGetValue(key, out var entry) && entry.Loading;
        }
    }

    /// <summary>Decodes a mod texture file into a GPU wrap for the raw-texture view in option previews.</summary>
    public IDalamudTextureWrap? GetRawTexturePreview(string? localPath)
    {
        if (disposed || string.IsNullOrWhiteSpace(localPath) || !File.Exists(localPath)) return null;
        try
        {
            var writeTime = File.GetLastWriteTimeUtc(localPath);
            lock (sync)
            {
                if (rawTexCache.TryGetValue(localPath, out var cached) && cached.WriteTime == writeTime)
                    return cached.Wrap;
            }

            var data = DecodeTexBytes(File.ReadAllBytes(localPath), localPath);
            if (data is null) return null;
            var wrap = textureProvider.CreateFromRaw(RawImageSpecification.Bgra32(data.W, data.H), data.Bgra, "PMP texture preview");
            lock (sync)
            {
                if (disposed)
                {
                    try { (wrap as IDisposable)?.Dispose(); } catch { }
                    return null;
                }
                if (rawTexCache.TryGetValue(localPath, out var previous))
                {
                    try { (previous.Wrap as IDisposable)?.Dispose(); } catch { }
                }
                rawTexCache[localPath] = (writeTime, wrap);
            }
            return wrap;
        }
        catch (Exception ex)
        {
            log?.Debug($"Raw texture preview failed for {localPath}: {ex.Message}");
            return null;
        }
    }

    private void StartJob(Entry entry)
    {
        _ = Task.Run(async () =>
        {
            var token = cancel.Token;
            var acquired = false;
            try
            {
                await gate.WaitAsync(token).ConfigureAwait(false);
                acquired = true;
                var result = RenderPixels(entry.Overview, entry.ModRoot, token);
                lock (sync)
                {
                    if (entry.Cancelled || token.IsCancellationRequested) return;
                    entry.Loading = false;
                    entry.Error = result.Error;
                    entry.Pixels = result.Pixels;
                    entry.Width = result.Width;
                    entry.Height = result.Height;
                }
            }
            catch (OperationCanceledException)
            {
                lock (sync) { entry.Loading = false; entry.Error = "预览已取消"; }
            }
            catch (Exception ex)
            {
                lock (sync) { entry.Loading = false; entry.Error = ex.Message; }
            }
            finally
            {
                if (acquired)
                {
                    try { gate.Release(); } catch (ObjectDisposedException) { }
                }
            }
        });
    }

    private void TrimCache()
    {
        while (cache.Count > MaxCachedEntries)
        {
            var victim = cache.Values.Where(e => !e.Loading).OrderBy(e => e.LastAccess).FirstOrDefault();
            if (victim is null) break;
            cache.Remove(victim.Key);
            try { (victim.Texture as IDisposable)?.Dispose(); } catch { }
        }
    }

    public void Clear()
    {
        lock (sync)
        {
            foreach (var entry in cache.Values)
            {
                entry.Cancelled = true;
                try { (entry.Texture as IDisposable)?.Dispose(); } catch { }
            }
            cache.Clear();
            foreach (var cached in rawTexCache.Values)
            {
                try { (cached.Wrap as IDisposable)?.Dispose(); } catch { }
            }
            rawTexCache.Clear();
            accessCounter = 0;
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        cancel.Cancel();
        Clear();
        gate.Dispose();
        cancel.Dispose();
    }

    private (byte[]? Pixels, int Width, int Height, string? Error) RenderPixels(ModOverview overview, string modRoot, CancellationToken token)
    {
        try
        {
            var penumbra = types.Value;
            if (penumbra is null) return (null, 0, 0, "未找到 Penumbra.GameData，无法解析模型");

            var previewMap = BuildMap(overview.PreviewFiles);
            var allMap = BuildMap(overview.Files);
            var models = SelectModels(overview, modRoot);
            if (models.Count == 0) return (null, 0, 0, "该 Mod 没有可渲染的 .mdl 模型");

            var verts = new List<Vertex>(120_000);
            var tris = new List<Tri>(200_000);
            var materials = new List<MaterialData>();
            var materialIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var texCache = new Dictionary<string, TexData?>(StringComparer.OrdinalIgnoreCase);
            var ctx = new RenderContext(penumbra, gameData, previewMap, allMap, modRoot, overview.ModDirectory, overview.ImcAttributeMasks, texCache, materials, materialIndex, token);

            foreach (var (gamePath, localPath) in models)
            {
                token.ThrowIfCancellationRequested();
                try { ReadModel(penumbra, ctx, gamePath, localPath, verts, tris); }
                catch (Exception ex)
                {
                    ctx.Errors.Add($"{Path.GetFileName(localPath)}: {ex.Message}");
                    log?.Debug(ex, $"Model preview skipped {localPath}");
                }
            }

            if (verts.Count == 0 || tris.Count == 0)
                return (null, 0, 0, "模型没有可渲染的三角形" + (ctx.Errors.Count > 0 ? "：" + string.Join("；", ctx.Errors.Take(3)) : string.Empty));
            if (tris.Count > 700_000) return (null, 0, 0, "模型面数过高，已跳过实时渲染");

            return (Rasterize(verts, tris, materials, token), CanvasSize, CanvasSize, null);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            log?.Warning(ex, "Model preview render failed.");
            return (null, 0, 0, ex.Message);
        }
    }

    private sealed class RenderContext
    {
        public readonly PenumbraTypes Types;
        public readonly GameData GameData;
        public readonly Dictionary<string, RedirectFile> PreviewMap;
        public readonly Dictionary<string, RedirectFile> AllMap;
        public readonly string ModRoot;
        public readonly string ModDirectory;
        public readonly IReadOnlyDictionary<string, int> ImcMasks;
        public readonly Dictionary<string, TexData?> TexCache;
        public readonly List<MaterialData> Materials;
        public readonly Dictionary<string, int> MaterialIndex;
        public readonly CancellationToken Token;
        public readonly List<string> Errors = [];

        public RenderContext(PenumbraTypes types, GameData gameData, Dictionary<string, RedirectFile> previewMap,
            Dictionary<string, RedirectFile> allMap, string modRoot, string modDirectory, IReadOnlyDictionary<string, int> imcMasks,
            Dictionary<string, TexData?> texCache,
            List<MaterialData> materials, Dictionary<string, int> materialIndex, CancellationToken token)
        {
            Types = types; GameData = gameData; PreviewMap = previewMap; AllMap = allMap;
            ModRoot = modRoot; ModDirectory = modDirectory; ImcMasks = imcMasks;
            TexCache = texCache; Materials = materials; MaterialIndex = materialIndex; Token = token;
        }
    }

    private static Dictionary<string, RedirectFile> BuildMap(IReadOnlyList<RedirectFile> files)
    {
        var map = new Dictionary<string, RedirectFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            var key = file.GamePath.Replace('\\', '/').TrimStart('/');
            // Later selected options override earlier ones, matching Penumbra's option application order.
            map[key] = file;
            map["file:" + Path.GetFileName(file.GamePath)] = file;
            map["local:" + Path.GetFileName(file.RelativePath)] = file;
        }
        return map;
    }

    private static List<(string GamePath, string LocalPath)> SelectModels(ModOverview overview, string modRoot)
    {
        var source = overview.PreviewFiles.Any(f => f.Extension == ".mdl") ? overview.PreviewFiles : overview.Files;
        var models = new List<(string GamePath, string LocalPath)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in source.Where(f => f.Extension == ".mdl"))
        {
            var modelKey = file.GamePath.Replace('\\', '/').TrimStart('/');
            if (!seen.Add(modelKey)) continue;
            var local = ModMeta.ResolveLocalFile(modRoot, overview.ModDirectory, file.RelativePath);
            if (local is not null) models.Add((file.GamePath, local));
        }
        if (models.Count == 0) return models;

        var preferred = new[] { "c0201", "c0401", "c0101" };
        string? race = preferred.FirstOrDefault(code => models.Any(m => RaceCode(m.GamePath) == code))
                       ?? models.Select(m => RaceCode(m.GamePath)).FirstOrDefault(code => code is not null);
        if (race is null) return models;
        var filtered = models.Where(m => RaceCode(m.GamePath) is null || RaceCode(m.GamePath) == race).ToList();
        return filtered.Count > 0 ? filtered : models;
    }

    private static string? RaceCode(string gamePath)
    {
        var name = Path.GetFileName(gamePath);
        if (name.Length < 5 || (name[0] != 'c' && name[0] != 'd' && name[0] != 'm')) return null;
        for (var i = 1; i < 5; i++) if (!char.IsDigit(name[i])) return null;
        return name[..5];
    }

    private void ReadModel(PenumbraTypes T, RenderContext ctx, string gamePath, string localPath, List<Vertex> verts, List<Tri> tris)
    {
        var mdl = Activator.CreateInstance(T.MdlType, new object[] { File.ReadAllBytes(localPath) })!;
        if (T.MdlValid.GetValue(mdl) is not true) return;
        if (T.MdlRemainingData.GetValue(mdl) is not byte[] data || data.Length == 0) return;
        if (T.MdlVertexOffset.GetValue(mdl) is not uint[] vertexOffsets || vertexOffsets.Length == 0) return;
        if (T.MdlIndexOffset.GetValue(mdl) is not uint[] indexOffsets || indexOffsets.Length == 0) return;
        var indexBufferSizes = T.MdlIndexBufferSize.GetValue(mdl) as uint[];
        if (T.MdlLods.GetValue(mdl) is not Array lods || lods.Length == 0) return;
        if (T.MdlMeshes.GetValue(mdl) is not Array meshes || meshes.Length == 0) return;
        if (T.MdlVertexDeclarations.GetValue(mdl) is not Array declarations || declarations.Length == 0) return;
        if (T.MdlMaterials.GetValue(mdl) is not string[] materialNames) return;

        var lod = lods.GetValue(0)!;
        var meshStart = Convert.ToInt32(T.LodMeshIndex.GetValue(lod));
        var meshCount = Convert.ToInt32(T.LodMeshCount.GetValue(lod));
        var decl = declarations.GetValue(0)!;
        if (T.DeclarationElements.GetValue(decl) is not Array elements || elements.Length == 0) return;

        var specs = new List<ElementSpec>(elements.Length);
        foreach (var e in elements)
        {
            specs.Add(new ElementSpec(
                (byte)T.ElementStream.GetValue(e)!, (byte)T.ElementOffset.GetValue(e)!,
                (byte)T.ElementType.GetValue(e)!, (byte)T.ElementUsage.GetValue(e)!,
                (byte)T.ElementUsageIndex.GetValue(e)!, true));
        }
        ElementSpec? posEl = specs.Where(e => e.Valid && e.Usage == 0).Cast<ElementSpec?>().FirstOrDefault();
        ElementSpec? normEl = specs.Where(e => e.Valid && e.Usage == 3).Cast<ElementSpec?>().FirstOrDefault();
        ElementSpec? uvEl = specs.Where(e => e.Valid && e.Usage == 4 && e.UsageIndex == 0).Cast<ElementSpec?>().FirstOrDefault()
                              ?? specs.Where(e => e.Valid && e.Usage == 4).Cast<ElementSpec?>().FirstOrDefault();

        var vbase = (int)vertexOffsets[0];
        var ibase = (int)indexOffsets[0];
        long lodIndexTotal = 0;
        for (var mi = meshStart; mi < meshStart + meshCount && mi < meshes.Length; mi++)
            lodIndexTotal += Convert.ToInt64(T.MeshIndexCount.GetValue(meshes.GetValue(mi)!));
        var indexSize = indexBufferSizes is { Length: > 0 } && lodIndexTotal > 0
                        && indexBufferSizes[0] / (double)lodIndexTotal > 3.0 ? 4 : 2;
        var slot = ModelSlot(gamePath);
        var enabledAttributeMask = slot is not null && ctx.ImcMasks.TryGetValue(slot, out var slotMask) ? slotMask : 0x3FF;
        var modelAttributes = T.MdlAttributes.GetValue(mdl) as string[] ?? [];
        for (var mi = meshStart; mi < meshStart + meshCount && mi < meshes.Length; mi++)
        {
            var mesh = meshes.GetValue(mi)!;
            var vertexCount = Convert.ToInt32(T.MeshVertexCount.GetValue(mesh));
            var indexCount = Convert.ToInt32(T.MeshIndexCount.GetValue(mesh));
            if (vertexCount == 0 || indexCount < 3) continue;
            var matIndex = Convert.ToInt32(T.MeshMaterialIndex.GetValue(mesh));
            var matName = matIndex >= 0 && matIndex < materialNames.Length ? materialNames[matIndex] : string.Empty;
            var mat = GetMaterial(T, ctx, matName, gamePath);
            var vbo0 = Convert.ToInt32(T.MeshVbo1.GetValue(mesh));
            var vbo1 = Convert.ToInt32(T.MeshVbo2.GetValue(mesh));
            var vbo2 = Convert.ToInt32(T.MeshVbo3.GetValue(mesh));
            var stride0 = Convert.ToInt32(T.MeshVbs1.GetValue(mesh));
            var stride1 = Convert.ToInt32(T.MeshVbs2.GetValue(mesh));
            var stride2 = Convert.ToInt32(T.MeshVbs3.GetValue(mesh));
            int Offset(int stream) => stream == 0 ? vbo0 : stream == 1 ? vbo1 : vbo2;
            int Stride(int stream) => stream == 0 ? stride0 : stream == 1 ? stride1 : stride2;

            var vertexStart = verts.Count;
            var anyNonZero = false;
            for (var vi = 0; vi < vertexCount; vi++)
            {
                var pe = posEl.GetValueOrDefault();
                var ne = normEl.GetValueOrDefault();
                var ue = uvEl.GetValueOrDefault();
                var p = posEl.HasValue
                    ? ReadVec3(data, vbase + Offset(pe.Stream) + vi * Stride(pe.Stream) + pe.Offset, pe.Type, required: true)
                    : Vector3.Zero;
                if (p != Vector3.Zero) anyNonZero = true;
                var n = normEl.HasValue
                    ? ReadVec3(data, vbase + Offset(ne.Stream) + vi * Stride(ne.Stream) + ne.Offset, ne.Type, required: false)
                    : Vector3.UnitZ;
                if (n.LengthSquared() < 1e-8f) n = Vector3.UnitZ; else n = Vector3.Normalize(n);
                var uv = uvEl.HasValue
                    ? ReadVec2(data, vbase + Offset(ue.Stream) + vi * Stride(ue.Stream) + ue.Offset, ue.Type)
                    : Vector2.Zero;
                verts.Add(new Vertex(p, n, uv));
            }
            if (verts.Count == vertexStart) continue;
            if (!anyNonZero) { verts.RemoveRange(vertexStart, verts.Count - vertexStart); continue; }

            var startIndex = Convert.ToInt32(T.MeshStartIndex.GetValue(mesh));
            var subMeshIndex = Convert.ToInt32(T.MeshSubMeshIndex.GetValue(mesh));
            var subMeshCount = Convert.ToInt32(T.MeshSubMeshCount.GetValue(mesh));
            var subMeshes = T.MdlSubMeshes.GetValue(mdl) as Array;
            if (subMeshes is { Length: > 0 } && subMeshCount > 0)
            {
                for (var si = subMeshIndex; si < subMeshIndex + subMeshCount && si < subMeshes.Length; si++)
                {
                    var subMesh = subMeshes.GetValue(si)!;
                    var attributeMask = Convert.ToUInt32(T.SubMeshAttributeIndexMask.GetValue(subMesh));
                    if (!IsSubmeshVisible(attributeMask, modelAttributes, enabledAttributeMask)) continue;
                    var subOffset = Convert.ToInt32(T.SubMeshIndexOffset.GetValue(subMesh));
                    var subIndexCount = Convert.ToInt32(T.SubMeshIndexCount.GetValue(subMesh));
                    if (!AddIndexRange(subOffset, subIndexCount, vertexStart, vertexCount, mat, indexSize, ibase, data, tris)) return;
                }
            }
            else if (!AddIndexRange(startIndex, indexCount, vertexStart, vertexCount, mat, indexSize, ibase, data, tris)) return;
        }
    }

    private static bool AddIndexRange(int startIndex, int indexCount, int vertexStart, int vertexCount, int mat,
        int indexSize, int ibase, byte[] data, List<Tri> tris)
    {
        if (indexCount < 3) return true;
        var needed = ibase + (startIndex + (long)indexCount) * indexSize;
        if (needed > data.Length) return true;
        for (var k = 0; k + 2 < indexCount; k += 3)
        {
            int ReadIndex(int offset)
            {
                var pos = ibase + (startIndex + offset) * indexSize;
                return indexSize == 4 ? (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos)) : BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(pos));
            }
            var i0 = ReadIndex(k); var i1 = ReadIndex(k + 1); var i2 = ReadIndex(k + 2);
            if (i0 < 0 || i0 >= vertexCount || i1 < 0 || i1 >= vertexCount || i2 < 0 || i2 >= vertexCount) continue;
            tris.Add(new Tri(vertexStart + i0, vertexStart + i1, vertexStart + i2, mat));
            if (tris.Count > 700_000) return false;
        }
        return true;
    }

    private static bool IsSubmeshVisible(uint attributeIndexMask, string[] attributes, int imcAttributeMask)
    {
        if (attributeIndexMask == 0) return true;
        for (var bit = 0; bit < attributes.Length && bit < 32; bit++)
        {
            if ((attributeIndexMask & (1u << bit)) == 0) continue;
            if (IsVariantAttributeEnabled(attributes[bit], imcAttributeMask)) continue;
            return false;
        }
        return true;
    }

    private static bool IsVariantAttributeEnabled(string name, int imcAttributeMask)
    {
        var lower = name.ToLowerInvariant();
        if (!lower.StartsWith("atr_", StringComparison.Ordinal)) return true;
        var v = lower.IndexOf("v_", 4, StringComparison.Ordinal);
        if (v < 0 || v + 2 >= lower.Length) return true;
        var letter = lower[v + 2];
        if (letter < 'a' || letter > 'j') return true;
        return (imcAttributeMask & (1 << (letter - 'a'))) != 0;
    }

    private static string? ModelSlot(string gamePath)
    {
        var name = Path.GetFileNameWithoutExtension(gamePath).ToLowerInvariant();
        if (name.EndsWith("_top")) return "Body";
        if (name.EndsWith("_dwn")) return "Legs";
        if (name.EndsWith("_glv")) return "Hands";
        if (name.EndsWith("_sho")) return "Feet";
        if (name.EndsWith("_met")) return "Head";
        if (name.EndsWith("_ear")) return "Ears";
        if (name.EndsWith("_nek")) return "Neck";
        if (name.EndsWith("_wrs")) return "Wrists";
        if (name.EndsWith("_rir")) return "RFinger";
        if (name.EndsWith("_ril")) return "LFinger";
        return null;
    }

    private static bool TryResolveMaterialRedirect(Dictionary<string, RedirectFile> map, string modelGamePath,
        string normalizedMaterial, string fileName, out RedirectFile? redirect)
    {
        redirect = null;
        if (map.TryGetValue(normalizedMaterial, out redirect)) return true;
        var model = modelGamePath.Replace('\\', '/').TrimStart('/');
        var modelDir = model.IndexOf("/model/", StringComparison.OrdinalIgnoreCase);
        if (modelDir > 0)
        {
            var materialPrefix = model[..modelDir] + "/material/";
            var exactV1 = materialPrefix + "v0001/" + fileName;
            if (map.TryGetValue(exactV1, out redirect)) return true;
            foreach (var pair in map)
            {
                if (!pair.Key.StartsWith(materialPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                if (!pair.Key.EndsWith("/" + fileName, StringComparison.OrdinalIgnoreCase)) continue;
                redirect = pair.Value;
                return true;
            }
        }
        return map.TryGetValue("file:" + fileName, out redirect);
    }

    private int GetMaterial(PenumbraTypes T, RenderContext ctx, string materialName, string modelGamePath)
    {
        ctx.Token.ThrowIfCancellationRequested();
        var normalizedMaterial = materialName.Replace('\\', '/').TrimStart('/');
        var fileName = Path.GetFileName(normalizedMaterial);
        RedirectFile? redirect = null;
        if (!string.IsNullOrEmpty(fileName))
        {
            if (!TryResolveMaterialRedirect(ctx.PreviewMap, modelGamePath, normalizedMaterial, fileName, out redirect))
                TryResolveMaterialRedirect(ctx.AllMap, modelGamePath, normalizedMaterial, fileName, out redirect);
        }

        string? localMaterial = null;
        byte[]? mtrlBytes = null;
        string cacheKey;
        var isVanilla = false;
        if (redirect is not null)
        {
            localMaterial = ModMeta.ResolveLocalFile(ctx.ModRoot, ctx.ModDirectory, redirect.RelativePath);
            cacheKey = localMaterial is not null ? "path:" + localMaterial : "name:" + fileName;
            if (ctx.MaterialIndex.ContainsKey(cacheKey)) return ctx.MaterialIndex[cacheKey];
            if (localMaterial is not null && File.Exists(localMaterial)) mtrlBytes = File.ReadAllBytes(localMaterial);
            if (mtrlBytes is null)
            {
                mtrlBytes = TryLoadVanillaMaterialBytes(ctx, modelGamePath, normalizedMaterial);
                isVanilla = mtrlBytes is not null;
            }
        }
        else
        {
            cacheKey = "vanilla:" + modelGamePath + "\u001f" + normalizedMaterial;
            if (ctx.MaterialIndex.ContainsKey(cacheKey)) return ctx.MaterialIndex[cacheKey];
            mtrlBytes = TryLoadVanillaMaterialBytes(ctx, modelGamePath, normalizedMaterial);
            isVanilla = true;
        }

        if (mtrlBytes is null)
        {
            ctx.Materials.Add(new MaterialData());
            ctx.MaterialIndex[cacheKey] = ctx.Materials.Count - 1;
            return ctx.Materials.Count - 1;
        }

        var material = new MaterialData();
        try
        {
            var mtrl = Activator.CreateInstance(T.MtrlType, new object[] { mtrlBytes })!;
            var shaderName = string.Empty;
            var alphaThreshold = 0f;
            var diffuseMode = false;
            var cullBackfaces = true;
            try
            {
                if (T.MtrlShaderPackage.GetValue(mtrl) is { } shaderPackage)
                {
                    shaderName = T.ShaderPackageName.GetValue(shaderPackage) as string ?? string.Empty;
                    // ShaderPackage.Flags bit 0 is HideBackfaces (Penumbra's "Hide Backfaces" material toggle):
                    // set = cull backfaces, cleared = render both sides.
                    cullBackfaces = (Convert.ToUInt32(T.ShaderPackageFlags.GetValue(shaderPackage) ?? 0u) & 1u) != 0;
                        if (T.ShaderConstants.GetValue(shaderPackage) is Array constants && T.ShaderValues.GetValue(shaderPackage) is byte[] shaderValues)
                    {
                        foreach (var constant in constants)
                        {
                            if (Convert.ToUInt32(T.ShaderConstantId.GetValue(constant)) != 0x29AC0223u) continue;
                            var offset = Convert.ToInt32(T.ShaderConstantOffset.GetValue(constant));
                            var size = Convert.ToInt32(T.ShaderConstantSize.GetValue(constant));
                            if (size >= 4 && offset >= 0 && offset + 4 <= shaderValues.Length)
                                alphaThreshold = BitConverter.ToSingle(shaderValues, offset);
                            break;
                            }
                        }
                        if (T.ShaderKeys.GetValue(shaderPackage) is Array shaderKeys)
                        {
                            foreach (var shaderKey in shaderKeys)
                            {
                                if (Convert.ToUInt32(T.ShaderKeyId.GetValue(shaderKey)) != 0xB616DC5Au) continue;
                                diffuseMode = Convert.ToUInt32(T.ShaderKeyValue.GetValue(shaderKey)) != 0;
                                break;
                            }
                        }
                }
            }
            catch { }

            if (T.MtrlTextures.GetValue(mtrl) is Array textures)
            {
                var texturePaths = new List<string>();
                string? idPath = null, diffusePath = null, normalPath = null;
                var diffuseCandidates = new List<string>();
                foreach (var t in textures)
                {
                    if (T.MtrlTexturePath.GetValue(t) is not string p) continue;
                    p = p.Replace('\\', '/');
                    texturePaths.Add(p);
                    var stem = Path.GetFileNameWithoutExtension(p).ToLowerInvariant();
                    var tokens = stem.Split(new[] { '_', '-', '.', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    bool HasToken(string token) => tokens.Any(t => string.Equals(t, token, StringComparison.OrdinalIgnoreCase));
                    if (HasToken("id") || stem.EndsWith("_id") || stem.Contains("_id_")) idPath ??= p;
                    else if (HasToken("normal") || HasToken("norm") || HasToken("n") || stem.EndsWith("_n") || stem.Contains("_norm")) normalPath ??= p;
                    else if (HasToken("mask") || HasToken("m") || HasToken("spec") || HasToken("specular") || HasToken("s") || stem.EndsWith("_m") || stem.EndsWith("_s") || stem.Contains("_mask") || stem.Contains("_spec") || stem.Contains("_orm")) { }
                    else if (HasToken("d") || HasToken("diffuse") || HasToken("albedo") || HasToken("basecolor") || stem.EndsWith("_d") || stem.Contains("_d_") || stem.Contains("diffuse")) diffusePath ??= p;
                    else diffuseCandidates.Add(p);
                }
                // A texture-only mod relies on the game's own material. Only borrow that vanilla material when
                // the mod actually redirects one of its textures; otherwise keep the mannequin fallback.
                if (isVanilla && !texturePaths.Any(p => HasModRedirect(ctx, p)))
                {
                    ctx.Materials.Add(new MaterialData());
                    ctx.MaterialIndex[cacheKey] = ctx.Materials.Count - 1;
                    return ctx.Materials.Count - 1;
                }
                if (diffusePath is null && diffuseCandidates.Count > 0) diffusePath = diffuseCandidates[0];
                if (idPath is not null) material.IdTexture = LoadTextureForPath(ctx, idPath);
                if (diffusePath is not null) material.DiffuseTexture = LoadTextureForPath(ctx, diffusePath);
                material.AlphaThreshold = alphaThreshold > 0f ? alphaThreshold : 1f;
                material.HasAlphaThreshold = alphaThreshold > 0f;
                material.UseBlueOpacity = alphaThreshold > 0f && shaderName.Contains("character", StringComparison.OrdinalIgnoreCase);
                material.UseDiffuseTexture = diffuseMode;
                material.CullBackfaces = cullBackfaces;
                if (normalPath is not null && material.UseBlueOpacity)
                    material.NormalTexture = LoadTextureForPath(ctx, normalPath);
                material.HasTransparency = (material.UseBlueOpacity && material.NormalTexture is not null)
                                           || (material.HasAlphaThreshold && (material.DiffuseTexture?.HasAlpha ?? false));
            }

            if (T.MtrlTable.GetValue(mtrl) is IEnumerable table)
            {
                var rows = new List<ColorRow>();
                var property = T.RowDiffuseColor;
                foreach (var rowObj in table)
                {
                    if (rowObj is null) continue;
                    var halfColor = property.GetValue(rowObj);
                    if (halfColor is null) continue;
                    rows.Add(new ColorRow(ToFloat(T.HalfRed.GetValue(halfColor)!), ToFloat(T.HalfGreen.GetValue(halfColor)!), ToFloat(T.HalfBlue.GetValue(halfColor)!)));
                }
                if (rows.Count > 0) material.Rows = rows;
            }
        }
        catch (Exception ex)
        {
            log?.Debug($"Could not parse preview material {localMaterial ?? materialName}: {ex.Message}");
        }

        ctx.Materials.Add(material);
        ctx.MaterialIndex[cacheKey] = ctx.Materials.Count - 1;
        return ctx.Materials.Count - 1;
    }

    private static bool HasModRedirect(RenderContext ctx, string gamePath)
    {
        var normalized = gamePath.Replace('\\', '/').TrimStart('/');
        var fileKey = "file:" + Path.GetFileName(normalized);
        return ctx.PreviewMap.ContainsKey(normalized) || ctx.AllMap.ContainsKey(normalized)
            || ctx.PreviewMap.ContainsKey(fileKey) || ctx.AllMap.ContainsKey(fileKey);
    }

    private static byte[]? TryLoadVanillaMaterialBytes(RenderContext ctx, string modelGamePath, string materialName)
    {
        try
        {
            var modelPath = modelGamePath.Replace('\\', '/').TrimStart('/');
            var modelIndex = modelPath.IndexOf("/model/", StringComparison.OrdinalIgnoreCase);
            if (modelIndex <= 0) return null;
            var baseDir = modelPath[..modelIndex];
            var fileName = Path.GetFileName(materialName);
            if (string.IsNullOrEmpty(fileName)) return null;
            var names = new List<string> { fileName };
            if (fileName.StartsWith("mt_c", StringComparison.OrdinalIgnoreCase) && fileName.Length > 8)
            {
                var race = fileName.Substring(4, 4);
                foreach (var alternative in new[] { "c0101", "c0201", "c0401" })
                    if (!alternative.Equals(race, StringComparison.OrdinalIgnoreCase))
                        names.Add(fileName[..4] + alternative + fileName[8..]);
            }
            foreach (var dir in new[] { baseDir + "/material/v0001/", baseDir + "/material/v01/", baseDir + "/material/" })
            foreach (var name in names)
            {
                var fullPath = dir + name;
                if (!ctx.GameData.FileExists(fullPath)) continue;
                var file = ctx.GameData.GetFile(fullPath);
                if (file?.Data is { Length: > 0 } data) return data;
            }
        }
        catch { }
        return null;
    }

    private static float ToFloat(object half) => half is Half h ? (float)h : half is float f ? f : Convert.ToSingle(half);

    private TexData? LoadTextureForPath(RenderContext ctx, string gamePath)
    {
        ctx.Token.ThrowIfCancellationRequested();
        var normalized = gamePath.Replace('\\', '/').TrimStart('/');
        RedirectFile? redirect = null;
        if (!ctx.PreviewMap.TryGetValue(normalized, out redirect) && !ctx.AllMap.TryGetValue(normalized, out redirect))
        {
            var fileKey = "file:" + Path.GetFileName(normalized);
            if (!ctx.PreviewMap.TryGetValue(fileKey, out redirect)) ctx.AllMap.TryGetValue(fileKey, out redirect);
        }
        if (redirect is null) return LoadGameTexture(ctx, normalized);
        var local = ModMeta.ResolveLocalFile(ctx.ModRoot, ctx.ModDirectory, redirect.RelativePath);
        if (local is null) return LoadGameTexture(ctx, normalized);
        if (ctx.TexCache.TryGetValue(local, out var cached)) return cached;

        TexData? result = null;
        try
        {
            var fileBytes = File.ReadAllBytes(local);
            var format = fileBytes.Length >= 8 ? BinaryPrimitives.ReadUInt32LittleEndian(fileBytes.AsSpan(4)) : 0u;
            // Lumina's B8G8R8A8 conversion can leave most of the buffer zero for 0x1450/0x1451 TEX files,
            // making normal-blue opacity 0 and hiding entire garments. Use our reliable raw/BC decoders first.
            if (format is 0x1450 or 0x1451 or 0x6230 or 0x6120)
            {
                result = DecodeTexBytes(fileBytes, local);
            }
            else
            {
                var tex = ctx.GameData.GetFileFromDisk<TexFile>(local, normalized);
                var buffer = tex.TextureBuffer;
                if (buffer is not null && buffer.Width > 0 && buffer.Height > 0)
                {
                    var w = buffer.Width; var h = buffer.Height;
                    var bytes = new byte[checked(w * h * 4)];
                    var method = GetConvertMethod(buffer.GetType());
                    method?.Invoke(buffer, new object[] { bytes, 0, 0, w, h, 1 });
                    result = TexData.Create(w, h, bytes);
                }
            }
        }
        catch (Exception ex)
        {
            log?.Debug($"Lumina texture decode failed for {local}: {ex.Message}");
        }
        if (result is null)
        {
            try { result = DecodeTexBytes(File.ReadAllBytes(local), local); }
            catch (Exception ex) { log?.Debug($"Fallback texture decode failed for {local}: {ex.Message}"); }
        }
        ctx.TexCache[local] = result;
        return result;
    }

    private TexData? LoadGameTexture(RenderContext ctx, string gamePath)
    {
        var normalized = gamePath.Replace('\\', '/').TrimStart('/');
        if (string.IsNullOrEmpty(normalized)) return null;
        var key = "game:" + normalized;
        if (ctx.TexCache.TryGetValue(key, out var cached)) return cached;
        TexData? result = null;
        try
        {
            if (ctx.GameData.FileExists(normalized))
            {
                var file = ctx.GameData.GetFile(normalized);
                if (file?.Data is { Length: > 0 } bytes) result = DecodeTexBytes(bytes, normalized);
            }
        }
        catch (Exception ex)
        {
            log?.Debug($"Game texture fallback failed for {normalized}: {ex.Message}");
        }
        ctx.TexCache[key] = result;
        return result;
    }

    private TexData? DecodeTexBytes(byte[] bytes, string label)
    {
        try
        {
            if (TryDecodeCompressedBaseMip(bytes, out var decoded, out var w, out var h))
                return TexData.Create(w, h, decoded);
        }
        catch (Exception ex)
        {
            log?.Debug($"Base-mip texture decode failed for {label}: {ex.Message}");
        }
        try
        {
            if (otterTex.Value is { } otter && otter.TryDecode(bytes, out var decoded, out var w, out var h))
                return TexData.Create(w, h, decoded);
        }
        catch (Exception ex)
        {
            log?.Debug($"OtterTex texture decode failed for {label}: {ex.Message}");
        }
        return null;
    }

    private static bool TryDecodeCompressedBaseMip(byte[] file, out byte[] bgra, out int width, out int height)
    {
        bgra = []; width = 0; height = 0;
        if (file.Length < 80) return false;
        var format = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(4));
        width = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(8));
        height = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(10));
        if (width <= 0 || height <= 0) return false;
        const int headerSize = 80;

        if (format is 0x6230 or 0x6120)
        {
            var blockSize = format == 0x6230 ? 16 : 8;
            var blocksX = (width + 3) / 4;
            var blocksY = (height + 3) / 4;
            var needed = (long)blocksX * blocksY * blockSize;
            if (headerSize + needed > file.Length) return false;
            var dst = new byte[width * height * 4];
            Span<byte> red = stackalloc byte[16];
            Span<byte> green = stackalloc byte[16];
            for (var by = 0; by < blocksY; by++)
            for (var bx = 0; bx < blocksX; bx++)
            {
                var offset = headerSize + (by * blocksX + bx) * blockSize;
                DecodeBc4Block(file.AsSpan(offset, 8), red);
                if (blockSize == 16) DecodeBc4Block(file.AsSpan(offset + 8, 8), green);
                else red.CopyTo(green);
                for (var py = 0; py < 4; py++)
                {
                    var y = by * 4 + py;
                    if (y >= height) break;
                    for (var px = 0; px < 4; px++)
                    {
                        var x = bx * 4 + px;
                        if (x >= width) break;
                        var i = (y * width + x) * 4;
                        var p = py * 4 + px;
                        dst[i] = format == 0x6230 ? (byte)0 : red[p];
                        dst[i + 1] = green[p];
                        dst[i + 2] = red[p];
                        dst[i + 3] = 255;
                    }
                }
            }
            bgra = dst;
            return true;
        }

        if (format is 0x1450 or 0x1451)
        {
            var needed = (long)width * height * 4;
            if (headerSize + needed > file.Length) return false;
            var dst = new byte[needed];
            Array.Copy(file, headerSize, dst, 0, needed);
            if (format == 0x1451)
                for (var i = 3; i < dst.Length; i += 4) dst[i] = 255;
            bgra = dst;
            return true;
        }

        return false;
    }

    private static void DecodeBc4Block(ReadOnlySpan<byte> block, Span<byte> values)
    {
        int e0 = block[0], e1 = block[1];
        Span<int> palette = stackalloc int[8];
        if (e0 > e1)
        {
            palette[0] = e0; palette[1] = e1;
            palette[2] = (6 * e0 + 1 * e1) / 7;
            palette[3] = (5 * e0 + 2 * e1) / 7;
            palette[4] = (4 * e0 + 3 * e1) / 7;
            palette[5] = (3 * e0 + 4 * e1) / 7;
            palette[6] = (2 * e0 + 5 * e1) / 7;
            palette[7] = (1 * e0 + 6 * e1) / 7;
        }
        else
        {
            palette[0] = e0; palette[1] = e1;
            palette[2] = (4 * e0 + e1) / 5;
            palette[3] = (3 * e0 + 2 * e1) / 5;
            palette[4] = (2 * e0 + 3 * e1) / 5;
            palette[5] = (e0 + 4 * e1) / 5;
            palette[6] = 0;
            palette[7] = 255;
        }
        ulong bits = 0;
        for (var i = 0; i < 6; i++) bits |= (ulong)block[2 + i] << (8 * i);
        for (var i = 0; i < 16; i++) values[i] = (byte)palette[(int)((bits >> (3 * i)) & 7UL)];
    }

    private MethodInfo? GetConvertMethod(Type type)
    {
        lock (convertMethods)
        {
            if (convertMethods.TryGetValue(type, out var cached)) return cached;
            var method = type.GetMethod("ConvertToB8G8R8A8", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            convertMethods[type] = method;
            return method;
        }
    }

    private static Vector3 ReadVec3(byte[] data, int offset, byte type, bool required)
    {
        try
        {
            switch (type)
            {
                case 2: // Single3
                    if (offset < 0 || offset + 12 > data.Length) return Vector3.Zero;
                    return new Vector3(BitConverter.ToSingle(data, offset), BitConverter.ToSingle(data, offset + 4), BitConverter.ToSingle(data, offset + 8));
                case 3: // Single4
                    if (offset < 0 || offset + 16 > data.Length) return Vector3.Zero;
                    return new Vector3(BitConverter.ToSingle(data, offset), BitConverter.ToSingle(data, offset + 4), BitConverter.ToSingle(data, offset + 8));
                case 14: // Half4
                    if (offset < 0 || offset + 8 > data.Length) return Vector3.Zero;
                    return new Vector3((float)BitConverter.ToHalf(data, offset), (float)BitConverter.ToHalf(data, offset + 2), (float)BitConverter.ToHalf(data, offset + 4));
                case 8: // NByte4
                    if (offset < 0 || offset + 4 > data.Length) return Vector3.Zero;
                    return new Vector3((sbyte)data[offset] / 127f, (sbyte)data[offset + 1] / 127f, (sbyte)data[offset + 2] / 127f);
                case 10: // NShort4
                    if (offset < 0 || offset + 8 > data.Length) return Vector3.Zero;
                    return new Vector3(BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(offset)) / 32767f, BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(offset + 2)) / 32767f, BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(offset + 4)) / 32767f);
                default:
                    if (required && offset >= 0 && offset + 12 <= data.Length)
                        return new Vector3(BitConverter.ToSingle(data, offset), BitConverter.ToSingle(data, offset + 4), BitConverter.ToSingle(data, offset + 8));
                    return Vector3.Zero;
            }
        }
        catch { return Vector3.Zero; }
    }

    private static Vector2 ReadVec2(byte[] data, int offset, byte type)
    {
        try
        {
            switch (type)
            {
                case 1: // Single2
                    if (offset < 0 || offset + 8 > data.Length) return Vector2.Zero;
                    return new Vector2(BitConverter.ToSingle(data, offset), BitConverter.ToSingle(data, offset + 4));
                case 3: // Single4 (first UV set)
                case 2: // Single3 fallback
                    if (offset < 0 || offset + 8 > data.Length) return Vector2.Zero;
                    return new Vector2(BitConverter.ToSingle(data, offset), BitConverter.ToSingle(data, offset + 4));
                case 13: // Half2
                case 14: // Half4
                    if (offset < 0 || offset + 4 > data.Length) return Vector2.Zero;
                    return new Vector2((float)BitConverter.ToHalf(data, offset), (float)BitConverter.ToHalf(data, offset + 2));
                case 16: // UShort2
                case 17: // UShort4
                    if (offset < 0 || offset + 4 > data.Length) return Vector2.Zero;
                    return new Vector2(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset)) / 65535f, BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset + 2)) / 65535f);
                case 9: // NShort2
                    if (offset < 0 || offset + 4 > data.Length) return Vector2.Zero;
                    return new Vector2(BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(offset)) / 32767f, BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(offset + 2)) / 32767f);
                default:
                    if (offset >= 0 && offset + 8 <= data.Length)
                        return new Vector2(BitConverter.ToSingle(data, offset), BitConverter.ToSingle(data, offset + 4));
                    return Vector2.Zero;
            }
        }
        catch { return Vector2.Zero; }
    }

    private static byte[] Rasterize(List<Vertex> verts, List<Tri> tris, List<MaterialData> materials, CancellationToken token)
    {
        const int W = CanvasSize, H = CanvasSize, Panel = CanvasSize / 2;
        var pixels = new byte[W * H * 4];
        for (var view = 0; view < 4; view++)
        {
            var ox = (view % 2) * Panel; var oy = (view / 2) * Panel;
            for (var y = 0; y < Panel; y++)
            {
                var gray = (byte)(218 - 48 * (float)y / Panel);
                for (var x = 0; x < Panel; x++)
                {
                    var o = ((oy + y) * W + ox + x) * 4;
                    pixels[o] = gray; pixels[o + 1] = gray; pixels[o + 2] = gray; pixels[o + 3] = 255;
                }
            }
        }
        for (var y = 0; y < H; y++)
        {
            var gray = (byte)(218 - 48 * (float)(y % Panel) / Panel - 28);
            var o = (y * W + Panel) * 4;
            pixels[o] = gray; pixels[o + 1] = gray; pixels[o + 2] = gray; pixels[o + 3] = 255;
        }
        for (var x = 0; x < W; x++)
        {
            var gray = (byte)(218 - 48 * 0.5f - 28);
            var o = (Panel * W + x) * 4;
            pixels[o] = gray; pixels[o + 1] = gray; pixels[o + 2] = gray; pixels[o + 3] = 255;
        }

        float minY = float.MaxValue, maxY = float.MinValue;
        foreach (var v in verts)
        {
            minY = MathF.Min(minY, v.P.Y); maxY = MathF.Max(maxY, v.P.Y);
        }
        var rangeY = MathF.Max(maxY - minY, 0.01f);
        var yaws = new[] { 0f, MathF.PI * 0.5f, MathF.PI, MathF.PI * 1.5f };
        var minXs = new float[4]; var maxXs = new float[4];
        var maxSpanX = 0.01f;
        for (var view = 0; view < 4; view++)
        {
            var cos = MathF.Cos(yaws[view]); var sin = MathF.Sin(yaws[view]);
            var minX = float.MaxValue; var maxX = float.MinValue;
            foreach (var v in verts)
            {
                var rx = v.P.X * cos - v.P.Z * sin;
                minX = MathF.Min(minX, rx); maxX = MathF.Max(maxX, rx);
            }
            minXs[view] = minX; maxXs[view] = maxX;
            maxSpanX = MathF.Max(maxSpanX, maxX - minX);
        }
        var margin = 0.07f * Panel;
        var scale = MathF.Min((Panel - 2 * margin) / maxSpanX, (Panel - 2 * margin) / rangeY);
        var cy = (minY + maxY) * 0.5f;
        var anyTransparency = materials.Any(m => m.HasTransparency);
        var light = Vector3.Normalize(new Vector3(-0.35f, 0.65f, 0.75f));
        var halfVector = Vector3.Normalize(light + Vector3.UnitZ);

        void RasterView(Vector3[] proj, Vector3[] normals, float[] zBuffer, int ox, int oy, bool transparent)
        {
            var processed = 0;
            foreach (var tri in tris)
            {
                if ((++processed & 0xFFF) == 0) token.ThrowIfCancellationRequested();
                var mat = tri.Mat >= 0 && tri.Mat < materials.Count ? materials[tri.Mat] : null;
                if (mat is null || (transparent && !mat.HasTransparency)) continue;
                var a = proj[tri.A]; var b = proj[tri.B]; var c = proj[tri.C];
                var minPX = Math.Max(0, (int)MathF.Floor(MathF.Min(a.X, MathF.Min(b.X, c.X))));
                var maxPX = Math.Min(Panel - 1, (int)MathF.Ceiling(MathF.Max(a.X, MathF.Max(b.X, c.X))));
                var minPY = Math.Max(0, (int)MathF.Floor(MathF.Min(a.Y, MathF.Min(b.Y, c.Y))));
                var maxPY = Math.Min(Panel - 1, (int)MathF.Ceiling(MathF.Max(a.Y, MathF.Max(b.Y, c.Y))));
                if (minPX > maxPX || minPY > maxPY) continue;
                var area = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
                if (MathF.Abs(area) < 1e-6f) continue;
                // FFXIV gear is single-sided by default; in this y-down projection front-facing triangles have negative area.
                if (mat.CullBackfaces && area > 0f) continue;
                var invArea = 1f / area;
                var v0 = verts[tri.A]; var v1 = verts[tri.B]; var v2 = verts[tri.C];
                for (var y = minPY; y <= maxPY; y++)
                for (var x = minPX; x <= maxPX; x++)
                {
                    var px = x + 0.5f; var py = y + 0.5f;
                    var w0 = ((b.X - px) * (c.Y - py) - (b.Y - py) * (c.X - px)) * invArea;
                    var w1 = ((c.X - px) * (a.Y - py) - (c.Y - py) * (a.X - px)) * invArea;
                    var w2 = 1f - w0 - w1;
                    if (w0 < 0 || w1 < 0 || w2 < 0) continue;
                    var z = w0 * a.Z + w1 * b.Z + w2 * c.Z;
                    var pi = y * Panel + x;
                    if (z <= zBuffer[pi]) continue;
                    var u = w0 * v0.UV.X + w1 * v1.UV.X + w2 * v2.UV.X;
                    var vc = w0 * v0.UV.Y + w1 * v1.UV.Y + w2 * v2.UV.Y;
                    var n = normals[tri.A] * w0 + normals[tri.B] * w1 + normals[tri.C] * w2;
                    if (n.LengthSquared() < 1e-8f) n = Vector3.UnitZ; else n = Vector3.Normalize(n);
                    if (n.Z < 0f) n = -n;
                    var rgb = mat.Sample(u, vc, out var opacity);
                    if (!transparent)
                    {
                        if (anyTransparency && opacity < 0.99f) continue;
                        var shade = MathF.Min(1.22f, 0.44f + 0.68f * MathF.Max(0, Vector3.Dot(n, light)) + 0.10f * (1f - MathF.Abs(n.Z)));
                        rgb *= shade;
                        var specular = MathF.Pow(MathF.Max(0f, Vector3.Dot(n, halfVector)), 26f) * 0.30f;
                        rgb += new Vector3(specular, specular, specular);
                        var o = ((oy + y) * W + ox + x) * 4;
                        pixels[o] = (byte)Math.Clamp(rgb.Z * 255f, 0f, 255f);
                        pixels[o + 1] = (byte)Math.Clamp(rgb.Y * 255f, 0f, 255f);
                        pixels[o + 2] = (byte)Math.Clamp(rgb.X * 255f, 0f, 255f);
                        pixels[o + 3] = 255;
                        zBuffer[pi] = z;
                    }
                    else
                    {
                        if (opacity < 0.01f || opacity >= 0.99f) continue;
                        var shade = MathF.Min(1.22f, 0.44f + 0.68f * MathF.Max(0, Vector3.Dot(n, light)) + 0.10f * (1f - MathF.Abs(n.Z)));
                        rgb *= shade;
                        var specular = MathF.Pow(MathF.Max(0f, Vector3.Dot(n, halfVector)), 26f) * 0.30f;
                        rgb += new Vector3(specular, specular, specular);
                        var o = ((oy + y) * W + ox + x) * 4;
                        var srcB = Math.Clamp(rgb.Z * 255f, 0f, 255f);
                        var srcG = Math.Clamp(rgb.Y * 255f, 0f, 255f);
                        var srcR = Math.Clamp(rgb.X * 255f, 0f, 255f);
                        var inv = 1f - opacity;
                        pixels[o] = (byte)(srcB * opacity + pixels[o] * inv);
                        pixels[o + 1] = (byte)(srcG * opacity + pixels[o + 1] * inv);
                        pixels[o + 2] = (byte)(srcR * opacity + pixels[o + 2] * inv);
                        pixels[o + 3] = 255;
                    }
                }
            }
        }

        for (var view = 0; view < 4; view++)
        {
            token.ThrowIfCancellationRequested();
            var cos = MathF.Cos(yaws[view]); var sin = MathF.Sin(yaws[view]);
            var cx = (minXs[view] + maxXs[view]) * 0.5f;
            var proj = new Vector3[verts.Count]; var normals = new Vector3[verts.Count];
            for (var i = 0; i < verts.Count; i++)
            {
                var p = verts[i].P;
                var rx = p.X * cos - p.Z * sin; var rz = p.X * sin + p.Z * cos;
                proj[i] = new Vector3(Panel * 0.5f + (rx - cx) * scale, Panel * 0.5f - (p.Y - cy) * scale, rz);
                var n = verts[i].N;
                var rn = new Vector3(n.X * cos - n.Z * sin, n.Y, n.X * sin + n.Z * cos);
                normals[i] = rn.LengthSquared() < 1e-8f ? Vector3.UnitZ : Vector3.Normalize(rn);
            }
            var ox = (view % 2) * Panel; var oy = (view / 2) * Panel;
            var zBuffer = new float[Panel * Panel];
            Array.Fill(zBuffer, float.NegativeInfinity);
            RasterView(proj, normals, zBuffer, ox, oy, false);
            if (anyTransparency) RasterView(proj, normals, zBuffer, ox, oy, true);
        }
        return pixels;
    }

    private sealed class OtterTexHelper
    {
        private readonly MethodInfo loadDds;
        private readonly MethodInfo decompress;
        private readonly MethodInfo getImage;
        private readonly MethodInfo dispose;
        private readonly PropertyInfo imageWidth;
        private readonly PropertyInfo imageHeight;
        private readonly PropertyInfo imageRowPitch;
        private readonly PropertyInfo imagePixels;
        private readonly object parseNone;
        private readonly object dxgiRgba;

        private OtterTexHelper(MethodInfo loadDds, MethodInfo decompress, MethodInfo getImage,
            MethodInfo dispose, PropertyInfo imageWidth, PropertyInfo imageHeight, PropertyInfo imageRowPitch, PropertyInfo imagePixels,
            object parseNone, object dxgiRgba)
        {
            this.loadDds = loadDds; this.decompress = decompress;
            this.getImage = getImage; this.dispose = dispose; this.imageWidth = imageWidth; this.imageHeight = imageHeight;
            this.imageRowPitch = imageRowPitch; this.imagePixels = imagePixels; this.parseNone = parseNone; this.dxgiRgba = dxgiRgba;
        }

        public static OtterTexHelper? TryCreate()
        {
            try
            {
                var assembly = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "OtterTex");
                string? directory = string.IsNullOrEmpty(assembly?.Location) ? null : Path.GetDirectoryName(assembly.Location);
                if (assembly is null)
                {
                    try { assembly = Assembly.Load("OtterTex"); directory = string.IsNullOrEmpty(assembly.Location) ? null : Path.GetDirectoryName(assembly.Location); } catch { }
                }
                if (assembly is null)
                {
                    var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                    foreach (var launcher in new[] { "XIVLauncherCN", "XIVLauncher" })
                    {
                        var root = Path.Combine(appData, launcher, "installedPlugins", "Penumbra");
                        if (!Directory.Exists(root)) continue;
                        var dll = Directory.EnumerateFiles(root, "OtterTex.dll", SearchOption.AllDirectories)
                            .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
                        if (dll is null) continue;
                        directory = Path.GetDirectoryName(dll);
                        assembly = Assembly.LoadFrom(dll);
                        break;
                    }
                }
                if (assembly is null) return null;
                if (directory is not null)
                {
                    var native = Path.Combine(directory, "DirectXTexC.dll");
                    if (File.Exists(native)) NativeLibrary.TryLoad(native, out _);
                    try { assembly.GetType("OtterTex.NativeDll")?.GetMethod("Initialize", new[] { typeof(string) })?.Invoke(null, new object[] { directory }); } catch { }
                }
                var scratch = assembly.GetType("OtterTex.ScratchImage");
                var dxgi = assembly.GetType("OtterTex.DXGIFormat");
                var parse = assembly.GetType("OtterTex.DDSParseFlags");
                if (scratch is null || dxgi is null || parse is null) return null;
                var load = scratch.GetMethod("LoadDDS", new[] { typeof(string), parse });
                var dec = scratch.GetMethod("Decompress", new[] { dxgi });
                var get = scratch.GetMethod("GetImage", new[] { typeof(int), typeof(int), typeof(int) });
                var disp = scratch.GetMethod("Dispose", Type.EmptyTypes);
                if (load is null || dec is null || get is null || disp is null) return null;
                var imageType = get.ReturnType;
                var width = imageType.GetProperty("Width");
                var height = imageType.GetProperty("Height");
                var pitch = imageType.GetProperty("RowPitch");
                var pixels = imageType.GetProperty("Pixels");
                if (width is null || height is null || pitch is null || pixels is null) return null;
                return new OtterTexHelper(load, dec, get, disp, width, height, pitch, pixels,
                    Enum.ToObject(parse, 0), Enum.ToObject(dxgi, 28)); // R8G8B8A8UNorm
            }
            catch
            {
                return null;
            }
        }

        public bool TryDecode(byte[] tex, out byte[] bgra, out int width, out int height)
        {
            bgra = []; width = 0; height = 0;
            if (tex.Length < 80) return false;
            var format = BinaryPrimitives.ReadUInt32LittleEndian(tex.AsSpan(4));
            width = BinaryPrimitives.ReadUInt16LittleEndian(tex.AsSpan(8));
            height = BinaryPrimitives.ReadUInt16LittleEndian(tex.AsSpan(10));
            if (width <= 0 || height <= 0) return false;
            var (dxgi, blockBytes) = format switch
            {
                0x3420 => (71, 8),   // BC1
                0x3430 => (74, 16),  // BC2
                0x3431 => (77, 16),  // BC3
                0x6120 => (80, 8),   // BC4
                0x6230 => (83, 16),  // BC5
                0x6330 => (95, 16),  // BC6H
                0x6432 => (98, 16),  // BC7
                0x1450 => (87, 4),   // B8G8R8A8
                _ => (0, 0),
            };
            if (dxgi == 0 || blockBytes == 0) return false;
            var dataSize = blockBytes == 4
                ? width * height * 4
                : ((width + 3) / 4) * ((height + 3) / 4) * blockBytes;
            if (80L + dataSize > tex.Length) return false;

            var tmp = Path.Combine(Path.GetTempPath(), "pmp_tex_" + Guid.NewGuid().ToString("N") + ".dds");
            try
            {
                using (var ms = new MemoryStream(148 + dataSize))
                using (var bw = new BinaryWriter(ms))
                {
                    bw.Write(0x20534444u); // DDS magic
                    bw.Write(124u); // header size
                    bw.Write(0x00081007u); // caps | height | width | pixel format | mip count
                    bw.Write((uint)height);
                    bw.Write((uint)width);
                    bw.Write((uint)dataSize);
                    bw.Write(1u); // depth
                    bw.Write(1u); // mip count
                    for (var i = 0; i < 11; i++) bw.Write(0u);
                    bw.Write(32u); // pixel format size
                    bw.Write(4u); // DDPF_FOURCC
                    bw.Write(0x30315844u); // DX10
                    for (var i = 0; i < 5; i++) bw.Write(0u);
                    bw.Write(0x1000u); // DDSCAPS_TEXTURE
                    bw.Write(0u); bw.Write(0u); bw.Write(0u); bw.Write(0u);
                    bw.Write(dxgi);
                    bw.Write(3u); // TEXTURE2D
                    bw.Write(0u);
                    bw.Write(1u); // array size
                    bw.Write(0u);
                    bw.Write(tex, 80, dataSize);
                    bw.Flush();
                    File.WriteAllBytes(tmp, ms.ToArray());
                }

                object? scratch = null;
                object? rgbaScratch = null;
                try
                {
                    scratch = loadDds.Invoke(null, new[] { tmp, parseNone });
                    if (scratch is null) return false;
                    rgbaScratch = decompress.Invoke(scratch, new[] { dxgiRgba });
                    if (rgbaScratch is null) return false;
                    var image = getImage.Invoke(rgbaScratch, new object[] { 0, 0, 0 });
                    if (image is null) return false;
                    var w = (int)imageWidth.GetValue(image)!;
                    var h = (int)imageHeight.GetValue(image)!;
                    var pitch = (int)imageRowPitch.GetValue(image)!;
                    var pointer = (IntPtr)imagePixels.GetValue(image)!;
                    if (w <= 0 || h <= 0 || pitch < w * 4) return false;
                    var raw = new byte[pitch * h];
                    Marshal.Copy(pointer, raw, 0, raw.Length);
                    var dst = new byte[w * h * 4];
                    for (var y = 0; y < h; y++)
                    {
                        var srcRow = y * pitch;
                        var dstRow = y * w * 4;
                        for (var x = 0; x < w; x++)
                        {
                            var s = srcRow + x * 4;
                            var d = dstRow + x * 4;
                            dst[d] = raw[s + 2];
                            dst[d + 1] = raw[s + 1];
                            dst[d + 2] = raw[s];
                            dst[d + 3] = raw[s + 3];
                        }
                    }
                    width = w; height = h; bgra = dst;
                    return true;
                }
                finally
                {
                    try { if (rgbaScratch is not null) dispose.Invoke(rgbaScratch, null); } catch { }
                    try { if (scratch is not null) dispose.Invoke(scratch, null); } catch { }
                }
            }
            catch
            {
                return false;
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }
    }

    private static PenumbraTypes? LoadTypes()
    {
        try
        {
            var assembly = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Penumbra.GameData");
            if (assembly is null)
            {
                try { assembly = Assembly.Load("Penumbra.GameData"); } catch { }
            }
            if (assembly is null)
            {
                var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                foreach (var launcher in new[] { "XIVLauncherCN", "XIVLauncher" })
                {
                    var root = Path.Combine(appData, launcher, "installedPlugins", "Penumbra");
                    if (!Directory.Exists(root)) continue;
                    var dll = Directory.EnumerateFiles(root, "Penumbra.GameData.dll", SearchOption.AllDirectories)
                        .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
                    if (dll is not null) { assembly = Assembly.LoadFrom(dll); break; }
                }
            }
            if (assembly is null) return null;
            var mdl = assembly.GetType("Penumbra.GameData.Files.MdlFile");
            var mtrl = assembly.GetType("Penumbra.GameData.Files.MtrlFile");
            var row = assembly.GetType("Penumbra.GameData.Files.MaterialStructs.ColorTableRow");
            if (mdl is null || mtrl is null || row is null) return null;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var diffuseProp = row.GetProperty("DiffuseColor", flags)!;
            var halfColor = diffuseProp.PropertyType;
            var lodType = mdl.GetField("Lods", flags)!.FieldType.GetElementType()!;
            var meshType = mdl.GetField("Meshes", flags)!.FieldType.GetElementType()!;
            var subMeshType = mdl.GetField("SubMeshes", flags)!.FieldType.GetElementType()!;
            var declType = mdl.GetField("VertexDeclarations", flags)!.FieldType.GetElementType()!;
            var elementType = declType.GetField("VertexElements", flags)!.FieldType.GetElementType()!;
            var textureType = mtrl.GetField("Textures", flags)!.FieldType.GetElementType()!;
            var shaderPackageType = mtrl.GetField("ShaderPackage", flags)!.FieldType;
            var constantsField = shaderPackageType.GetField("Constants", flags)!;
            var constantType = constantsField.FieldType.GetElementType()!;
            var shaderKeysField = shaderPackageType.GetField("ShaderKeys", flags)!;
            var shaderKeyType = shaderKeysField.FieldType.GetElementType()!;
            return new PenumbraTypes
            {
                MdlType = mdl, MtrlType = mtrl,
                MdlValid = mdl.GetProperty("Valid", flags)!, MdlRemainingData = mdl.GetField("RemainingData", flags)!,
                MdlVertexOffset = mdl.GetField("VertexOffset", flags)!, MdlIndexOffset = mdl.GetField("IndexOffset", flags)!,
                MdlIndexBufferSize = mdl.GetField("IndexBufferSize", flags)!,
                MdlLods = mdl.GetField("Lods", flags)!, MdlMeshes = mdl.GetField("Meshes", flags)!,
                MdlSubMeshes = mdl.GetField("SubMeshes", flags)!,
                MdlAttributes = mdl.GetField("Attributes", flags)!,
                MdlVertexDeclarations = mdl.GetField("VertexDeclarations", flags)!, MdlMaterials = mdl.GetField("Materials", flags)!,
                LodMeshIndex = lodType.GetField("MeshIndex", flags)!, LodMeshCount = lodType.GetField("MeshCount", flags)!,
                MeshVertexCount = meshType.GetField("VertexCount", flags)!, MeshIndexCount = meshType.GetField("IndexCount", flags)!,
                MeshMaterialIndex = meshType.GetField("MaterialIndex", flags)!, MeshStartIndex = meshType.GetField("StartIndex", flags)!,
                MeshSubMeshIndex = meshType.GetField("SubMeshIndex", flags)!, MeshSubMeshCount = meshType.GetField("SubMeshCount", flags)!,
                SubMeshIndexOffset = subMeshType.GetField("IndexOffset", flags)!, SubMeshIndexCount = subMeshType.GetField("IndexCount", flags)!,
                SubMeshAttributeIndexMask = subMeshType.GetField("AttributeIndexMask", flags)!,
                MeshVbo1 = meshType.GetProperty("VertexBufferOffset1", flags)!, MeshVbo2 = meshType.GetProperty("VertexBufferOffset2", flags)!, MeshVbo3 = meshType.GetProperty("VertexBufferOffset3", flags)!,
                MeshVbs1 = meshType.GetProperty("VertexBufferStride1", flags)!, MeshVbs2 = meshType.GetProperty("VertexBufferStride2", flags)!, MeshVbs3 = meshType.GetProperty("VertexBufferStride3", flags)!,
                DeclarationElements = declType.GetField("VertexElements", flags)!,
                ElementStream = elementType.GetField("Stream", flags)!, ElementOffset = elementType.GetField("Offset", flags)!,
                ElementType = elementType.GetField("Type", flags)!, ElementUsage = elementType.GetField("Usage", flags)!, ElementUsageIndex = elementType.GetField("UsageIndex", flags)!,
                MtrlTextures = mtrl.GetField("Textures", flags)!, MtrlTexturePath = textureType.GetField("Path", flags)!,
                MtrlTable = mtrl.GetField("Table", flags)!,
                MtrlShaderPackage = mtrl.GetField("ShaderPackage", flags)!, ShaderPackageName = shaderPackageType.GetField("Name", flags)!,
                ShaderPackageFlags = shaderPackageType.GetField("Flags", flags)!,
                ShaderConstants = constantsField,
                ShaderConstantId = constantType.GetField("Id", flags)!, ShaderConstantOffset = constantType.GetField("ByteOffset", flags)!,
                ShaderConstantSize = constantType.GetField("ByteSize", flags)!,
                ShaderValues = shaderPackageType.GetField("ShaderValues", flags)!,
                ShaderKeys = shaderKeysField,
                ShaderKeyId = shaderKeyType.GetField("Key", flags)!, ShaderKeyValue = shaderKeyType.GetField("Value", flags)!,
                RowDiffuseColor = diffuseProp,
                HalfRed = halfColor.GetField("Red", flags)!, HalfGreen = halfColor.GetField("Green", flags)!, HalfBlue = halfColor.GetField("Blue", flags)!,
            };
        }
        catch
        {
            return null;
        }
    }
}
