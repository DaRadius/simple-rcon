using System.Text.Json;
using System.Text.RegularExpressions;
using SimpleRcon.Minecraft;

namespace SimpleRcon.Servers;

public sealed record OnlinePlayer(string Name, bool Op, bool Whitelisted);

public sealed record PlayersView(OnlinePlayer[] Online, bool WhitelistOn, string[] Whitelist, string[] Ops);

public sealed record CastMember(string Name, bool InCast, bool Frozen);

public sealed partial class ServerInstance
{
    const string CastTag = "cast", FrozenTag = "simple_rcon_frozen", CastTeam = "cast";

    /// <summary>
    /// The way of asking for the player list that this server understands. Paper keeps Minecraft's own
    /// commands under "minecraft:", even when a plugin replaces the short name with its own version.
    /// </summary>
    string? _listCommand;

    string Prefix => _listCommand?.StartsWith("minecraft:") == true ? "minecraft:" : "";

    async Task<PlayerList?> AskPlayersAsync()
    {
        // "uuids" makes the server give account names. Otherwise it adds team prefixes to them.
        foreach (var command in _listCommand is { } known ? [known] : new[] { "minecraft:list uuids", "list uuids", "list" })
            if (Replies.ParseList(await _rcon.SendAsync(command, CommandTimeout)) is { } players)
            {
                _listCommand = command;
                return players;
            }
        return null;
    }

    [GeneratedRegex(@"^\.?[A-Za-z0-9_]{1,16}\z")]
    private static partial Regex PlayerName(); // A dot at the start marks Bedrock players.

    public static bool IsPlayerName(string? name) => name is not null && PlayerName().IsMatch(name);

    static string CheckPlayer(string? name) =>
        IsPlayerName(name = name?.Trim()) ? name! : throw new UserError("Enter a Minecraft name: up to 16 letters, numbers and underscores.");

    // ------------------------------------------------------------------ whitelist, operators and kicking

    public PlayersView Players()
    {
        var whitelist = NamesIn("whitelist.json");
        var ops = NamesIn("ops.json");
        var on = ServerProperties.Read(_folder.PropertiesPath).GetValueOrDefault("white-list") == "true";
        return new([.. (_players?.Names ?? []).Order(StringComparer.OrdinalIgnoreCase).Select(n => new OnlinePlayer(n,
            ops.Contains(n, StringComparer.OrdinalIgnoreCase), whitelist.Contains(n, StringComparer.OrdinalIgnoreCase)))], on, whitelist, ops);
    }

