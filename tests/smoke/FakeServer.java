import java.io.*;
import java.net.*;
import java.nio.channels.*;
import java.nio.file.*;
import java.nio.charset.StandardCharsets;
import java.time.LocalTime;
import java.time.format.DateTimeFormatter;
import java.util.Properties;
import java.util.jar.JarFile;

/** Stands in for a Paper server in the smoke test: same files, ports, log format and RCON behaviour. */
public class FakeServer {
    static PrintStream log;
    static final java.util.Map<String, java.util.TreeSet<String>> tags = new java.util.TreeMap<>(java.util.Map.of("Steve", new java.util.TreeSet<>(), "Alex", new java.util.TreeSet<>()));
    static final java.util.List<JarFile> plugins = new java.util.ArrayList<>();

    static synchronized void log(String thread, String level, String text) {
        log.println("[" + LocalTime.now().format(DateTimeFormatter.ofPattern("HH:mm:ss")) + "] [" + thread + "/" + level + "]: " + text);
    }

    public static void main(String[] args) throws Exception {
        Properties p = new Properties();
        try (Reader r = Files.newBufferedReader(Path.of("server.properties"))) { p.load(r); }

        Files.createDirectories(Path.of("logs"));
        Path latest = Path.of("logs/latest.log");
        if (Files.exists(latest)) Files.move(latest, Path.of("logs/old-" + System.nanoTime() + ".log"));
        log = new PrintStream(new FileOutputStream("logs/latest.log"), true, StandardCharsets.UTF_8);
        log("main", "INFO", "Fake server, memory " + Runtime.getRuntime().maxMemory() / 1048576 + " MB");

        // Kept open like the real one, which is what stops Windows from moving them.
        File[] jars = new File("plugins").listFiles((d, n) -> n.endsWith(".jar"));
        if (jars != null) for (File f : jars) {
            JarFile jar = new JarFile(f);
            plugins.add(jar);
            String yml = new String(jar.getInputStream(jar.getEntry("plugin.yml")).readAllBytes(), StandardCharsets.UTF_8);
            String name = yml.split("\n")[0].substring(6).trim(), version = yml.split("\n")[1].substring(9).trim();
            if (name.equals("Broken")) log("Server thread", "ERROR", "Could not load plugin '" + f.getName() + "' in folder 'plugins'");
            else log("Server thread", "INFO", "[" + name + "] Enabling " + name + " v" + version);
        }

        Path world = Path.of(p.getProperty("level-name", "world"));
        Files.createDirectories(world);
        FileChannel lock = FileChannel.open(world.resolve("session.lock"), StandardOpenOption.CREATE, StandardOpenOption.WRITE);
        lock.write(StandardCharsets.UTF_8.encode("\u2603"));
        if (lock.tryLock() == null) throw new IOException("The world is already locked");

        ServerSocket game = new ServerSocket(Integer.parseInt(p.getProperty("server-port")));
        Thread.sleep(1500);
        log("Server thread", "WARN", "This is a warning");
        log("Server thread", "ERROR", "This is an error");
        log.println("java.lang.IllegalStateException: example");
        log.println("\tat example.Plugin.run(Plugin.java:1)");
        log("Async Chat Thread - #1", "INFO", "<Steve> hello \u00e9\u2603");
        log("Server thread", "INFO", "Steve joined the game");
        ServerSocket rcon = null;
        if ("true".equals(p.getProperty("enable-rcon"))) {
            rcon = new ServerSocket(Integer.parseInt(p.getProperty("rcon.port")));
        }
        log("Server thread", "INFO", "Done (1.500s)! For help, type \"help\"");
        if (rcon == null) Thread.sleep(Long.MAX_VALUE);
        while (true) {
            Socket s = rcon.accept();
            new Thread(() -> { try (s) { serve(s, p.getProperty("rcon.password")); } catch (IOException e) { } }).start();
        }
    }

    static int int32(byte[] b, int at) {
        return (b[at] & 255) | (b[at + 1] & 255) << 8 | (b[at + 2] & 255) << 16 | (b[at + 3] & 255) << 24;
    }

    static void send(OutputStream out, int id, int type, String body) throws IOException {
        byte[] b = body.getBytes(StandardCharsets.UTF_8);
        byte[] d = new byte[14 + b.length];
        int[] head = { 10 + b.length, id, type };
        for (int i = 0; i < 3; i++) for (int k = 0; k < 4; k++) d[i * 4 + k] = (byte) (head[i] >> (8 * k));
        System.arraycopy(b, 0, d, 12, b.length);
        out.write(d);
    }

    static void reply(OutputStream out, int id, String text) throws IOException {
        do {
            int n = Math.min(4096, text.length());
            send(out, id, 0, text.substring(0, n));
            text = text.substring(n);
        } while (!text.isEmpty());
    }

