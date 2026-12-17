using System.Text.Json;

namespace SimpleRcon.Servers;

/// <summary>The list of servers, kept in servers.json in the panel's own data folder.</summary>
public sealed class ServerStore
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    readonly object _lock = new();
    readonly string _path;
    List<ServerConfig> _servers;

    public bool IsNew { get; }
    public string DataFolder { get; }

    public ServerStore(string dataFolder)
    {
        Directory.CreateDirectory(dataFolder);
        DataFolder = dataFolder;
        _path = Path.Combine(dataFolder, "servers.json");
        IsNew = !File.Exists(_path);
        _servers = IsNew ? [] : JsonSerializer.Deserialize<List<ServerConfig>>(File.ReadAllText(_path), Json) ?? [];
    }

    public IReadOnlyList<ServerConfig> All { get { lock (_lock) return _servers; } }

    public void Save(ServerConfig server) => Change(list =>
    {
        var at = list.FindIndex(s => s.Id == server.Id);
        if (at < 0) list.Add(server); else list[at] = server;
    });

    public void Remove(string id) => Change(list => list.RemoveAll(s => s.Id == id));

    /// <summary>Writes the file even when the list is empty, so the first-run import happens once.</summary>
    public void Touch() => Change(_ => { });

    void Change(Action<List<ServerConfig>> change)
    {
        lock (_lock)
        {
            var next = _servers.ToList();
            change(next);
            // Write a new file and swap it in, so a crash half way can't lose the list.
            var temp = _path + ".new";
            File.WriteAllText(temp, JsonSerializer.Serialize(next, Json));
            File.Move(temp, _path, overwrite: true);
            _servers = next;
        }
    }
}
