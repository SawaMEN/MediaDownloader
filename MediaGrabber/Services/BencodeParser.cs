using System.Text;
using MediaGrabber.ViewModels;

namespace MediaGrabber.Services;

public sealed class TorrentFileEntry : ObservableObject
{
    private bool _isSelected = true;

    public int Index { get; init; } // 1-based index for aria2 --select-file
    public string RelativePath { get; init; } = string.Empty;
    public long LengthBytes { get; init; }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public string SizeText => FormatBytes(LengthBytes);

    public static string FormatBytes(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.##} ГБ",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.#} МБ",
        >= 1L << 10 => $"{bytes / (double)(1L << 10):0.#} КБ",
        _ => $"{bytes} Б"
    };
}

public sealed record ParsedTorrentMetadata(string Name, List<TorrentFileEntry> Files);

public static class BencodeParser
{
    public static ParsedTorrentMetadata? TryParseTorrent(byte[] data)
    {
        if (data.Length < 10 || data[0] != (byte)'d')
            return null;

        try
        {
            int pos = 0;
            var rootObj = DecodeValue(data, ref pos);
            if (rootObj is not Dictionary<string, object> root)
                return null;

            if (!root.TryGetValue("info", out var infoObj) || infoObj is not Dictionary<string, object> info)
                return null;

            var name = GetUtf8String(info, "name.utf-8") ?? GetUtf8String(info, "name") ?? "Торрент";
            var files = new List<TorrentFileEntry>();

            if (info.TryGetValue("files", out var filesObj) && filesObj is List<object> fileList)
            {
                int idx = 1;
                foreach (var entryObj in fileList)
                {
                    if (entryObj is not Dictionary<string, object> entry)
                        continue;

                    long len = entry.TryGetValue("length", out var lenObj) && lenObj is long l ? l : 0;
                    var pathParts = new List<string>();
                    if ((entry.TryGetValue("path.utf-8", out var pObj) || entry.TryGetValue("path", out pObj)) &&
                        pObj is List<object> parts)
                    {
                        foreach (var part in parts)
                        {
                            if (part is byte[] b)
                                pathParts.Add(Encoding.UTF8.GetString(b));
                        }
                    }

                    var relPath = pathParts.Count > 0 ? string.Join("/", pathParts) : $"file_{idx}";
                    files.Add(new TorrentFileEntry
                    {
                        Index = idx++,
                        RelativePath = relPath,
                        LengthBytes = len,
                        IsSelected = true
                    });
                }
            }
            else if (info.TryGetValue("length", out var singleLenObj) && singleLenObj is long singleLen)
            {
                files.Add(new TorrentFileEntry
                {
                    Index = 1,
                    RelativePath = name,
                    LengthBytes = singleLen,
                    IsSelected = true
                });
            }

            return files.Count > 0 ? new ParsedTorrentMetadata(name, files) : null;
        }
        catch
        {
            return null;
        }
    }

    private static string? GetUtf8String(Dictionary<string, object> dict, string key)
        => dict.TryGetValue(key, out var val) && val is byte[] bytes
            ? Encoding.UTF8.GetString(bytes)
            : null;

    private static object? DecodeValue(byte[] data, ref int pos)
    {
        if (pos >= data.Length)
            return null;

        byte b = data[pos];
        if (b == (byte)'i')
        {
            pos++;
            int end = Array.IndexOf(data, (byte)'e', pos);
            if (end < 0) throw new FormatException();
            var numStr = Encoding.ASCII.GetString(data, pos, end - pos);
            pos = end + 1;
            return long.Parse(numStr);
        }

        if (b == (byte)'l')
        {
            pos++;
            var list = new List<object>();
            while (pos < data.Length && data[pos] != (byte)'e')
            {
                var item = DecodeValue(data, ref pos);
                if (item is not null)
                    list.Add(item);
            }
            if (pos < data.Length) pos++;
            return list;
        }

        if (b == (byte)'d')
        {
            pos++;
            var dict = new Dictionary<string, object>(StringComparer.Ordinal);
            while (pos < data.Length && data[pos] != (byte)'e')
            {
                var keyObj = DecodeValue(data, ref pos);
                var valObj = DecodeValue(data, ref pos);
                if (keyObj is byte[] keyBytes && valObj is not null)
                    dict[Encoding.UTF8.GetString(keyBytes)] = valObj;
            }
            if (pos < data.Length) pos++;
            return dict;
        }

        if (b >= (byte)'0' && b <= (byte)'9')
        {
            int colon = Array.IndexOf(data, (byte)':', pos);
            if (colon < 0) throw new FormatException();
            int len = int.Parse(Encoding.ASCII.GetString(data, pos, colon - pos));
            pos = colon + 1;
            if (len < 0 || pos + len > data.Length) throw new FormatException();
            var bytes = new byte[len];
            Buffer.BlockCopy(data, pos, bytes, 0, len);
            pos += len;
            return bytes;
        }

        throw new FormatException();
    }
}
