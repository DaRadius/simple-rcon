using System.Globalization;
using System.Text;

namespace SimpleRcon.Minecraft;

/// <summary>Reads and changes Java .properties files without disturbing anything else in them.</summary>
public static class ServerProperties
{
    public static Dictionary<string, string> Read(string path) =>
        File.Exists(path) ? Parse(Encoding.UTF8.GetString(ReadShared(path))) : [];

    public static Dictionary<string, string> Parse(string text)
    {
        var result = new Dictionary<string, string>();
        foreach (var line in text.Split('\n'))
        {
            if (!TrySplit(line, out var key, out var value)) continue;
            result[key] = Unescape(value);
        }
        return result;
    }

    /// <summary>Sets the given keys. The old file is kept next to it as .bak.</summary>
    public static void Write(string path, IReadOnlyDictionary<string, string> changes)
    {
        // Latin-1 maps every byte to one character and back, so lines we don't touch stay identical.
        var original = File.Exists(path) ? Encoding.Latin1.GetString(ReadShared(path)) : "";
        var newline = original.Contains("\r\n") ? "\r\n" : original.Length > 0 ? "\n" : Environment.NewLine;
        var lines = original.Length == 0 ? [] : original.TrimEnd('\r', '\n').Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        var left = new Dictionary<string, string>(changes);

        for (var i = 0; i < lines.Count; i++)
            if (TrySplit(lines[i], out var key, out _) && left.Remove(key, out var value))
                lines[i] = $"{key}={Escape(value)}";
        foreach (var (key, value) in left) lines.Add($"{key}={Escape(value)}");

        if (original.Length > 0) File.Copy(path, path + ".bak", overwrite: true);
        var temp = path + ".new";
        File.WriteAllBytes(temp, Encoding.Latin1.GetBytes(string.Join(newline, lines) + newline));
        File.Move(temp, path, overwrite: true);
    }

    static bool TrySplit(string line, out string key, out string value)
    {
        key = value = "";
        line = line.Trim();
        if (line.Length == 0 || line[0] is '#' or '!') return false;
        var at = line.IndexOf('=');
        if (at <= 0) return false;
        key = line[..at].Trim();
        value = line[(at + 1)..].Trim();
        return true;
    }

    /// <summary>Anything beyond plain ASCII becomes \uXXXX, which every version of Java reads the same way.</summary>
    static string Escape(string value) =>
        string.Concat(value.Select(c => c == '\\' ? "\\\\" : c is < ' ' or > '~' ? $"\\u{(int)c:X4}" : c.ToString()));

    static string Unescape(string value)
    {
        if (!value.Contains('\\')) return value;
        var sb = new StringBuilder();
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] != '\\' || i + 1 == value.Length) { sb.Append(value[i]); continue; }
            i++;
            if (value[i] == 'u' && i + 4 < value.Length &&
                ushort.TryParse(value.AsSpan(i + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code))
            {
                sb.Append((char)code);
                i += 4;
            }
            else sb.Append(value[i] switch { 'n' => '\n', 't' => '\t', 'r' => '\r', var c => c });
        }
        return sb.ToString();
    }

    /// <summary>Reads a file that the running server may have open.</summary>
    static byte[] ReadShared(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var memory = new MemoryStream();
        file.CopyTo(memory);
        return memory.ToArray();
    }
}
