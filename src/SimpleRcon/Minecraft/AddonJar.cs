using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace SimpleRcon.Minecraft;

/// <summary>What a plugin or mod jar says about itself.</summary>
public sealed record AddonJar(string Name, string? Version, string? Description)
{
    const int MaxDescriptionFile = 256 * 1024;

    /// <summary>Reads a jar, or explains why it can't go in the given folder ("plugins" or "mods").</summary>
    public static AddonJar Read(string path, string fileName, string kind)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var zip = new ZipArchive(file);
            var plugin = Text(zip, "paper-plugin.yml") ?? Text(zip, "plugin.yml");
            var fabric = Text(zip, "fabric.mod.json");

            if (kind == "plugins" && plugin is not null)
            {
                var values = TopLevel(plugin);
                if (values.TryGetValue("name", out var name) && name.Length > 0)
                    return new(name, values.GetValueOrDefault("version"), values.GetValueOrDefault("description"));
                throw new UserError($"{fileName} looks like a plugin, but its plugin.yml has no name. Try downloading it again.");
            }
            if (kind == "mods" && fabric is not null)
            {
                using var json = JsonDocument.Parse(fabric, new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                string? Value(string key) => json.RootElement.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                if ((Value("name") ?? Value("id")) is { } name) return new(name, Value("version"), Value("description"));
            }

            throw new UserError(kind == "mods"
                ? plugin is not null
                    ? $"{fileName} is a plugin for Paper servers, but this is a Fabric server."
                    : $"{fileName} is not a Fabric mod."
                : fabric is not null
                    ? $"{fileName} is a Fabric mod, but this server runs plugins. Mods like this go in the mods folder of your own game. Look for a Paper version instead."
                : zip.GetEntry("META-INF/mods.toml") is not null || zip.GetEntry("META-INF/neoforge.mods.toml") is not null
                    ? $"{fileName} is a Forge mod, but this server runs plugins. Look for a Paper version instead."
                : zip.GetEntry("velocity-plugin.json") is not null || zip.GetEntry("bungee.yml") is not null
                    ? $"{fileName} is for a proxy such as Velocity, not for a server. Look for the Paper version."
                : $"{fileName} is not a plugin. It has no plugin.yml inside.");
        }
        catch (Exception e) when (e is InvalidDataException or JsonException)
        {
            throw new UserError($"{fileName} is damaged or is not a real .jar file. Try downloading it again.");
        }
    }

    static string? Text(ZipArchive zip, string name)
    {
        if (zip.GetEntry(name) is not { } entry) return null;
        if (entry.Length > MaxDescriptionFile) throw new InvalidDataException();
        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>Reads simple "key: value" lines that aren't indented, which is all that's needed here.</summary>
    public static Dictionary<string, string> TopLevel(string yaml)
    {
        var result = new Dictionary<string, string>();
        foreach (var raw in yaml.Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.Length == 0 || char.IsWhiteSpace(line[0]) || line[0] is '#' or '-') continue;
            var at = line.IndexOf(':');
            if (at <= 0 || at + 1 < line.Length && line[at + 1] != ' ') continue;
            var value = line[(at + 1)..].Trim();
            if (value.Length > 1 && value[0] is '"' or '\'' && value.IndexOf(value[0], 1) is > 0 and var end) value = value[1..end];
            else if (value.IndexOf(" #", StringComparison.Ordinal) is >= 0 and var comment) value = value[..comment].TrimEnd();
            if (value is "" or "|" or ">" or "|-" or ">-") continue;
            result.TryAdd(line[..at].Trim('"', '\''), value);
        }
        return result;
    }
}