    static void serve(Socket s, String password) throws IOException {
        InputStream in = s.getInputStream();
        OutputStream out = s.getOutputStream();
        boolean loggedIn = false;
        byte[] b = new byte[1460];
        while (true) {
            // Like the real one: one read is one packet, and anything that doesn't fit ends the connection.
            int n = in.read(b, 0, 1460);
            if (n < 14 || int32(b, 0) != n - 4) return;
            int id = int32(b, 4), type = int32(b, 8);
            String body = new String(b, 12, n - 14, StandardCharsets.UTF_8);
            if (type == 3) {
                loggedIn = body.equals(password);
                send(out, loggedIn ? id : -1, 2, "");
            } else if (type == 2 && loggedIn) {
                // Paper keeps Minecraft's own commands under this name too.
                if (body.startsWith("minecraft:")) body = body.substring(10);
                String answer = players(body);
                if (answer != null) { log("Server thread", "INFO", "ran: " + body); reply(out, id, answer); }
                else switch (body) {
                    case "list uuids" -> reply(out, id, "There are 2 of a max of 15 players online: Steve (8667ba71-b85a-4004-af54-457a9734eed7), Alex (ec561538-f3fd-461d-aff5-086b22154bce)");
                    case "list" -> reply(out, id, "There are \u00a7c2\u00a7r of a max of \u00a7c15\u00a7r players online: Steve, Alex");
                    case "tps" -> reply(out, id, "\u00a76TPS from last 1m, 5m, 15m: \u00a7a*20.0, \u00a7a19.8, \u00a7a19.5\n");
                    case "save-all", "save-all flush" -> { log("Server thread", "INFO", "ran: " + body); reply(out, id, "Saving the game (this may take a moment!)Saved the game"); }
                    case "lp export simple-rcon-backup" -> {
                        log("Server thread", "INFO", "ran: " + body);
                        Files.writeString(Path.of("plugins/LuckPerms/simple-rcon-backup.json.gz"), "permissions");
                        reply(out, id, "[LP] Exporting...");
                    }
                    case "long" -> reply(out, id, "x".repeat(4096) + "y".repeat(4096) + "z".repeat(500));
                    case "stop" -> {
                        reply(out, id, "Stopping the server");
                        log("Server thread", "INFO", "Stopping server");
                        exit(0);
                    }
                    case "crash" -> { log("Server thread", "ERROR", "Crashing"); exit(1); }
                    default -> { log("Server thread", "INFO", "ran: " + body); reply(out, id, "ok " + body); }
                }
            } else if (loggedIn) reply(out, id, "Unknown request " + Integer.toHexString(type));
            else send(out, -1, 2, "");
        }
    }

    /** Whitelist, operators, tags and positions, or null for any other command. */
    static String players(String command) throws IOException {
        String[] w = command.split(" ");
        switch (w[0]) {
            case "whitelist" -> {
                if (w.length < 3) return "Whitelist is now turned " + w[1];
                if (w[2].equals("Nobody_Here")) return "That player does not exist";
                return names("whitelist.json", w[2], w[1].equals("add")) ? (w[1].equals("add") ? "Added " + w[2] + " to the whitelist" : "Removed " + w[2] + " from the whitelist") : "Player is already whitelisted";
            }
            case "op", "deop" -> {
                boolean op = w[0].equals("op");
                return names("ops.json", w[1], op) ? "Made " + w[1] + (op ? " a server operator" : " no longer a server operator") : "Nothing changed. The player already is an operator";
            }
            case "kick" -> { return tags.containsKey(w[1]) ? "Kicked " + w[1] + ": " + command.substring(6 + w[1].length() - 1).trim() : "No player was found"; }
            case "tag" -> {
                if (w[2].equals("list")) {
                    var mine = tags.get(w[1]);
                    return mine == null ? "No entity was found" : mine.isEmpty() ? w[1] + " has no tags" : w[1] + " has " + mine.size() + " tags: " + String.join(", ", mine);
                }
                for (var player : tags.entrySet())
                    if (w[1].equals(player.getKey()) || w[1].startsWith("@a[") && matches(w[1], player.getKey(), player.getValue())) {
                        if (w[2].equals("add")) player.getValue().add(w[3]); else player.getValue().remove(w[3]);
                    }
                return "Changed tags";
            }
            case "gamerule" -> { return w[1].equals("locator_bar") ? "Incorrect argument for command\n...gamerule locator_bar<--[HERE]" : "Gamerule " + w[1] + " is now set to: " + w[2]; }
            case "data" -> {
                if (!tags.containsKey(w[3])) return "No entity was found";
                String value = switch (w[4]) {
                    case "Pos" -> w[3].equals("Steve") ? "[12.5d, 64.0d, -3.25d]" : "[0.0d, 70.0d, 1.0d]";
                    case "Rotation" -> "[90.0f, -10.5f]";
                    case "Dimension" -> "\"minecraft:overworld\"";
                    default -> "1";
                };
                return w[3] + " has the following entity data: " + value;
            }
            default -> { return null; }
        }
    }

    static boolean matches(String selector, String name, java.util.Set<String> has) {
        for (String part : selector.substring(3, selector.length() - 1).split(",")) {
            String value = part.substring(part.indexOf('=') + 1);
            if (part.startsWith("name=") ? !value.equals(name) : !has.contains(value)) return false;
        }
        return true;
    }

    /** Adds or removes a name in one of the server's lists. False if that changes nothing. */
    static synchronized boolean names(String file, String name, boolean add) throws IOException {
        var list = new java.util.TreeSet<String>();
        Path path = Path.of(file);
        if (Files.exists(path)) for (String part : Files.readString(path).split("\"name\":\"")) if (part.contains("\"}")) list.add(part.substring(0, part.indexOf('"')));
        if (!(add ? list.add(name) : list.remove(name))) return false;
        Files.writeString(path, list.stream().map(n -> "{\"uuid\":\"x\",\"name\":\"" + n + "\"}").collect(java.util.stream.Collectors.joining(",", "[", "]")));
        return true;
    }

    static void exit(int code) {
        new Thread(() -> {
            try { Thread.sleep(700); } catch (InterruptedException e) { }
            System.exit(code);
        }).start();
    }
}
