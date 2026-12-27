using System.Net.NetworkInformation;
using SimpleRcon.Minecraft;

namespace SimpleRcon.Servers;

/// <summary>The ports a server needs to itself.</summary>
public sealed record Ports(int Game, int Rcon, int Voice)
{
    /// <summary>The first set that nothing uses, counting up from the usual ones: 25565, 25575 and 24454.</summary>
    public static Ports Choose(IReadOnlySet<int> taken)
    {
        for (var i = 0; i < 2000; i++)
        {
            var ports = new Ports(25565 + i, 25575 + i, 24454 + i);
            if (!taken.Contains(ports.Game) && !taken.Contains(ports.Rcon) && !taken.Contains(ports.Voice)) return ports;
        }
        throw new UserError("No free ports were found for a new server.");
    }

    /// <summary>Everything in use on this PC now, and what the given servers use when they are on.</summary>
    public static HashSet<int> Taken(IEnumerable<string> serverFolders)
    {
        var network = IPGlobalProperties.GetIPGlobalProperties();
        var taken = network.GetActiveTcpListeners().Concat(network.GetActiveUdpListeners()).Select(e => e.Port).ToHashSet();
        foreach (var folder in serverFolders)
            try
            {
                var server = new ServerFolder(folder).Read();
                taken.UnionWith([server.GamePort, server.RconPort]);
                if (server.VoicePort is { } voice) taken.Add(voice);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return taken;
    }
}
