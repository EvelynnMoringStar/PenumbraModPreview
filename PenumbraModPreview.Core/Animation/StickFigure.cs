using System.Numerics;

namespace PenumbraModPreview.Core.Animation;

public enum StickJoint
{
    Hips,
    SpineMid,
    Chest,
    Neck,
    Head,
    LeftShoulder,
    LeftElbow,
    LeftHand,
    RightShoulder,
    RightElbow,
    RightHand,
    LeftUpperLeg,
    LeftKnee,
    LeftFoot,
    LeftToe,
    RightUpperLeg,
    RightKnee,
    RightFoot,
    RightToe,
}

public sealed record StickFigureFrame(IReadOnlyDictionary<StickJoint, Vector2> Points);

public sealed record StickFigureView(string Label, IReadOnlyList<StickFigureFrame> Frames)
{
    public StickFigureFrame FrameAt(float time, float framesPerSecond = 30f)
    {
        if (Frames.Count == 0) return new StickFigureFrame(new Dictionary<StickJoint, Vector2>());
        var index = (int)MathF.Floor(time * framesPerSecond + 1e-3f) % Frames.Count;
        if (index < 0) index += Frames.Count;
        return Frames[index];
    }
}

public sealed record StickFigureClip(string Name, float Duration, IReadOnlyList<StickFigureFrame> Frames)
{
    /// <summary>Additional orthographic views (front, right, back, top); empty for legacy single-view clips.</summary>
    public IReadOnlyList<StickFigureView> Views { get; init; } = [];

    public bool IsEmpty => Frames.Count == 0 || Frames.All(f => f.Points.Count == 0);

    public StickFigureFrame FrameAt(float time, float framesPerSecond = 30f)
    {
        if (Frames.Count == 0) return new StickFigureFrame(new Dictionary<StickJoint, Vector2>());
        var index = (int)MathF.Floor(time * framesPerSecond + 1e-3f) % Frames.Count;
        if (index < 0) index += Frames.Count;
        return Frames[index];
    }
}

/// <summary>Turns sampled humanoid bone positions into a compact 2D joint pose.</summary>
public static class StickFigureSkeleton
{
    public static readonly IReadOnlyDictionary<StickJoint, string[]> BoneAliases = new Dictionary<StickJoint, string[]>
    {
        [StickJoint.Hips] = ["j_kosi", "n_hara"],
        [StickJoint.SpineMid] = ["n_hara", "j_sebo_a", "j_sebo_b"],
        [StickJoint.Chest] = ["j_sebo_c", "j_sebo_b", "j_sebo_a"],
        [StickJoint.Neck] = ["j_kubi", "j_sebo_c"],
        [StickJoint.Head] = ["j_kao", "j_kao_a"],
        [StickJoint.LeftShoulder] = ["j_sako_l", "j_ude_a_l"],
        [StickJoint.LeftElbow] = ["j_ude_b_l"],
        [StickJoint.LeftHand] = ["j_te_l", "j_te_a_l", "j_ude_c_l"],
        [StickJoint.RightShoulder] = ["j_sako_r", "j_ude_a_r"],
        [StickJoint.RightElbow] = ["j_ude_b_r"],
        [StickJoint.RightHand] = ["j_te_r", "j_te_a_r", "j_ude_c_r"],
        [StickJoint.LeftUpperLeg] = ["j_asi_a_l"],
        [StickJoint.LeftKnee] = ["j_asi_b_l"],
        [StickJoint.LeftFoot] = ["j_asi_c_l", "j_asi_d_l", "j_asi_e_l"],
        [StickJoint.LeftToe] = ["j_asi_e_l", "j_asi_d_l"],
        [StickJoint.RightUpperLeg] = ["j_asi_a_r"],
        [StickJoint.RightKnee] = ["j_asi_b_r"],
        [StickJoint.RightFoot] = ["j_asi_c_r", "j_asi_d_r", "j_asi_e_r"],
        [StickJoint.RightToe] = ["j_asi_e_r", "j_asi_d_r"],
    };

    public static readonly IReadOnlyList<(StickJoint From, StickJoint To, int Width)> Segments =
    [
        (StickJoint.Hips, StickJoint.SpineMid, 5),
        (StickJoint.SpineMid, StickJoint.Chest, 5),
        (StickJoint.Chest, StickJoint.Neck, 4),
        (StickJoint.Neck, StickJoint.Head, 4),
        (StickJoint.Chest, StickJoint.LeftShoulder, 3),
        (StickJoint.LeftShoulder, StickJoint.LeftElbow, 3),
        (StickJoint.LeftElbow, StickJoint.LeftHand, 3),
        (StickJoint.Chest, StickJoint.RightShoulder, 3),
        (StickJoint.RightShoulder, StickJoint.RightElbow, 3),
        (StickJoint.RightElbow, StickJoint.RightHand, 3),
        (StickJoint.Hips, StickJoint.LeftUpperLeg, 4),
        (StickJoint.LeftUpperLeg, StickJoint.LeftKnee, 4),
        (StickJoint.LeftKnee, StickJoint.LeftFoot, 4),
        (StickJoint.LeftFoot, StickJoint.LeftToe, 3),
        (StickJoint.Hips, StickJoint.RightUpperLeg, 4),
        (StickJoint.RightUpperLeg, StickJoint.RightKnee, 4),
        (StickJoint.RightKnee, StickJoint.RightFoot, 4),
        (StickJoint.RightFoot, StickJoint.RightToe, 3),
    ];

