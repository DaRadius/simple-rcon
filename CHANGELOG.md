# Changelog

## v0.5.0

Make new servers from the panel. Open the server list and choose **+ Add server**.

**New server**

- Pick a Minecraft version, and the panel downloads the newest stable Paper build and checks it.
- Choose the game mode, difficulty, memory and whitelist. You need to accept the Minecraft EULA first.
- Free ports are picked for you, and RCON is set up with its own random password.

**Copy a server**

- Makes a second server with the same plugins, settings, whitelist and operators, such as one for testing. The worlds are optional.
- The copy gets its own game, RCON and voice chat ports and its own password, so both can run at once.
- You can copy a server while people are playing on it. If it is offline, files it would have locked, such as LuckPerms permissions, are included too.
- Your own scripts and tools in the folder, such as `start.bat`, are left out, because they often point at the original.

You can watch the progress and cancel. If something goes wrong, no half-made server is left behind. **Add a folder** works as before.

To update, close the panel's black window, replace `SimpleRCON.exe` with the one below, and open it again. Your servers and settings stay as they are.

## v0.4.0

Look after players, and set up scenes for filming.

**Players**

- See who is online, and kick someone with a reason.
- Add and remove people on the whitelist, and turn it on or off.
- Choose who is an operator.

**Scenes**

- Pick a cast, then freeze or unfreeze them and hide or show their name tags together.
- Set the time and weather with one click, and lock them.
- Freeze the world, or clear everyone's chat.
- **Saved spots:** save where everyone stands, then put them back for the next take. Spots are kept in the server's scenes folder and included in backups.

**Also**

- Player names are now correct on servers where teams add a prefix to them.

To update, close the panel's black window, replace `SimpleRCON.exe` with the one below, and open it again. Your servers and settings stay as they are.

## v0.3.2

- **Choose where backups go.** On the Backups page, press Change to pick a folder, such as another drive. Backups made before stay where they are and are still listed. The default is still the server's own backups folder.
- **Browse buttons** open the normal Windows window to choose the backup folder, the Java path, or a server folder when you add one. Typing a path still works.
- **Hold to confirm** for Stop, Force stop, and deleting a backup, schedule or server. Hold the button (or Space) while it fills. Letting go early cancels it.
- Messages in the corner now slide in and fade out smoothly, and the others move up to fill the gap.

To update, close the panel's black window, replace `SimpleRCON.exe` with the one below, and open it again.

## v0.3.1

- **Fixed:** a backup could fail on a running server because of the LuckPerms database, which the server locks while it runs. Files like that are now left out and listed, and the backup carries on. Permissions are still saved, through a LuckPerms export.
- Messages in the corner stay for 5 seconds (8 for problems), with a line along the bottom showing how long is left. Pointing at one holds it, so you have time to read it.
- Backup buttons are now in the order Restore, Download, Delete. Delete is red, on backups and schedules, so it stands apart.

To update, close the panel's black window, replace `SimpleRCON.exe` with the one below, and open it again.

## v0.3.0

Back up, restore and schedule from the panel.

**Backups**

- **Back up now** while players are online. Saving pauses while the files are copied, then turns back on.
- **Archive** a backup with a name, such as "Before the finale". Archives are kept until you delete them.
- **Restore** a backup while the server is offline. Choose the world, plugin settings, or both. The server as it was is backed up first, so you can undo it.
- Download and delete backups.
- Works alongside the backup scripts from earlier: the same folder, names and log, and the two never run at once.

**Schedules**

- Restart, back up or run a command every day, on chosen days, or every few hours.
- Restarts can warn players in chat first, counting down from up to 30 minutes.
- Scheduled backups are skipped if nobody has played since the last one, and the newest 48 are kept.
- Each schedule shows its next time and what happened last time. You can run, pause or change it.
- Schedules use this PC's time zone, and only run while the panel is open.

**Also**

- Lists are easier to read on a phone.

To update, close the panel's black window, replace `SimpleRCON.exe` with the one below, and open it again. Your servers and settings stay as they are.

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
