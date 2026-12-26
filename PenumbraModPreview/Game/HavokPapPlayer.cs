using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using PenumbraModPreview.Core.Animation;
using FFXIVClientStructs.Havok.Animation;
using FFXIVClientStructs.Havok.Animation.Animation;
using FFXIVClientStructs.Havok.Animation.Playback;
using FFXIVClientStructs.Havok.Animation.Playback.Control;
using FFXIVClientStructs.Havok.Animation.Rig;
using FFXIVClientStructs.Havok.Common.Base.Math.QsTransform;
using FFXIVClientStructs.Havok.Common.Serialize.Resource;
using FFXIVClientStructs.Havok.Common.Serialize.Util;

namespace PenumbraModPreview.Game;

/// <summary>
/// Loads the Havok animation payload embedded in a PAP file through the client's own Havok runtime, samples
/// it at 30 fps with hkaAnimatedSkeleton, then throws the native objects away. Only compact 2D poses are kept.
/// Mirrors the loading/sampling setup used by animation tools, without depending on their assemblies.
/// </summary>
public static unsafe class HavokPapPlayer
{
    public const float SampleFps = 30f;

    public static StickFigureClip? TryBuildClip(PapFile pap, int maxFrames,
        LiveSkeletonSnapshot? liveSkeleton, out string? error)
    {
        error = null;
        byte[] havokBytes = pap.HavokData.ToArray();
        if (havokBytes.Length == 0)
        {
            error = "PAP 中没有 Havok 动画数据";
            return null;
        }

        byte* buffer = null;
        hkResource* resource = null;
        hkaAnimationContainer* animationContainer = null;
        hkaAnimatedSkeleton* animated = null;
        hkaAnimationControl* control = null;
        hkQsTransformf* transforms = null;
        float* floats = null;

        try
        {
            buffer = (byte*)NativeMemory.Alloc((nuint)havokBytes.Length);
            Marshal.Copy(havokBytes, 0, (nint)buffer, havokBytes.Length);

            var builtin = hkBuiltinTypeRegistry.Instance();
            if (builtin == null)
            {
                error = "游戏 Havok 类型注册表不可用";
                return null;
            }

            var options = new hkSerializeUtil.LoadOptions
            {
                ClassNameRegistry = builtin->GetClassNameRegistry(),
                TypeInfoRegistry = builtin->GetTypeInfoRegistry(),
            };

            resource = hkSerializeUtil.LoadFromBuffer(buffer, havokBytes.Length, null, &options);
            if (resource == null)
                resource = TryLoadFromTempFile(havokBytes, &options);
            if (resource == null)
            {
                error = "游戏 Havok 无法读取该 PAP 动画数据";
                return null;
            }

            var root = (hkRootLevelContainer*)resource->GetContentsPointer("hkRootLevelContainer", options.TypeInfoRegistry);
            if (root == null)
            {
                error = "Havok 数据中没有 hkRootLevelContainer";
                return null;
            }

            animationContainer = (hkaAnimationContainer*)root->findObjectByName("hkaAnimationContainer", null);
            if (animationContainer == null || animationContainer->Bindings.Length == 0)
            {
                error = "Havok 数据中没有可用的骨架或动画绑定";
                return null;
            }

            var entry = ChooseEntry(pap, animationContainer->Bindings.Length);

            var binding = animationContainer->Bindings[entry.HavokIndex].ptr;
            if (binding == null || binding->Animation.ptr == null)
            {
                error = "Havok 绑定为空";
                return null;
            }

            var indexByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            hkaSkeleton* skeleton = liveSkeleton?.Skeleton;
            if (skeleton != null)
            {
                var liveBoneCount = skeleton->Bones.Length;
                foreach (var (mappedName, index) in liveSkeleton!.Indices)
                    if (index >= 0 && index < liveBoneCount) indexByName[mappedName] = index;
            }
            else if (animationContainer->Skeletons.Length > 0)
            {
                // Offline/PAP-stripped skeletons may still carry names; use them when the live player skeleton is unavailable.
                skeleton = animationContainer->Skeletons[0].ptr;
                if (skeleton != null)
                {
                    for (var i = 0; i < skeleton->Bones.Length; i++)
                    {
                        var bone = skeleton->Bones[i];
                        if (bone.Name.StringAndFlag == null) continue;
                        if (bone.Name.String is not { Length: > 0 } boneName) continue;
                        indexByName.TryAdd(boneName, i);
                    }
                }
            }

            if (skeleton == null)
            {
                error = "没有可用于采样的人形骨架";
                return null;
            }

            var boneCount = skeleton->Bones.Length;
            if (boneCount <= 0 || boneCount > 8192)
            {
                error = $"骨架骨骼数量异常：{boneCount}";
                return null;
            }
            if (!StickFigureSkeleton.BoneAliases.Values.SelectMany(a => a).Any(indexByName.ContainsKey))
            {
                error = "PAP 骨架缺少骨骼名；请在已登录并显示角色的游戏中使用预览";
                return null;
            }

            var duration = binding->Animation.ptr->Duration;
            if (!float.IsFinite(duration) || duration <= 0.001f) duration = 1f;
            var frameCount = Math.Clamp((int)MathF.Ceiling(duration * SampleFps), 2, Math.Clamp(maxFrames, 2, 600));
            var loopDuration = MathF.Min(duration, frameCount / SampleFps);

            transforms = (hkQsTransformf*)NativeMemory.AllocZeroed((nuint)boneCount, (nuint)sizeof(hkQsTransformf));
            var floatSlotCount = Math.Max(1, skeleton->FloatSlots.Length);
            floats = (float*)NativeMemory.AllocZeroed((nuint)floatSlotCount, sizeof(float));

            animated = (hkaAnimatedSkeleton*)NativeMemory.AllocZeroed((nuint)sizeof(hkaAnimatedSkeleton));
            animated->Ctor1(skeleton);
            control = (hkaAnimationControl*)NativeMemory.AllocZeroed((nuint)sizeof(hkaAnimationControl));
            control->Ctor1(binding);
            control->Weight = 1f;
            animated->addAnimationControl(control);

            // sampleAndCombineAnimations fills parent-local bone transforms. Accumulate them down the
            // skeleton hierarchy first; otherwise each joint would be plotted at its tiny local offset
            // instead of a full-body pose.
            var parentIndices = new int[boneCount];
            for (var i = 0; i < boneCount; i++) parentIndices[i] = skeleton->ParentIndices[i];
            var boneOrder = new List<int>(boneCount);
            var visitState = new byte[boneCount];
            void Visit(int index)
            {
                if (visitState[index] != 0) return;
                visitState[index] = 1;
                var parent = parentIndices[index];
                if (parent >= 0 && parent < boneCount && visitState[parent] == 0) Visit(parent);
                boneOrder.Add(index);
                visitState[index] = 2;
            }
            for (var i = 0; i < boneCount; i++) Visit(i);
            var worldPositions = new Vector3[boneCount];
            var worldRotations = new Quaternion[boneCount];
            var worldScales = new Vector3[boneCount];

            var rawFrames = new List<IReadOnlyDictionary<string, Vector3>>(frameCount);
            for (var frame = 0; frame < frameCount; frame++)
            {
                control->LocalTime = frame / SampleFps % loopDuration;
                animated->sampleAndCombineAnimations(transforms, floats);

                foreach (var index in boneOrder)
                {
                    ref var tr = ref transforms[index];
                    var localPos = new Vector3(tr.Translation.X, tr.Translation.Y, tr.Translation.Z);
                    var localRot = new Quaternion(tr.Rotation.X, tr.Rotation.Y, tr.Rotation.Z, tr.Rotation.W);
                    if (localRot.LengthSquared() < 1e-8f) localRot = Quaternion.Identity; else localRot = Quaternion.Normalize(localRot);
                    var localScale = new Vector3(tr.Scale.X, tr.Scale.Y, tr.Scale.Z);
                    if (localScale.LengthSquared() < 1e-8f) localScale = Vector3.One;

                    var parent = parentIndices[index];
                    if (parent < 0 || parent >= boneCount)
                    {
                        worldPositions[index] = localPos;
                        worldRotations[index] = localRot;
                        worldScales[index] = localScale;
                    }
                    else
                    {
                        var parentRot = worldRotations[parent];
                        var parentScale = worldScales[parent];
                        worldPositions[index] = worldPositions[parent] + Vector3.Transform(localPos * parentScale, parentRot);
                        var combined = parentRot * localRot;
                        worldRotations[index] = combined.LengthSquared() < 1e-8f ? Quaternion.Identity : Quaternion.Normalize(combined);
                        worldScales[index] = parentScale * localScale;
                    }
                }

                var bones = new Dictionary<string, Vector3>(StringComparer.OrdinalIgnoreCase);
                foreach (var (_, aliases) in StickFigureSkeleton.BoneAliases)
                {
                    foreach (var alias in aliases)
                    {
                        if (!indexByName.TryGetValue(alias, out var index)) continue;
                        bones[alias] = worldPositions[index];
                        break;
                    }
                }
                rawFrames.Add(bones);
            }

            var name = string.IsNullOrWhiteSpace(entry.Name) ? "动画" : entry.Name;
            var clip = StickFigureSkeleton.BuildWithViews(name, loopDuration, rawFrames);
            if (clip.IsEmpty)
            {
                error = "骨架中没有 j_kosi / j_sebo 等可识别的人形骨骼";
                return null;
            }
            return clip;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return null;
        }
        finally
        {
            if (animated != null)
            {
                if (control != null) animated->removeAnimationControl(control);
                NativeMemory.Free(animated);
            }
            if (control != null) NativeMemory.Free(control);
            if (floats != null) NativeMemory.Free(floats);
            if (transforms != null) NativeMemory.Free(transforms);

            // Same release order as the reference animation tooling uses for hkaAnimationContainer.
            if (resource != null) resource->RemoveReference();
            if (animationContainer != null) animationContainer->RemoveReference();
            if (buffer != null) NativeMemory.Free(buffer);
        }
    }

    private readonly record struct ChosenEntry(string Name, short HavokIndex);

    private static hkResource* TryLoadFromTempFile(byte[] havokBytes, hkSerializeUtil.LoadOptions* options)
    {
        var dir = Path.Combine(Path.GetTempPath(), "PenumbraModPreview");
        var path = Path.Combine(dir, "pmp-havok-" + Guid.NewGuid().ToString("N") + ".hkx");
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(path, havokBytes);
            var utf8 = Encoding.UTF8.GetBytes(path + "\0");
            fixed (byte* pathPtr = utf8)
                return hkSerializeUtil.LoadFromFile(pathPtr, null, options);
        }
        catch
        {
            return null;
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }

    private static ChosenEntry ChooseEntry(PapFile pap, int bindingCount)
    {
        foreach (var entry in pap.Animations)
            if (entry.HavokIndex >= 0 && entry.HavokIndex < bindingCount)
                return new ChosenEntry(entry.Name, entry.HavokIndex);

        // Some PAP files have an empty animation table while their Havok container still holds one binding.
        if (pap.Animations.Count == 0 && bindingCount > 0) return new ChosenEntry("动画", 0);
        throw new InvalidOperationException("PAP 动画表没有指向有效的 Havok 绑定");
    }
}
