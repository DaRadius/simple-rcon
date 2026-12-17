using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SimpleRcon.Servers;

/// <param name="Private">Probably holds a password or key, so the page asks before showing it.</param>
public sealed record FileEntry(string Name, bool IsFolder, long Size, DateTime ModifiedUtc, bool Private);

public sealed record FolderView(string Type, string Path, FileEntry[] Entries, int Hidden);

/// <param name="Version">Identifies the content, to notice when something else changes the file meanwhile.</param>
/// <param name="Problem">Why the text can't be shown, for files that can only be downloaded.</param>
public sealed record FileView(string Type, string Path, long Size, DateTime ModifiedUtc, string? Text, string? Version, string? Problem, bool HidesSecrets, int Copies);

public sealed record FileCopy(string Id, DateTime SavedUtc, long Size);

/// <summary>Browses and edits one server's folder. A copy is kept of every file before it is changed.</summary>
public sealed partial class ServerFiles(string root, string copiesFolder)
{
    const int MaxEditable = 2 << 20, MaxEntries = 2000, KeepCopies = 20, KeepLargeCopies = 3;

    /// <summary>Shown in place of passwords, because these pages can end up on a stream or in a recording.</summary>
    public const string Hidden = "<hidden by Simple RCON>";

    public object Open(string relative) => Guard(relative, path =>
    {
        if (Directory.Exists(path))
        {
            var all = new DirectoryInfo(path).EnumerateFileSystemInfos().Where(i => !i.Name.EndsWith(UploadEnding))
                .Select(i => new FileEntry(i.Name, i is DirectoryInfo, i is FileInfo f ? f.Length : 0, i.LastWriteTimeUtc, i is FileInfo && IsPrivate(i.Name)))
                .OrderByDescending(e => e.IsFolder).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToArray();
            return (object)new FolderView("folder", Clean(relative), [.. all.Take(MaxEntries)], Math.Max(0, all.Length - MaxEntries));
        }
        var info = new FileInfo(path);
        if (!info.Exists) throw new UserError("That file or folder isn't there any more.");
        var view = new FileView("file", Clean(relative), info.Length, info.LastWriteTimeUtc, null, null, null, false, CopiesOf(relative).Length);
        if (info.Length > MaxEditable) return view with { Problem = "This file is too big to edit here. Download it instead." };
        var bytes = ReadShared(path);
        if (TextFile.Read(bytes) is not { } file) return view with { Problem = "This isn't a text file, so it can't be edited here." };
        var text = HideSecrets(info.Name, file.Text);
        return view with { Text = text, Version = VersionOf(bytes), HidesSecrets = text != file.Text };
    });

    /// <summary>Saves a file. Returns a warning if the new text looks broken.</summary>
    public string? Save(string relative, string text, string? version, bool overwrite) => Guard(relative, path =>
    {
        if (!File.Exists(path)) throw new UserError("That file isn't there any more, so it can't be saved.");
        var current = ReadShared(path);
        if (!overwrite && VersionOf(current) != version)
            throw new UserError("Something else changed this file after you opened it, perhaps the server or a plugin.", "changed");
        var old = TextFile.Read(current) ?? throw new UserError("This isn't a text file, so it can't be edited here.");
        text = text.Replace("\r\n", "\n");
        var name = Path.GetFileName(path);
        if (text.Contains(Hidden)) text = PutSecretsBack(text, old.Text);
        var bytes = old.Write(text) ?? throw new UserError("This file uses an old text format that can't store some of the characters you typed, such as symbols or emoji.");
        if (bytes.AsSpan().SequenceEqual(current)) return null;

        KeepCopy(relative, path);
        var temp = path + UploadEnding;
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
        return Check(name, text);
    });

    const string UploadEnding = ".simple-rcon-part";

    public async Task UploadAsync(string folder, string name, Stream content, bool replace, CancellationToken ct)
    {
        if (!SafePath.IsFileName(name)) throw new UserError("That file name can't be used. Rename the file and try again.");
        var relative = Clean(folder) + "/" + name;
        var path = Guard(relative, p =>
        {
            if (!Directory.Exists(Path.GetDirectoryName(p))) throw new UserError("That folder isn't there any more.");
            if (Directory.Exists(p)) throw new UserError($"There is already a folder called {name} here.");
            if (File.Exists(p) && !replace) throw new UserError($"There is already a file called {name} here.", "exists");
            return p;
        });
        // Received next to its final place, so a broken upload never leaves half a file there.
        var temp = path + UploadEnding;
        try
        {
            await using (var file = Guard(relative, _ => File.Create(temp))) await content.CopyToAsync(file, ct);
            Guard(relative, _ =>
            {
                if (File.Exists(path)) KeepCopy(relative, path);
                File.Move(temp, path, overwrite: replace);
                return true;
            });
        }
        finally { File.Delete(temp); }
    }

    public (Stream Content, string Name) Download(string relative) => Guard(relative, path =>
        File.Exists(path) ? (OpenShared(path), Path.GetFileName(path)) : throw new UserError("That file isn't there any more."));

    // ------------------------------------------------------------------ earlier versions

    public FileCopy[] CopiesOf(string relative)
    {
        var folder = new DirectoryInfo(CopyFolder(relative));
        return !folder.Exists ? [] : [.. folder.GetFiles().OrderByDescending(f => f.Name).Select(f => new FileCopy(f.Name, f.CreationTimeUtc, f.Length))
            .Select(c => DateTime.TryParseExact(c.Id, CopyName, null, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var time) ? c with { SavedUtc = time } : c)];
    }

