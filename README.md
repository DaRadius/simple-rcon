# Simple RCON

A simple and easy to use control panel for Minecraft servers you host on your own PC.
It is one `.exe`. Double-click it and the panel opens in your browser.

> Early version. It runs on Windows, is built for Paper servers, and is only reachable from the PC it runs on.

## What it does now

- **Several servers in one place.** Switch between them from the sidebar and see which are running.
- **New servers:** download Paper and set one up in a minute, or copy a server you have, with its own ports and password.
- **Start, stop and restart**, with no server window left open. Servers keep running when you close the panel, and the panel finds them again when you reopen it. It also finds servers you started another way, such as with `start.bat`.
- **Live console** with colours for warnings, errors and chat, filters, search, and command history (Up and Down).
- **Plugins by drag and drop.** Updates wait for the next restart if the server is running, and old versions are kept.
- **Files:** browse, edit, upload and download, with earlier versions to go back to and passwords kept off the screen.
- **Players:** see who is online, kick, and manage the whitelist and operators.
- **Scenes** for filming: freeze a cast, hide name tags, set time and weather, and put everyone back in their spots for another take.
- **Backups:** back up while players are online, name archives to keep, and restore with an automatic copy of what you replace.
- **Schedules:** restarts with countdown warnings, backups and commands, daily, on chosen days or every few hours.
- **Overview** with players, CPU, memory, ports, an hour of TPS, saves and the last backup. **Save now** is one click.
- **Crash restarts**, unless the server fails within its first minute.

## Planned

Accounts for trusted friends.

## Getting started

1. Download `SimpleRCON.exe` from the [Releases page](../../releases).
2. Put it in its own folder and run it. It isn't signed, so Windows may say the publisher is unknown. Choose **More info**, then **Run anyway**.
3. Choose **Add server**. Make a new server, copy one, or add a folder you already have.

You need the Java version your server asks for (Java 25 for Paper 26.x). Nothing else has to be installed. New servers are downloaded from [PaperMC](https://papermc.io).

The panel controls servers through RCON. New servers have it set up already. If it is off, choose **Set up RCON** in the server's settings, which turns it on with a random password.

**Never forward the panel's port or the RCON port on your router.** RCON is not encrypted, and the panel has no accounts yet.

### Options

| Option | Meaning |
| --- | --- |
| `--port 8080` | Port for the panel. The next free one is used if it is taken. |
| `--data <folder>` | Where the panel keeps its list of servers. The default is `%APPDATA%\SimpleRCON`. |
| `--no-browser` | Don't open the browser. |

## How it works

ASP.NET Core (.NET 10) with a plain JavaScript front end built into the program.

| Folder | Contents |
| --- | --- |
| `src/SimpleRcon/Minecraft` | RCON client, log reader, `server.properties`, finding Java |
| `src/SimpleRcon/Servers` | Starting, stopping and watching servers, their plugins and their files |
| `src/SimpleRcon/Web` | The API, the live event stream, and the check that only this PC can connect |
| `src/SimpleRcon/wwwroot` | The pages |
| `tests` | Unit tests, and a smoke test that runs the finished program against a stand-in server |

Some choices worth knowing about:

- The console reads `logs/latest.log` instead of the server's output, so a server doesn't depend on the panel staying open.
- Ports and the RCON password are read from the server's own files and never copied into the panel's settings.
- Requests are checked for where they come from, because any website open in your browser can try to reach `localhost`.

## Building it yourself

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download). The smoke test also needs Node 20+ and a JDK.

```
dotnet test
dotnet publish src/SimpleRcon -c Release -r win-x64 -o publish
node tests/smoke/smoke.mjs publish/SimpleRCON.exe
```

## Licence

[MIT](LICENSE). Not affiliated with Mojang or Microsoft.
