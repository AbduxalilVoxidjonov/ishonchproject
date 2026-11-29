using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using IshonchDesktop.Models;

namespace IshonchDesktop.Shell;

/// <summary>
/// MCP: AI ilovasi (Claude Desktop va h.k.) «Ishonch.exe --mcp» ni ishga tushiradi; u stdin/stdout ni ishlab turgan Ishonch ga
/// nomlangan kanal (faqat shu Windows foydalanuvchisi) orqali ulaydi. Vositalar Ishonch ichida bajariladi (1C ulanishlari, parollar shu yerda).
/// </summary>
public static class McpPipe
{
    /// <summary>Kanal nomi: foydalanuvchi va ma'lumotlar papkasiga bog'liq (boshqa foydalanuvchi ulana olmaydi).</summary>
    public static string PipeName
    {
        get
        {
            var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Environment.UserDomainName + "|" + Environment.UserName + "|" + Paths.AppData.ToLowerInvariant())))[..16];
            return "Ishonch.Mcp." + id;
        }
    }

    // ---- server (Ishonch ichida) ----

    /// <summary>Ulanishlarni qabul qiladi; har qator — <paramref name="handle"/> ga (javob null bo'lsa yozilmaydi).</summary>
    public static async Task ServeAsync(Func<string, CancellationToken, Task<string?>> handle, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try
            {
                pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(ct);
            }
            catch (OperationCanceledException) { return; }
            catch (IOException e) { Log.Error("MCP kanali", e); await Task.Delay(5000, ct).ConfigureAwait(false); continue; }
            _ = Task.Run(() => ClientAsync(pipe, handle, ct), ct);
        }
    }

    static async Task ClientAsync(NamedPipeServerStream pipe, Func<string, CancellationToken, Task<string?>> handle, CancellationToken ct)
    {
        await using (pipe)
        {
            using var reader = new StreamReader(pipe, new UTF8Encoding(false));
            await using var writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true };
            var gate = new SemaphoreSlim(1, 1);
            try
            {
                string? line;
                while ((line = await reader.ReadLineAsync(ct)) is not null)
                {
                    if (line.Trim().Length == 0) continue;
                    var request = line;
                    // So'rovlar parallel bajariladi (uzun hisobot boshqasini to'smasin), javoblar navbat bilan yoziladi
                    _ = Task.Run(async () =>
                    {
                        string? reply;
                        try { reply = await handle(request, ct); }
                        catch (Exception e) { Log.Error("MCP so'rov", e); reply = null; }
                        if (reply is null) return;
                        await gate.WaitAsync(ct);
                        try { await writer.WriteLineAsync(reply.AsMemory(), ct); }
                        catch (IOException) { /* mijoz uzildi */ }
                        finally { gate.Release(); }
                    }, ct);
                }
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { }
        }
    }

    // ---- relay («Ishonch.exe --mcp») ----

    /// <summary>stdin/stdout ↔ kanal. Ishonch ishlamayotgan bo'lsa — ishga tushiradi va 25 s kutadi; bo'lmasa har so'rovga xato.</summary>
    public static async Task<int> RelayAsync()
    {
        var stdin = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        if (!await TryConnectAsync(pipe, TimeSpan.FromSeconds(2)))
        {
            try { Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true })?.Dispose(); } catch { /* ishga tushmadi */ }
            if (!await TryConnectAsync(pipe, TimeSpan.FromSeconds(25)))
            {
                // Ishonch ochilmadi: so'rovlarga tushunarli xato bilan javob
                string? l;
                while ((l = await stdin.ReadLineAsync()) is not null)
                {
                    try
                    {
                        if (JsonNode.Parse(l) is JsonObject o && o["id"] is { } id && o["method"] is not null)
                            await stdout.WriteLineAsync(new JsonObject
                            {
                                ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(),
                                ["error"] = new JsonObject { ["code"] = -32000, ["message"] = "Ishonch dasturi ishlamayapti — uni oching va qayta urinib ko'ring. 1C ga boshqa yo'l bilan ulanmang." },
                            }.ToJsonString());
                    }
                    catch (System.Text.Json.JsonException) { }
                }
                return 1;
            }
        }
        using var reader = new StreamReader(pipe, new UTF8Encoding(false));
        await using var writer = new StreamWriter(pipe, new UTF8Encoding(false)) { AutoFlush = true };
        var up = Task.Run(async () =>
        {
            string? l;
            while ((l = await stdin.ReadLineAsync()) is not null) await writer.WriteLineAsync(l);
        });
        var down = Task.Run(async () =>
        {
            string? l;
            while ((l = await reader.ReadLineAsync()) is not null) await stdout.WriteLineAsync(l);
        });
        await Task.WhenAny(up, down);
        return 0;
    }

    static async Task<bool> TryConnectAsync(NamedPipeClientStream pipe, TimeSpan timeout)
    {
        try { await pipe.ConnectAsync((int)timeout.TotalMilliseconds); return true; }
        catch (Exception e) when (e is TimeoutException or IOException) { return false; }
    }

    // ---- Claude Desktop sozlamasi ----

    /// <summary>Windows: %APPDATA%\Claude; macOS: ~/Library/Application Support/Claude.</summary>
    public static string ClaudeConfigPath => OperatingSystem.IsMacOS()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support", "Claude", "claude_desktop_config.json")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Claude", "claude_desktop_config.json");

    /// <summary>
    /// Claude Desktop sozlamasiga «ishonch» MCP serverini qo'shadi (boshqa yozuvlar o'zgarmaydi, avval zaxira nusxa olinadi).
    /// Claude Desktop qayta ishga tushirilishi kerak.
    /// </summary>
    public static string ConnectClaudeDesktop()
    {
        var path = ClaudeConfigPath;
        var dir = Path.GetDirectoryName(path)!;
        if (!Directory.Exists(dir)) throw new ShellException("Claude Desktop o'rnatilmagan (yoki hali bir marta ham ochilmagan): " + dir);
        JsonObject root;
        if (File.Exists(path))
        {
            var text = File.ReadAllText(path);
            try { root = JsonNode.Parse(text.Length == 0 ? "{}" : text) as JsonObject ?? new JsonObject(); }
            catch (System.Text.Json.JsonException) { throw new ShellException("Claude Desktop sozlama fayli buzilgan — o'zgartirilmadi: " + path); }
            File.Copy(path, path + ".ishonch-backup", overwrite: true);
        }
        else root = new JsonObject();
        if (root["mcpServers"] is not JsonObject servers) root["mcpServers"] = servers = new JsonObject();
        servers["ishonch"] = new JsonObject { ["command"] = Environment.ProcessPath, ["args"] = new JsonArray("--mcp") };
        File.WriteAllText(path, root.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        Log.Write("Claude Desktop ga MCP ulandi: " + path);
        return "Claude Desktop ga qo'shildi. Claude Desktop ni to'liq yopib (" + (OperatingSystem.IsMacOS() ? "Cmd+Q" : "tray'dan ham") + ") qayta oching — «ishonch» vositalari paydo bo'ladi.";
    }

    /// <summary>Boshqa ilovalar uchun qo'lda qo'shiladigan sozlama (JSON).</summary>
    public static string ManualConfig => new JsonObject
    {
        ["mcpServers"] = new JsonObject { ["ishonch"] = new JsonObject { ["command"] = Environment.ProcessPath, ["args"] = new JsonArray("--mcp") } },
    }.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
}
