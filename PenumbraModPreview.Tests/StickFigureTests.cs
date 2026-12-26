using System.Numerics;
using PenumbraModPreview.Core.Animation;

namespace PenumbraModPreview.Tests;

public sealed class StickFigureTests
{
    [Fact]
    public void MapsCanonicalBonesAndNormalizesAcrossFrames()
    {
        var rest = new Dictionary<string, Vector3>
        {
            ["j_kosi"] = new(0, 1.0f, 0),
            ["n_hara"] = new(0, 1.2f, 0),
            ["j_sebo_c"] = new(0, 1.5f, 0),
            ["j_kubi"] = new(0, 1.6f, 0),
            ["j_kao"] = new(0, 1.75f, 0),
            ["j_sako_l"] = new(-0.2f, 1.5f, 0),
            ["j_ude_b_l"] = new(-0.35f, 1.2f, 0.1f),
            ["j_te_l"] = new(-0.4f, 0.9f, 0.2f),
            ["j_asi_a_l"] = new(-0.1f, 0.9f, 0),
            ["j_asi_b_l"] = new(-0.12f, 0.5f, 0),
            ["j_asi_c_l"] = new(-0.12f, 0.05f, 0),
        };
        var raised = new Dictionary<string, Vector3>(rest) { ["j_te_l"] = new(-0.8f, 1.7f, 0.1f) };

        var clip = StickFigureSkeleton.Build("test", 1f, [rest, raised]);

        Assert.False(clip.IsEmpty);
        Assert.Equal(2, clip.Frames.Count);
        Assert.Contains(StickJoint.Hips, clip.Frames[0].Points.Keys);
        Assert.Contains(StickJoint.Head, clip.Frames[0].Points.Keys);
        Assert.Contains(StickJoint.LeftHand, clip.Frames[0].Points.Keys);
        Assert.All(clip.Frames.SelectMany(f => f.Points.Values), p =>
        {
            Assert.InRange(p.X, 0f, 1f);
            Assert.InRange(p.Y, 0f, 1f);
        });
        Assert.NotEqual(clip.Frames[0].Points[StickJoint.LeftHand], clip.Frames[1].Points[StickJoint.LeftHand]);
        Assert.Equal(clip.Frames[0], clip.FrameAt(0f));
        Assert.Equal(clip.Frames[1], clip.FrameAt(1f / 30f));
        Assert.Equal(clip.Frames[0], clip.FrameAt(2f / 30f));
    }

    [Fact]
    public void EmptyOrUnknownBonesProduceAnEmptyClip()
    {
        var clip = StickFigureSkeleton.Build("empty", 1f, [new Dictionary<string, Vector3> { ["unknown"] = Vector3.One }]);
        Assert.True(clip.IsEmpty);
    }

    [Fact]
    public void MissingLimbBonesStillDrawTheSpine()
    {
        var bones = new Dictionary<string, Vector3>
        {
            ["j_kosi"] = new(0, 1, 0),
            ["j_sebo_c"] = new(0, 1.4f, 0),
            ["j_kao"] = new(0, 1.7f, 0),
        };
        var clip = StickFigureSkeleton.Build("spine", 0.5f, [bones]);
        Assert.Equal(4, clip.Frames[0].Points.Count);
        Assert.Contains(StickJoint.Chest, clip.Frames[0].Points.Keys);
        Assert.DoesNotContain(StickJoint.LeftHand, clip.Frames[0].Points.Keys);
    }

    [Fact]
    public void BuildWithViewsProducesFourCardinalAngles()
    {
        var bones = new Dictionary<string, Vector3>
        {
            ["j_kosi"] = new(0, 1.0f, 0.0f),
            ["j_sebo_c"] = new(0, 1.45f, 0.05f),
            ["j_kao"] = new(0, 1.7f, 0.1f),
            ["j_te_l"] = new(-0.4f, 1.2f, 0.2f),
        };
        var clip = StickFigureSkeleton.BuildWithViews("test", 1f, [bones]);

        Assert.Equal(4, clip.Views.Count);
        Assert.Equal(["正视", "右侧", "背视", "顶视"], clip.Views.Select(v => v.Label));
        Assert.All(clip.Views, view => Assert.Single(view.Frames));
        Assert.All(clip.Views.SelectMany(v => v.Frames).SelectMany(f => f.Points.Values), p =>
        {
            Assert.InRange(p.X, 0f, 1f);
            Assert.InRange(p.Y, 0f, 1f);
        });
        var front = clip.Views[0].Frames[0].Points;
        var right = clip.Views[1].Frames[0].Points;
        var back = clip.Views[2].Frames[0].Points;
        var top = clip.Views[3].Frames[0].Points;
        Assert.InRange(front[StickJoint.LeftHand].X + back[StickJoint.LeftHand].X, 0.999f, 1.001f);
        Assert.NotEqual(front[StickJoint.LeftHand].X, right[StickJoint.LeftHand].X);
        Assert.InRange(top[StickJoint.LeftHand].X - front[StickJoint.LeftHand].X, -0.001f, 0.001f);
        Assert.NotEqual(front[StickJoint.LeftHand].Y, top[StickJoint.LeftHand].Y);
    }
}
