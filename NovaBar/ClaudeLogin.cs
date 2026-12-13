using System.Diagnostics;

namespace NovaBar;

/// <summary>
/// Keeps the Claude login that the usage meter reads alive, without Claude Code or Claude Desktop being open.
///
/// The login is Claude Code's: an access token that lasts a few hours plus a refresh token that renews it.
/// Claude Code renews it under a lock file and replaces the refresh token each time, so NovaBar must never
/// renew or write it itself: doing that alongside Claude Code could sign you out. Instead it asks Claude Code
/// to do it, with a command that sends no prompt and so spends none of your usage.
///
/// Before it lists its MCP servers, <c>claude mcp get</c> loads your claude.ai connectors, and Claude Code
/// renews an expired login first to do that. Asking for a server name that doesn't exist makes it stop right
/// there: it connects to nothing, starts no server and exits in a second or two. The command runs hidden.
/// </summary>
internal static class ClaudeLogin
{
    public enum Renewal { Renewed, StillExpired, NoClaudeCode, Failed }

    /// <summary>The name that is looked up. Nothing by that name exists, so nothing is ever started.</summary>
    const string ProbeName = "novabar-login-check";

    static string? s_claude;

    /// <summary>
    /// Finds Claude Code's command-line program: the standalone install, then PATH (including npm's shim),
    /// then the copy bundled inside the Claude Code editor extension (VS Code, Cursor, Windsurf).
    /// </summary>
    public static string? FindClaude()
    {
        if (s_claude != null && File.Exists(s_claude)) return s_claude;
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var candidates = new List<string> { Path.Combine(home, ".local", "bin", "claude.exe") };
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                candidates.Add(Path.Combine(dir, "claude.exe"));
                candidates.Add(Path.Combine(dir, "claude.cmd"));
            }
            catch (ArgumentException) { } // a malformed PATH entry
        }
        candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm", "claude.cmd"));
        foreach (var editor in new[] { ".vscode", ".vscode-insiders", ".cursor", ".windsurf" })
        {
            try
            {
                string ext = Path.Combine(home, editor, "extensions");
                if (!Directory.Exists(ext)) continue;
                candidates.AddRange(new DirectoryInfo(ext).GetDirectories("anthropic.claude-code-*")
                    .OrderByDescending(d => d.LastWriteTimeUtc)
                    .Select(d => Path.Combine(d.FullName, "resources", "native-binary", "claude.exe")));
            }
            catch (Exception ex) { App.Log("claude find: " + ex.Message); }
        }
        return s_claude = candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>
    /// Asks Claude Code to renew its expired login, then checks whether it did. Takes a second or two.
    /// </summary>
    public static async Task<Renewal> RenewAsync(string? overrideDir)
    {
        string? claude = FindClaude();
        if (claude == null) return Renewal.NoClaudeCode;
        var sw = Stopwatch.StartNew();
        int? exit = await RunHiddenAsync(claude, $"mcp get {ProbeName}", overrideDir, TimeSpan.FromSeconds(45));
        var (state, _, expires) = await ClaudeUsage.ReadLoginAsync(overrideDir);
        // never log the token: only whether it worked
        App.Log($"claude login renew: exit={exit?.ToString() ?? "timeout"} {sw.ElapsedMilliseconds} ms → {state}" +
                (expires is { } x ? $" (valid until {x.LocalDateTime:HH:mm})" : ""));
        if (state == ClaudeUsage.LoginState.Valid) return Renewal.Renewed;
        return exit == null ? Renewal.Failed : Renewal.StillExpired;
    }

    /// <summary>
    /// Opens a console window running <c>claude auth login</c> (it opens the browser to sign in), for when the
    /// login can't be renewed any more. Completes when that window closes. False if it couldn't start.
    /// </summary>
    public static async Task<bool> SignInAsync(string? overrideDir)
    {
        string? claude = FindClaude();
        if (claude == null) return false;
        try
        {
            // cmd keeps the window open only if signing in failed, so the reason stays readable
            var psi = new ProcessStartInfo("cmd.exe", $"/d /s /c \"title Sign in to Claude & \"{claude}\" auth login || pause\"")
            {
                UseShellExecute = false,
                CreateNoWindow = false,
                WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            };
            ApplyEnv(psi, overrideDir);
            using var p = Process.Start(psi);
            if (p == null) return false;
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(15));
            try { await p.WaitForExitAsync(cts.Token); } catch (OperationCanceledException) { }
            return true;
        }
        catch (Exception ex)
        {
            App.Log("claude sign-in: " + ex.Message);
            return false;
        }
    }

    static void ApplyEnv(ProcessStartInfo psi, string? overrideDir)
    {
        if (!string.IsNullOrWhiteSpace(overrideDir)) psi.Environment["CLAUDE_CONFIG_DIR"] = ClaudeUsage.ConfigDir(overrideDir);
    }

    /// <summary>Runs Claude Code with no window and no input; kills it if it takes longer than the timeout.</summary>
    static async Task<int?> RunHiddenAsync(string claude, string args, string? overrideDir, TimeSpan timeout)
    {
        bool shim = claude.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase);
        var psi = shim
            ? new ProcessStartInfo("cmd.exe", $"/d /s /c \"\"{claude}\" {args}\"")
            : new ProcessStartInfo(claude, args);
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.RedirectStandardInput = true;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        // a neutral folder, so no project's .mcp.json or settings are involved
        psi.WorkingDirectory = Path.GetTempPath();
        ApplyEnv(psi, overrideDir);
        // These would stop Claude Code from loading the claude.ai connectors, and so from renewing the login.
        // They change only this one hidden run, not your setup.
        psi.Environment.Remove("ENABLE_CLAUDEAI_MCP_SERVERS");
        psi.Environment.Remove("ANTHROPIC_API_KEY");
        psi.Environment["DISABLE_AUTOUPDATER"] = "1";
        try
        {
            using var p = Process.Start(psi);
            if (p == null) return null;
            try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
            p.StandardInput.Close();
            var drainOut = p.StandardOutput.ReadToEndAsync();
            var drainErr = p.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(timeout);
            try { await p.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException)
            {
                try { p.Kill(entireProcessTree: true); } catch { }
                return null;
            }
            await Task.WhenAll(drainOut, drainErr);
            return p.ExitCode;
        }
        catch (Exception ex)
        {
            App.Log("claude run: " + ex.Message);
            return null;
        }
    }
}
