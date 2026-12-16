using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace ExplorerAudioTools;

internal static class WaveAudioInfo
{
    internal readonly record struct Info(long Frames, uint SampleRate, ushort Channels);

    internal static bool TryRead(string path, out Info info)
    {
        info = default;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var reader = new BinaryReader(stream, Encoding.ASCII);
            var length = stream.Length;
            var header = reader.ReadBytes(12);
            if (header.Length != 12 || Encoding.ASCII.GetString(header, 8, 4) != "WAVE") return false;
            var container = Encoding.ASCII.GetString(header, 0, 4);
            if (container is not ("RIFF" or "RIFX" or "RF64" or "BW64")) return false;
            var bigEndian = container == "RIFX";
            var largeWave = container is "RF64" or "BW64";
            int blockAlign = 0;
            uint sampleRate = 0;
            ushort channels = 0;
            ulong? largeDataSize = null;

            while (stream.Position <= length - 8)
            {
                var chunk = reader.ReadBytes(8);
                if (chunk.Length != 8) return false;
                var id = Encoding.ASCII.GetString(chunk, 0, 4);
                var size = bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(chunk.AsSpan(4))
                    : BinaryPrimitives.ReadUInt32LittleEndian(chunk.AsSpan(4));
                var start = stream.Position;
                if (id == "data")
                {
                    if (blockAlign <= 0 || sampleRate == 0 || channels == 0) return false;
                    var dataBytes = largeWave && size == uint.MaxValue ? largeDataSize ?? ulong.MaxValue : size;
                    if (dataBytes > (ulong)Math.Max(0, length - start) || dataBytes % (ulong)blockAlign != 0) return false;
                    info = new Info((long)(dataBytes / (ulong)blockAlign), sampleRate, channels);
                    return info.Frames > 0;
                }
                if (start + (long)size > length) return false;
                if (id == "fmt " && size >= 16)
                {
                    var format = reader.ReadBytes(16);
                    if (format.Length != 16) return false;
                    channels = bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(format.AsSpan(2))
                        : BinaryPrimitives.ReadUInt16LittleEndian(format.AsSpan(2));
                    sampleRate = bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(format.AsSpan(4))
                        : BinaryPrimitives.ReadUInt32LittleEndian(format.AsSpan(4));
                    blockAlign = bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(format.AsSpan(12))
                        : BinaryPrimitives.ReadUInt16LittleEndian(format.AsSpan(12));
                }
                else if (largeWave && id == "ds64" && size >= 28)
                {
                    var sizes = reader.ReadBytes(28);
                    if (sizes.Length != 28) return false;
                    largeDataSize = BinaryPrimitives.ReadUInt64LittleEndian(sizes.AsSpan(8));
                }
                stream.Position = start + size + (size & 1);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return false;
    }
}