    public static bool TryMap(string boneName, out StickJoint joint)
    {
        foreach (var (candidate, aliases) in BoneAliases)
        {
            foreach (var alias in aliases)
            {
                if (string.Equals(boneName, alias, StringComparison.OrdinalIgnoreCase))
                {
                    joint = candidate;
                    return true;
                }
            }
        }
        joint = default;
        return false;
    }

    /// <summary>Builds normalized 0..1 poses, preserving aspect ratio and fitting all frames together.</summary>
    public static StickFigureClip Build(string name, float duration, IReadOnlyList<IReadOnlyDictionary<string, Vector3>> rawFrames)
    {
        var raw = new List<Dictionary<StickJoint, Vector2>>(rawFrames.Count);
        var min = new Vector2(float.MaxValue);
        var max = new Vector2(float.MinValue);

        foreach (var bones in rawFrames)
        {
            var pose = new Dictionary<StickJoint, Vector2>();
            foreach (var (joint, aliases) in BoneAliases)
            {
                Vector3? value = null;
                foreach (var alias in aliases)
                {
                    if (bones.TryGetValue(alias, out var candidate))
                    {
                        value = candidate;
                        break;
                    }
                }
                if (value is not { } p) continue;

                // A slight 3/4 view keeps depth legible without a camera.
                var projected = new Vector2(p.X + p.Z * 0.25f, -p.Y);
                pose[joint] = projected;
                min = Vector2.Min(min, projected);
                max = Vector2.Max(max, projected);
            }
            raw.Add(pose);
        }

        if (raw.Count == 0 || raw.All(p => p.Count == 0)) return new StickFigureClip(name,
            duration, []);

        var range = max - min;
        var extent = MathF.Max(range.X, range.Y);
        if (extent < 1e-4f) extent = 1f;
        var scale = 0.88f / extent;
        var center = (min + max) * 0.5f;
        var frames = new List<StickFigureFrame>(raw.Count);
        foreach (var pose in raw)
        {
            var normalized = new Dictionary<StickJoint, Vector2>(pose.Count);
            foreach (var (joint, point) in pose)
            {
                var centered = point - center;
                normalized[joint] = new Vector2(0.5f + centered.X * scale, 0.5f + centered.Y * scale);
            }
            frames.Add(new StickFigureFrame(normalized));
        }

        return new StickFigureClip(name, duration, frames);
    }

    /// <summary>Builds the legacy 3/4 view plus front/right/back/left views sharing one 3D normalization.</summary>
    public static StickFigureClip BuildWithViews(string name, float duration, IReadOnlyList<IReadOnlyDictionary<string, Vector3>> rawFrames)
    {
        var primary = Build(name, duration, rawFrames);
        if (primary.IsEmpty) return primary;

        var mapped = new List<Dictionary<StickJoint, Vector3>>(rawFrames.Count);
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var bones in rawFrames)
        {
            var pose = new Dictionary<StickJoint, Vector3>();
            foreach (var (joint, aliases) in BoneAliases)
            {
                foreach (var alias in aliases)
                {
                    if (!bones.TryGetValue(alias, out var point)) continue;
                    pose[joint] = point;
                    min = Vector3.Min(min, point);
                    max = Vector3.Max(max, point);
                    break;
                }
            }
            mapped.Add(pose);
        }
        if (mapped.All(p => p.Count == 0)) return primary;

        var range = max - min;
        var extent = MathF.Max(range.X, MathF.Max(range.Y, range.Z));
        if (extent < 1e-4f) extent = 1f;
        var scale = 0.88f / extent;
        var center = (min + max) * 0.5f;
        var viewSpecs = new (string Label, float Yaw, bool Top)[]
        {
            ("正视", 0f, false),
            ("右侧", MathF.PI * 0.5f, false),
            ("背视", MathF.PI, false),
            ("顶视", 0f, true),
        };
        var views = new List<StickFigureView>(viewSpecs.Length);
        foreach (var (label, yaw, top) in viewSpecs)
        {
            var cos = MathF.Cos(yaw);
            var sin = MathF.Sin(yaw);
            var frames = new List<StickFigureFrame>(mapped.Count);
            foreach (var pose in mapped)
            {
                var points = new Dictionary<StickJoint, Vector2>(pose.Count);
                foreach (var (joint, point) in pose)
                {
                    var q = (point - center) * scale;
                    if (top)
                    {
                        points[joint] = new Vector2(0.5f + q.X, 0.5f - q.Z);
                    }
                    else
                    {
                        var rx = q.X * cos - q.Z * sin;
                        points[joint] = new Vector2(0.5f + rx, 0.5f - q.Y);
                    }
                }
                frames.Add(new StickFigureFrame(points));
            }
            views.Add(new StickFigureView(label, frames));
        }
        return primary with { Views = views };
    }
}
