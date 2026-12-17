# Changelog

## v0.2.1

- After a restart, the panel tells you what changed, such as "Updated PlayerKits2 from 1.24.2 to 1.25.1". The Plugins page keeps showing it until the next start.
- It also checks the server's log, and tells you if a new or updated plugin did not start.
- Fixed: on a slow PC, setting too much memory gave a vague message instead of the real reason.

To update, close the panel's black window, replace `SimpleRCON.exe` with the one below, and open it again. Your servers and settings stay as they are.

## v0.2.0

Manage plugins and files from the panel, and see when your world was saved.

**New**

- **Plugins:** drop `.jar` files on the page to install or update them. If the server is running, updates and removals wait for the next restart.
- **Nothing is deleted:** replaced and removed plugins go to a `_old` folder, and you can put them back.
- **Helpful warnings** when a file is a Fabric mod, is damaged, or is installed twice. Fabric servers get a Mods page instead.
- **Files:** browse the server folder, edit text files, upload and download.
- **Earlier versions:** the panel keeps a copy before it changes a file, so you can go back.
- **Passwords stay hidden** when you open `server.properties`, in case you are streaming.
- **Save now** button, plus how often the world saves by itself and when the last backup was made.

**Updating**

Close the panel's black window, replace `SimpleRCON.exe` with the one below, and open it again. Your servers and settings stay as they are.

**Good to know**

- Windows may say the publisher is unknown, because the program isn't signed.
- The panel still only works on the PC it runs on. Don't forward its port or the RCON port on your router.
- Backups and schedules are next.

## v0.1.0

The first version of Simple RCON, a control panel for Minecraft servers you host on your own PC.

**What you can do**

- Run several servers from one page, and see which are on.
- Start, stop and restart them, with no server window left open.
- Watch the live console, filter and search it, and send commands.
- See players, TPS, CPU and memory at a glance.
- Have a server start again by itself after a crash.

**How to use it**

1. Download `SimpleRCON.exe` below and run it. The panel opens in your browser.
2. Windows may say the publisher is unknown, because the program isn't signed. Choose **More info**, then **Run anyway**.
3. Choose **Add server** and paste the path of your server folder.

You need 64-bit Windows, a Paper server that is already set up, and the Java version it asks for.

**Good to know**

- This is an early version. Try it on a test server or make a backup first.
- The panel only works on the PC it runs on. Don't forward its port or the RCON port on your router.
- Plugins, files, backups, schedules and accounts are planned, but not included yet.
