using System.Text;
using System.Text.RegularExpressions;

namespace SimpleRcon.Minecraft;

/// <param name="Kind">info, warn, error, chat, join, command or reply.</param>
public sealed record LogLine(long Seq, string Kind, string Text);

/// <summary>
/// Follows logs/latest.log and keeps the newest lines. Reading the file, rather than the server's
/// own window, means the console works for servers that were started outside the panel too.
/// </summary>
public sealed partial class LogTail(string path)
{
    const int Keep = 3000;
    const int StartFrom = 512 * 1024;
    const int MaxLineLength = 8000;

    readonly object _lock = new();
    readonly Queue<LogLine> _lines = new();
    Decoder _decoder = Encoding.UTF8.GetDecoder();
    readonly StringBuilder _partial = new();
    byte[] _fingerprint = [];
    long _position;
    long _seq;
    string _lastKind = "info";

    /// <summary>Changes when the panel restarts, so a browser knows its old line numbers are no use.</summary>
    public string Epoch { get; } = Guid.NewGuid().ToString("N")[..8];

    public void Add(string kind, string text)
    {
        lock (_lock)
            foreach (var line in text.TrimEnd().Split('\n')) Append(kind, line.TrimEnd('\r'));
    }

    /// <summary>The number of the newest line.</summary>
    public long Last { get { lock (_lock) return _seq; } }

    public List<LogLine> After(long seq)
    {
        lock (_lock) return seq >= _seq ? [] : _lines.Where(l => l.Seq > seq).ToList();
    }

    /// <summary>Reads whatever was added since the last call and returns the new lines.</summary>
    public List<LogLine> Poll()
    {
        lock (_lock)
        {
            var before = _seq;
            try { ReadNew(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Missing, or being swapped for a new one: the next poll gets it.
            }
            return _seq == before ? [] : _lines.Where(l => l.Seq > before).ToList();
        }
    }

    void ReadNew()
    {
        // Share everything, so the server can still rename the log while this has it open.
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        // The server starts a new latest.log each time it starts. Compare the first bytes as well as
        // the length, because the new file can already be longer than the old one was.
        var head = new byte[Math.Min(64, file.Length)];
        file.ReadExactly(head);
        var first = _fingerprint.Length == 0;
        if (file.Length < _position || !head.AsSpan().StartsWith(_fingerprint))
        {
            _position = 0;
            _partial.Clear();
            _decoder = Encoding.UTF8.GetDecoder();
        }
        _fingerprint = head;

        var skipPartLine = false;
        if (first && file.Length > StartFrom)
        {
            _position = file.Length - StartFrom;
            skipPartLine = true;
        }

        file.Position = _position;
        var bytes = new byte[64 * 1024];
        var chars = new char[bytes.Length + 1];
        int read;
        while ((read = file.Read(bytes)) > 0)
        {
            _position += read;
            var count = _decoder.GetChars(bytes, 0, read, chars, 0);
            foreach (var c in chars.AsSpan(0, count))
            {
                if (c != '\n')
                {
                    if (_partial.Length < MaxLineLength) _partial.Append(c);
                    continue;
                }
                if (!skipPartLine) AppendFromLog(_partial.ToString().TrimEnd('\r'));
                skipPartLine = false;
                _partial.Clear();
            }
        }
    }

    void AppendFromLog(string raw)
    {
        var text = RconClient.StripFormatting(Ansi().Replace(raw, ""));
        _lastKind = Classify(text, _lastKind);
        Append(_lastKind, text);
    }

    void Append(string kind, string text)
    {
        _lines.Enqueue(new(++_seq, kind, text));
        if (_lines.Count > Keep) _lines.Dequeue();
    }

    public static string Classify(string line, string previous)
    {
        var m = Header().Match(line);
        // Lines with no header, such as a stack trace, belong to the line above them.
        if (!m.Success) return previous is "warn" or "error" ? previous : "info";
        switch (m.Groups["level"].Value)
        {
            case "ERROR" or "FATAL": return "error";
            case "WARN": return "warn";
        }
        var message = m.Groups["message"].Value;
        if (m.Groups["thread"].Value.StartsWith("Async Chat Thread") || Chat().IsMatch(message)) return "chat";
        return JoinLeave().IsMatch(message) ? "join" : "info";
    }

    public static bool IsReady(string line) => Done().IsMatch(line);

    [GeneratedRegex(@"^\[[^\]]+\] \[(?<thread>[^\]]*)/(?<level>[A-Z]+)\]:? (?<message>.*)$")]
    private static partial Regex Header();

    [GeneratedRegex(@"^(\[Not Secure\] )?(<[^>]+> |\[Server\] )")]
    private static partial Regex Chat();

    [GeneratedRegex(@"^\S+ (joined|left) the game$")]
    private static partial Regex JoinLeave();

    [GeneratedRegex(@"/INFO\]:? Done \([\d.,]+\s?s\)!")]
    private static partial Regex Done();

    [GeneratedRegex(@"\x1B\[[0-9;?]*[A-Za-z]")]
    private static partial Regex Ansi();
}
