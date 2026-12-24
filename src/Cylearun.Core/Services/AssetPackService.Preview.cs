using System.Buffers;
using System.Text;
using Cylearun.Core.Security;
using MessagePack;
using MessagePack.Formatters;
using MessagePack.Resolvers;

namespace Cylearun.Core.Services;

public static partial class AssetPackService
{
    // The index includes path names, headers and compression metadata in addition to the 64 MiB of content.
    public const int MaxPackageBytes = 80 * 1024 * 1024;
    private static readonly MessagePackSerializerOptions PreviewOptions = MessagePackSerializerOptions.Standard
        .WithCompression(MessagePackCompression.Lz4BlockArray)
        .WithSecurity(MessagePackSecurity.UntrustedData.WithMaximumDecompressedSize(MaxPackageBytes))
        .WithResolver(CompositeResolver.Create(new IMessagePackFormatter[] { new PreviewIndexFormatter() },
            Array.Empty<IFormatterResolver>()));

    public static CyPackArchive OpenForPreview(ReadOnlySpan<byte> data, string passphrase)
    {
        if (data.Length > MaxPackageBytes)
            throw new InvalidDataException("资源包文件超过 80 MiB，无法查看。请分成多个小包。");
        try { return CyPackArchive.Open(data, passphrase, PreviewOptions); }
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException("资源包可能已损坏或内容过大。请获取完整文件，或分成多个小包。", ex);
        }
        catch (MessagePackSerializationException ex) when (ex.InnerException is InvalidDataException limit)
        {
            throw new InvalidDataException(limit.Message, ex);
        }
        catch (MessagePackSerializationException ex)
        {
            throw new InvalidDataException("无法展开资源包。请检查成品是否完整，或分成多个小包。", ex);
        }
    }

    // Check the count before allocating a dictionary, and lengths before copying individual assets.
    [ExcludeFormatterFromSourceGeneratedResolver]
    private sealed class PreviewIndexFormatter : IMessagePackFormatter<Dictionary<string, byte[]>?>
    {
        public Dictionary<string, byte[]> Deserialize(ref MessagePackReader reader, MessagePackSerializerOptions options)
        {
            int count = reader.ReadMapHeader();
            if (count is 0 or > MaxFiles)
                throw new InvalidDataException("资源包为空或超过 4096 个文件。请检查清单或分成多个小包。");
            var entries = new Dictionary<string, byte[]>(count, StringComparer.OrdinalIgnoreCase);
            long remaining = MaxAssetBytes;
            for (int i = 0; i < count; i++)
            {
                if (reader.ReadStringSequence() is not { } path || reader.ReadBytes() is not { } bytes)
                    throw new InvalidDataException("资源包内缺少文件名或内容，请重新获取完整的资源包。");
                // Reject implausible names before allocating a string or passing it to WPF.
                const string invalidPath = "资源路径过长或为空，请缩短路径后重新打包。";
                if (path.Length > MaxPathChars * 3) throw new InvalidDataException(invalidPath);
                string name = CyPackArchive.NormalizeKey(Encoding.UTF8.GetString(path));
                if (name.Length is 0 or > MaxPathChars) throw new InvalidDataException(invalidPath);
                if (bytes.Length > remaining)
                    throw new InvalidDataException("资源原始大小合计超过 64 MiB，无法查看。请分成多个小包。");
                remaining -= bytes.Length;
                entries.Add(name, bytes.ToArray());
            }
            return entries;
        }

        public void Serialize(ref MessagePackWriter writer, Dictionary<string, byte[]>? value,
            MessagePackSerializerOptions options) => throw new NotSupportedException();
    }
}