    string[] NamesIn(string file)
    {
        try
        {
            using var stream = new FileStream(Path.Combine(_config.Folder, file), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var json = JsonDocument.Parse(stream);
            return [.. json.RootElement.EnumerateArray().Select(e => e.GetProperty("name").GetString()).OfType<string>().Order(StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException) { return []; }
    }

    /// <summary>Runs one of Minecraft's player commands and checks that it did what was asked.</summary>
    public async Task<string> PlayerActionAsync(string action, string? name, string? reason)
    {
        if (action is "whitelist-on" or "whitelist-off")
        {
            var on = action == "whitelist-on";
            await VanillaAsync($"whitelist {(on ? "on" : "off")}");
            return on ? "The whitelist is on" : "The whitelist is off. Anyone can join";
        }

        name = CheckPlayer(name);
        reason = Regex.Replace(reason ?? "", @"\s+", " ").Trim();
        if (reason.Length > 200) throw new UserError("Keep the reason under 200 characters.");
        var (command, expected, done) = action switch
        {
            "whitelist-add" => ($"whitelist add {name}", "Added ", $"{name} can now join"),
            "whitelist-remove" => ($"whitelist remove {name}", "Removed ", $"{name} was taken off the whitelist"),
            "op" => ($"op {name}", "Made ", $"{name} is now an operator"),
            "deop" => ($"deop {name}", "Made ", $"{name} is no longer an operator"),
            "kick" => ($"kick {name}{(reason.Length > 0 ? " " + reason : "")}", "Kicked ", $"Kicked {name}"),
            _ => throw new UserError("The panel doesn't know how to do that."),
        };
        var reply = await VanillaAsync(command);
        if (!reply.Contains(expected, StringComparison.OrdinalIgnoreCase))
            throw new UserError(reply.Contains("does not exist") ? $"There is no Minecraft account called {name}. Check the spelling."
                : reply.Contains("No player was found") ? $"{name} is not online any more."
                : reply.Length > 0 ? reply : "The server did not say whether that worked.");
        if (action == "kick") _nextStats = default; // Look at who is online straight away.
        return done;
    }

    // ------------------------------------------------------------------ the cast

    public async Task<object> SceneAsync() => new { cast = await CastAsync(), spots = new Spots(_config.Folder).List() };

    async Task<CastMember[]> CastAsync()
    {
        if (State != ServerState.Running) return [];
        var result = new List<CastMember>();
        foreach (var name in (_players?.Names ?? []).Where(IsPlayerName).Order(StringComparer.OrdinalIgnoreCase))
        {
            var tags = Replies.ParseTags(await VanillaAsync($"tag {name} list", quiet: true));
            result.Add(new(name, tags.Contains(CastTag), tags.Contains(FrozenTag)));
        }
        return [.. result];
    }

    /// <summary>Adds or removes players. Someone who leaves the cast is also unfrozen and gets their name tag back.</summary>
    public async Task SetCastAsync(string[] names, bool inCast)
    {
        foreach (var name in names.Select(CheckPlayer).ToArray())
        {
            // The server refuses a change that is already so, which is fine here.
            await VanillaAsync($"tag {name} {(inCast ? "add" : "remove")} {CastTag}");
            if (inCast) await VanillaAsync($"execute if entity @a[team={CastTeam}] run team join {CastTeam} {name}");
            else
            {
                await UnfreezeAsync($"name={name},tag={FrozenTag}");
                await VanillaAsync($"team leave @a[name={name},team={CastTeam}]");
            }
        }
    }

    async Task UnfreezeAsync(string who)
    {
        await SetMovementAsync(who, "0.1", "0.42"); // What a player normally has.
        await VanillaAsync($"tag @a[{who}] remove {FrozenTag}");
    }

    async Task SetMovementAsync(string who, string speed, string jump)
    {
        Understood(await VanillaAsync($"execute as @a[{who}] run attribute @s minecraft:movement_speed base set {speed}"), "attribute");
        Understood(await VanillaAsync($"execute as @a[{who}] run attribute @s minecraft:jump_strength base set {jump}"), "attribute");
    }

    async Task<int> NeedCastAsync()
    {
        var count = (await CastAsync()).Count(c => c.InCast);
        return count > 0 ? count : throw new UserError("Nobody online is in the cast. Choose who is in it first.");
    }

    static string People(int count) => count == 1 ? "1 player" : $"{count} players";

    public async Task<string> SceneActionAsync(string action)
    {
        switch (action)
        {
            case "morning": return await SimpleAsync("time set 1000", "It is morning");
            case "noon": return await SimpleAsync("time set 6000", "It is noon");
            case "sunset": return await SimpleAsync("time set 12500", "The sun is setting");
            case "midnight": return await SimpleAsync("time set 18000", "It is midnight");
            case "lock-time": return await RuleAsync("advance_time", "doDaylightCycle", false, "The time stays as it is");
            case "unlock-time": return await RuleAsync("advance_time", "doDaylightCycle", true, "Time passes again");
            case "clear": return await SimpleAsync("weather clear", "The sky is clear");
            case "rain": return await SimpleAsync("weather rain", "It is raining");
            case "thunder": return await SimpleAsync("weather thunder", "There is a thunderstorm");
            case "lock-weather": return await RuleAsync("advance_weather", "doWeatherCycle", false, "The weather stays as it is");
            case "unlock-weather": return await RuleAsync("advance_weather", "doWeatherCycle", true, "The weather changes again");
            case "freeze-world": return await SimpleAsync("tick freeze", "The world is frozen. Players can still move");
            case "unfreeze-world": return await SimpleAsync("tick unfreeze", "The world is moving again");

            case "freeze-cast":
            {
                var count = await NeedCastAsync();
                await VanillaAsync($"tag @a[tag={CastTag}] add {FrozenTag}");
                await SetMovementAsync($"tag={CastTag}", "0", "0");
                return $"Froze {People(count)}";
            }
            case "unfreeze-cast":
                // Both, so it also frees anyone frozen with the PowerShell console, which doesn't mark them.
                await UnfreezeAsync($"tag={FrozenTag}");
                await UnfreezeAsync($"tag={CastTag}");
                return "The cast can move again";

            case "hide-tags":
            {
                var count = await NeedCastAsync();
                await VanillaAsync($"team add {CastTeam}"); // Refused if it exists, which is fine.
                Understood(await VanillaAsync($"team modify {CastTeam} nametagVisibility never"), "team");
                await VanillaAsync($"team join {CastTeam} @a[tag={CastTag}]");
                await RuleAsync("locator_bar", "locatorBar", false, "");
                return $"Hid the name tags of {People(count)}, and the locator bar";
            }
            case "show-tags":
                await VanillaAsync($"team empty {CastTeam}");
                await RuleAsync("locator_bar", "locatorBar", true, "");
                return "Name tags and the locator bar are back";

            case "clear-chat":
                await VanillaAsync($"tellraw @a \"{string.Concat(Enumerable.Repeat("\\n", 100))}\"", quiet: true);
                Log.Add("command", "Cleared the chat");
                return "Cleared the chat for everyone";

            default: throw new UserError("The panel doesn't know how to do that.");
        }
    }

    async Task<string> SimpleAsync(string command, string done)
    {
        Understood(await VanillaAsync(command), command);
        return done;
    }

    /// <summary>Sets a game rule. Newer versions of Minecraft renamed them all, so this tries both names.</summary>
    async Task<string> RuleAsync(string name, string oldName, bool value, string done)
    {
        var text = value ? "true" : "false";
        if (IsMistake(await VanillaAsync($"gamerule {name} {text}")))
            Understood(await VanillaAsync($"gamerule {oldName} {text}"), $"gamerule {name}");
        return done;
    }

    /// <summary>The server points at the part of a command it can't read.</summary>
    static bool IsMistake(string reply) => reply.Contains("<--[HERE]") || reply.StartsWith("Unknown command");

    static void Understood(string reply, string command)
    {
        if (IsMistake(reply)) throw new UserError($"This server doesn't know the command {command}. Its version of Minecraft may be too old for this.");
    }

    // ------------------------------------------------------------------ saved spots

    public async Task<string> SaveSpotsAsync(string label, bool replace)
    {
        var names = (await CurrentPlayersAsync()).Where(IsPlayerName).ToArray();
        if (names.Length == 0) throw new UserError("Nobody is online, so there is nothing to save.");
        var spots = new List<Spot>();
        foreach (var name in names)
        {
            Task<string> Data(string path) => VanillaAsync($"data get entity {name} {path}", quiet: true);
            if (Spots.FromReplies(name, await Data("Pos"), await Data("Rotation"), await Data("Dimension"), await Data("playerGameType")) is { } spot) spots.Add(spot);
        }
        if (spots.Count == 0) throw new UserError("The server did not say where the players are, so nothing was saved.");
        label = new Spots(_config.Folder).Save(label, [.. spots], replace);
        var missed = names.Except(spots.Select(s => s.Name)).ToArray();
        var text = $"Saved where {People(spots.Count)} stood as {label}{(missed.Length > 0 ? $", but not {string.Join(", ", missed)}" : "")}";
        Log.Add("command", text);
        return text;
    }

    public async Task<string> RestoreSpotsAsync(string file)
    {
        var (label, spots) = new Spots(_config.Folder).Load(file);
        var online = await CurrentPlayersAsync();
        var here = spots.Where(s => online.Contains(s.Name, StringComparer.OrdinalIgnoreCase)).ToArray();
        if (here.Length == 0) throw new UserError("None of the players in those spots are online.");
        foreach (var spot in here)
        {
            Understood(await VanillaAsync(spot.TeleportCommand), "tp");
            if (spot.Gamemode is not null) await VanillaAsync($"gamemode {spot.Gamemode} {spot.Name}");
        }
        var away = spots.Except(here).Select(s => s.Name).ToArray();
        return $"Put {People(here.Length)} back to {label}{(away.Length > 0 ? $". Not online: {string.Join(", ", away)}" : "")}";
    }

    public void DeleteSpots(string file) => new Spots(_config.Folder).Delete(file);

    async Task<string[]> CurrentPlayersAsync()
    {
        await ReadyAsync();
        return (await Answered(AskPlayersAsync))?.Names ?? [];
    }

    // ------------------------------------------------------------------ talking to the server

    async Task ReadyAsync()
    {
        if (State != ServerState.Running) throw new UserError($"{_config.Name} is not online.");
        await EnsureRconAsync();
    }

    /// <summary>Sends one of Minecraft's own commands, whatever plugins have done with the short name.</summary>
    async Task<string> VanillaAsync(string command, bool quiet = false)
    {
        await ReadyAsync();
        if (!quiet) Log.Add("command", "> " + command);
        var reply = (await Answered(() => _rcon.SendAsync(Prefix + command, CommandTimeout))).TrimEnd();
        if (!quiet && reply.Length > 0) Log.Add("reply", reply);
        return reply;
    }

    static async Task<T> Answered<T>(Func<Task<T>> ask)
    {
        try { return await ask(); }
        catch (Exception e) when (e is IOException or TimeoutException or System.Net.Sockets.SocketException)
        {
            throw new UserError("The server did not answer. It may be busy or restarting. Check the log before sending the command again, because it may have run.");
        }
    }
}
