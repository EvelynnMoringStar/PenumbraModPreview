using System.Buffers.Binary;
using System.Text;

namespace PenumbraModPreview.Core.Animation;

public sealed record PapAnimationEntry(string Name, ushort AnimationType, short HavokIndex, bool Face);

/// <summary>
/// Header and animation-table reader for FFXIV PAP files. The Havok payload is kept as a slice so a
/// caller can hand it to the game's own Havok serializer without this assembly depending on the client.
/// </summary>
public sealed class PapFile
{
    public const int EntrySize = 40;
    public const int HeaderSize = 0x1A;

    private PapFile(int version, short animationCount, ushort modelId, byte modelType, byte variant,
        int infoOffset, int havokPosition, int footerPosition, IReadOnlyList<PapAnimationEntry> animations, ReadOnlyMemory<byte> havokData)
    {
        Version = version;
        AnimationCount = animationCount;
        ModelId = modelId;
        ModelType = modelType;
        Variant = variant;
        InfoOffset = infoOffset;
        HavokPosition = havokPosition;
        FooterPosition = footerPosition;
        Animations = animations;
        HavokData = havokData;
    }

    public int Version { get; }
    public short AnimationCount { get; }
    public ushort ModelId { get; }
    public byte ModelType { get; }
    public byte Variant { get; }
    public int InfoOffset { get; }
    public int HavokPosition { get; }
    public int FooterPosition { get; }
    public IReadOnlyList<PapAnimationEntry> Animations { get; }
    public ReadOnlyMemory<byte> HavokData { get; }

    public static PapFile? TryParse(ReadOnlyMemory<byte> bytes, out string? error)
    {
        error = null;
        var span = bytes.Span;
        if (span.Length < HeaderSize || span[0] != (byte)'p' || span[1] != (byte)'a' ||
            span[2] != (byte)'p' || span[3] != (byte)' ')
        {
            error = "不是有效的 PAP 文件（文件头缺失或过短）";
            return null;
        }

        var version = BinaryPrimitives.ReadInt32LittleEndian(span[4..]);
        var count = BinaryPrimitives.ReadInt16LittleEndian(span[8..]);
        var modelId = BinaryPrimitives.ReadUInt16LittleEndian(span[10..]);
        var modelType = span[12];
        var variant = span[13];
        var infoOffset = BinaryPrimitives.ReadInt32LittleEndian(span[14..]);
        var havokPosition = BinaryPrimitives.ReadInt32LittleEndian(span[18..]);
        var footerPosition = BinaryPrimitives.ReadInt32LittleEndian(span[22..]);

        if (count < 0 || count > 1024)
        {
            error = $"PAP 动画数量异常：{count}";
            return null;
        }
        var entriesEnd = (long)infoOffset + (long)count * EntrySize;
        if (infoOffset < HeaderSize || entriesEnd > span.Length || havokPosition < entriesEnd ||
            havokPosition < infoOffset || footerPosition < havokPosition || footerPosition > span.Length)
        {
            error = $"PAP 区段越界：info={infoOffset}, havok={havokPosition}, footer={footerPosition}, len={span.Length}";
            return null;
        }

        var entries = new List<PapAnimationEntry>(count);
        for (var i = 0; i < count; i++)
        {
            var at = infoOffset + i * EntrySize;
            var nameLen = 0;
            while (nameLen < 32 && span[at + nameLen] != 0) nameLen++;
            var name = Encoding.UTF8.GetString(span.Slice(at, nameLen)).Trim();
            var animationType = BinaryPrimitives.ReadUInt16LittleEndian(span[(at + 32)..]);
            var havokIndex = BinaryPrimitives.ReadInt16LittleEndian(span[(at + 34)..]);
            var face = BinaryPrimitives.ReadInt32LittleEndian(span[(at + 36)..]) != 0;
            entries.Add(new PapAnimationEntry(name, animationType, havokIndex, face));
        }

        return new PapFile(version, count, modelId, modelType, variant, infoOffset, havokPosition,
            footerPosition, entries, bytes[havokPosition..footerPosition]);
    }
}
