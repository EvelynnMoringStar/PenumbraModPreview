using System.Buffers.Binary;
using System.Text;
using PenumbraModPreview.Core.Animation;

namespace PenumbraModPreview.Tests;

public sealed class PapFileTests
{
    [Fact]
    public void ParsesHeaderAnimationTableAndHavokSlice()
    {
        var bytes = BuildPap(("cbem_wave", 3), ("cbem_sit", 7));
        var pap = PapFile.TryParse(bytes, out var error);

        Assert.Null(error);
        Assert.NotNull(pap);
        Assert.Equal(2, pap!.AnimationCount);
        Assert.Equal((ushort)101, pap.ModelId);
        Assert.Equal(2, pap.Animations.Count);
        Assert.Equal("cbem_wave", pap.Animations[0].Name);
        Assert.Equal((short)3, pap.Animations[0].HavokIndex);
        Assert.Equal("cbem_sit", pap.Animations[1].Name);
        Assert.Equal((short)7, pap.Animations[1].HavokIndex);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5 }, pap.HavokData.ToArray());
        Assert.Equal(PapFile.HeaderSize + 2 * PapFile.EntrySize, pap.HavokPosition);
    }

    [Fact]
    public void RejectsBadMagicAndOutOfBoundsSections()
    {
        var bytes = BuildPap(("ok", 0));
        bytes[0] = (byte)'x';
        Assert.Null(PapFile.TryParse(bytes, out var magicError));
        Assert.Contains("PAP", magicError);

        bytes = BuildPap(("ok", 0));
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(18), bytes.Length + 10);
        Assert.Null(PapFile.TryParse(bytes, out var boundsError));
        Assert.Contains("越界", boundsError);
    }

    [Fact]
    public void AcceptsEmptyAnimationTableButKeepsHavokData()
    {
        var bytes = BuildPap();
        var pap = PapFile.TryParse(bytes, out var error);
        Assert.Null(error);
        Assert.NotNull(pap);
        Assert.Empty(pap!.Animations);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5 }, pap.HavokData.ToArray());
    }

    internal static byte[] BuildPap(params (string Name, short HavokIndex)[] animations)
    {
        var payload = new byte[] { 1, 2, 3, 4, 5 };
        var infoOffset = PapFile.HeaderSize;
        var havokPosition = infoOffset + animations.Length * PapFile.EntrySize;
        var footerPosition = havokPosition + payload.Length;
        var bytes = new byte[footerPosition];

        Encoding.ASCII.GetBytes("pap ").CopyTo(bytes, 0);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), 0x00020001);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(8), (short)animations.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(10), 101);
        bytes[12] = 0;
        bytes[13] = 0;
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(14), infoOffset);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(18), havokPosition);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(22), footerPosition);

        for (var i = 0; i < animations.Length; i++)
        {
            var at = infoOffset + i * PapFile.EntrySize;
            Encoding.UTF8.GetBytes(animations[i].Name).CopyTo(bytes, at);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at + 32), 0);
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(at + 34), animations[i].HavokIndex);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(at + 36), 0);
        }
        payload.CopyTo(bytes, havokPosition);
        return bytes;
    }
}
