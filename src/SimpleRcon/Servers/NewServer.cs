using System.Security.Cryptography;
using SimpleRcon.Minecraft;

namespace SimpleRcon.Servers;

/// <param name="From">The server to copy. Null makes a fresh Paper server.</param>
public sealed record NewServerRequest(
    string? Name, string? Folder, int MemoryMb,
    string? From, bool Worlds,
    string? Version, string? GameMode, string? Difficulty, bool Whitelist, bool AcceptEula);

/// <summary>A server being made, or the last one that was, for the page.</summary>
public sealed record CreationStatus(
    long Id, string Name, bool Copy, bool Done, bool Ok, string Phase, int? Percent, string? Problem, string? ServerId, string[] Notes);

/// <summary>The first settings of a server the panel makes. Paper fills in everything else when it starts.</summary>
public static class NewServer
{
    static readonly string[] GameModes = ["survival", "creative", "adventure"], Difficulties = ["peaceful", "easy", "normal", "hard"];

    public static string NewPassword() =>
        RandomNumberGenerator.GetString("ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789", 24);

    /// <summary>What makes one server different from another on the same PC.</summary>
    public static Dictionary<string, string> Identity(string name, Ports ports) => new()
    {
        ["motd"] = name,
        ["server-port"] = ports.Game.ToString(),
        ["query.port"] = ports.Game.ToString(),
        ["enable-rcon"] = "true",
        ["rcon.port"] = ports.Rcon.ToString(),
        ["rcon.password"] = NewPassword(),
        ["broadcast-rcon-to-ops"] = "false",
    };

    public static void Check(NewServerRequest r)
    {
        if (!r.AcceptEula) throw new UserError("A Minecraft server only runs if you accept the Minecraft EULA. Read it, then tick the box.");
        if (!GameModes.Contains(r.GameMode)) throw new UserError("Choose a game mode.");
        if (!Difficulties.Contains(r.Difficulty)) throw new UserError("Choose a difficulty.");
    }

    public static void WriteSettings(string folder, string name, NewServerRequest r, Ports ports)
    {
        File.WriteAllText(Path.Combine(folder, "eula.txt"),
            $"# Accepted in Simple RCON on {DateTime.Now:yyyy-MM-dd HH:mm}. https://aka.ms/MinecraftEULA{Environment.NewLine}eula=true{Environment.NewLine}");
        var whitelist = r.Whitelist ? "true" : "false";
        ServerProperties.Write(Path.Combine(folder, "server.properties"), new Dictionary<string, string>(Identity(name, ports))
        {
            ["gamemode"] = r.GameMode!,
            ["difficulty"] = r.Difficulty!,
            ["white-list"] = whitelist,
            ["enforce-whitelist"] = whitelist,
        });
    }
}