    public string ReadCopy(string relative, string id)
    {
        if (!SafePath.IsFileName(id)) throw new UserError("That version isn't there any more.");
        var path = Path.Combine(CopyFolder(relative), id);
        if (!File.Exists(path)) throw new UserError("That version isn't there any more.");
        if (new FileInfo(path).Length > MaxEditable || TextFile.Read(File.ReadAllBytes(path)) is not { } file)
            throw new UserError("That version isn't a text file, so it can't be shown here.");
        return HideSecrets(Path.GetFileName(Clean(relative)), file.Text);
    }

    const string CopyName = "yyyyMMdd-HHmmssfff";

    void KeepCopy(string relative, string path)
    {
        var folder = Directory.CreateDirectory(CopyFolder(relative));
        var time = DateTime.UtcNow;
        while (File.Exists(Path.Combine(folder.FullName, time.ToString(CopyName)))) time = time.AddMilliseconds(1);
        using (var from = OpenShared(path))
        using (var to = File.Create(Path.Combine(folder.FullName, time.ToString(CopyName)))) from.CopyTo(to);
        var keep = new FileInfo(path).Length > MaxEditable ? KeepLargeCopies : KeepCopies;
        foreach (var extra in folder.GetFiles().OrderByDescending(f => f.Name).Skip(keep)) extra.Delete();
    }

    string CopyFolder(string relative)
    {
        relative = Clean(relative);
        if (OperatingSystem.IsWindows()) relative = relative.ToLowerInvariant();
        return Path.Combine(copiesFolder, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(relative)))[..16]);
    }

    // ------------------------------------------------------------------ helpers

    static string Clean(string relative) => string.Join('/', relative.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries));

    static string VersionOf(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes))[..24];

    static FileStream OpenShared(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    static byte[] ReadShared(string path)
    {
        using var file = OpenShared(path);
        using var memory = new MemoryStream();
        file.CopyTo(memory);
        return memory.ToArray();
    }

    T Guard<T>(string relative, Func<string, T> action)
    {
        try { return action(SafePath.Resolve(root, relative)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new UserError($"{Path.GetFileName(Clean(relative))} can't be opened or changed right now. The running server may be using it. Stop the server and try again.");
        }
    }

    [GeneratedRegex(@"^(?<key>\s*(?:rcon\.password|management-server-secret|management-server-tls-keystore-password)\s*=\s*)(?<value>\S.*)$", RegexOptions.Multiline)]
    private static partial Regex Secret();

    [GeneratedRegex(@"^duckdns\.txt$|\.(key|pem|p12|jks|keystore)$|secret|token|password|credential", RegexOptions.IgnoreCase)]
    private static partial Regex PrivateName();

    static bool IsPrivate(string name) => PrivateName().IsMatch(name);

    static string HideSecrets(string name, string text) =>
        name.StartsWith("server.properties", StringComparison.OrdinalIgnoreCase) ? Secret().Replace(text, "${key}" + Hidden) : text;

    /// <summary>The page never had the real values, so take them from the file that is being replaced.</summary>
    static string PutSecretsBack(string text, string old)
    {
        var values = new Dictionary<string, string>();
        foreach (Match m in Secret().Matches(old)) values[m.Groups["key"].Value.Trim(' ', '=')] = m.Groups["value"].Value;
        return Secret().Replace(text, m => m.Groups["value"].Value.Trim() == Hidden
            ? m.Groups["key"].Value + values.GetValueOrDefault(m.Groups["key"].Value.Trim(' ', '='), "") : m.Value);
    }

    static string? Check(string name, string text)
    {
        switch (Path.GetExtension(name).ToLowerInvariant())
        {
            case ".json":
                try { using var _ = JsonDocument.Parse(text); }
                catch (JsonException e) { return $"Saved, but line {e.LineNumber + 1} has a mistake, so the server may not be able to read this file."; }
                break;
            case ".yml" or ".yaml":
                var line = Array.FindIndex(text.Split('\n'), l => l.TrimStart(' ').StartsWith('\t'));
                if (line >= 0) return $"Saved, but line {line + 1} starts with a tab. These files only allow spaces there, so the plugin may not be able to read it.";
                break;
        }
        return null;
    }
}

/// <summary>Text with the format it was stored in, so saving changes nothing but the text itself.</summary>
public sealed class TextFile
{
    static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Always uses \n between lines.</summary>
    public string Text { get; }
    readonly bool _latin1, _mark, _windowsLines;

    TextFile(string text, bool latin1, bool mark)
    {
        var lines = text.Count(c => c == '\n');
        _windowsLines = lines > 0 && text.Split("\r\n").Length - 1 > lines / 2;
        (Text, _latin1, _mark) = (text.Replace("\r\n", "\n"), latin1, mark);
    }

    public static TextFile? Read(byte[] bytes)
    {
        if (bytes.AsSpan().Contains((byte)0)) return null;
        var mark = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble);
        try { return new(Strict.GetString(bytes, mark ? 3 : 0, bytes.Length - (mark ? 3 : 0)), false, mark); }
        catch (DecoderFallbackException) { return new(Encoding.Latin1.GetString(bytes), true, false); }
    }

    /// <summary>Returns null if the file's format can't hold the text.</summary>
    public byte[]? Write(string text)
    {
        if (_windowsLines) text = text.Replace("\n", "\r\n");
        if (_latin1) return text.All(c => c < 256) ? Encoding.Latin1.GetBytes(text) : null;
        return _mark ? [.. Encoding.UTF8.Preamble, .. Strict.GetBytes(text)] : Strict.GetBytes(text);
    }
}
