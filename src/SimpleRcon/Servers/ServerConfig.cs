namespace SimpleRcon.Servers;

/// <summary>
/// What the panel remembers about a server. Ports and the RCON password are not stored: they are
/// read from the server's own files, so the two can't disagree.
/// </summary>
public sealed record ServerConfig
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Folder { get; init; }
    public int MemoryMb { get; init; } = 4096;
    public string? JavaPath { get; init; }
    public bool AutoStart { get; init; }
    public bool RestartAfterCrash { get; init; } = true;

    /// <summary>The process the panel last started, so it can be found again after the panel restarts.</summary>
    public int? Pid { get; init; }
    public DateTime? PidStartedUtc { get; init; }

    public Schedule[] Schedules { get; init; } = [];

    /// <summary>Where backups go. Null means the backups folder inside the server folder.</summary>
    public string? BackupFolder { get; init; }
}
