namespace SimpleRcon.Servers;

/// <summary>Keeps requests from a page inside the server's folder.</summary>
public static class SafePath
{
    // Windows gives these a special meaning: a colon opens a hidden stream, and dots or spaces at the end vanish.
    static readonly char[] Forbidden = ['/', '\\', ':', '*', '?', '"', '<', '>', '|'];

    public static bool IsFileName(string name) =>
        name.Length is > 0 and <= 200 && name.IndexOfAny(Forbidden) < 0 && !name.Any(char.IsControl)
        && name[^1] is not ('.' or ' ') && !IsDevice(name);

    static bool IsDevice(string name)
    {
        var stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" || stem.Length == 4 && stem[..3] is "COM" or "LPT" && char.IsAsciiDigit(stem[^1]);
    }

    /// <summary>Turns "plugins/Essentials/config.yml" into a full path, refusing anything that leads out of the folder.</summary>
    public static string Resolve(string root, string relative)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var path = root;
        foreach (var part in relative.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (!IsFileName(part)) throw new UserError("That path can't be opened.");
            path = Path.Combine(path, part);
            // A link inside the folder can point anywhere, so follow it and check where it ends.
            var info = Directory.Exists(path) ? (FileSystemInfo)new DirectoryInfo(path) : new FileInfo(path);
            if (info.LinkTarget is not null && info.ResolveLinkTarget(returnFinalTarget: true) is var target
                && (target is null || !IsInside(root, target.FullName)))
                throw new UserError($"{part} is a link to somewhere outside the server folder, so it can't be opened here.");
        }
        return path;
    }

    static bool IsInside(string root, string path) =>
        Path.GetFullPath(path).StartsWith(root + Path.DirectorySeparatorChar,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
