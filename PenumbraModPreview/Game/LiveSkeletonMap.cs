using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.Havok.Animation.Rig;

namespace PenumbraModPreview.Game;

public sealed unsafe class LiveSkeletonSnapshot(IReadOnlyDictionary<string, int> indices, hkaSkeleton* skeleton)
{
    public IReadOnlyDictionary<string, int> Indices { get; } = indices;
    public hkaSkeleton* Skeleton { get; } = skeleton;
}

/// <summary>
/// PAP animation containers often strip bone names. The player's live human skeleton still has them, and
/// sampling animation tools use the SKLB skeleton (same bone indexing) rather than the stripped PAP copy.
/// This reads only the current skeleton pointer and names; the game's pose is never modified and no pointer
/// is cached across frames.
/// </summary>
public sealed unsafe class LiveSkeletonMap
{
    private readonly IObjectTable objects;

    public LiveSkeletonMap(IObjectTable objects) => this.objects = objects;

    public LiveSkeletonSnapshot? TryGet()
    {
        var player = objects.LocalPlayer as IPlayerCharacter;
        if (player is null) return null;

        try
        {
            var native = (Character*)player.Address;
            if (native == null || native->DrawObject == null) return null;
            if (native->DrawObject->GetObjectType() != ObjectType.CharacterBase) return null;
            var body = (CharacterBase*)native->DrawObject;
            if (body->GetModelType() != CharacterBase.ModelType.Human) return null;
            var skeleton = body->Skeleton;
            if (skeleton == null) return null;

            for (var p = 0; p < skeleton->PartialSkeletonCount; p++)
            {
                var pose = skeleton->PartialSkeletons[p].GetHavokPose(0);
                if (pose == null || pose->Skeleton == null) continue;
                var bones = pose->Skeleton->Bones;
                var names = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                for (var i = 0; i < bones.Length; i++)
                {
                    var bone = bones[i];
                    if (bone.Name.StringAndFlag == null) continue;
                    if (bone.Name.String is not { Length: > 0 } name) continue;
                    names.TryAdd(name, i);
                }
                if (names.ContainsKey("j_kosi") || names.ContainsKey("j_sebo_a"))
                    return new LiveSkeletonSnapshot(names, pose->Skeleton);
            }
        }
        catch
        {
            // The local player may be redrawing or not drawn yet; the caller can retry next hover.
        }
        return null;
    }
}
