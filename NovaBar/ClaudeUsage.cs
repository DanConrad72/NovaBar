using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace NovaBar;

internal static class Net
{
    static HttpClient? _http;
    /// <summary>One shared client, created only when something actually needs the network.</summary>
    public static HttpClient Http => _http ??= new HttpClient(new SocketsHttpHandler
    {
        // requests happen every few minutes: don't keep idle connections (and their buffers) around
        PooledConnectionIdleTimeout = TimeSpan.FromSeconds(20),
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
    })
    { Timeout = TimeSpan.FromSeconds(15) };
}

internal sealed record UsageWindow(double Percent, DateTime? ResetsAt);

internal sealed record UsageResult(UsageWindow? Session, UsageWindow? Weekly, string? Error)
{
    public DateTime FetchedAt { get; } = DateTime.Now;
}

/// <summary>
/// Reads your Claude plan limits (5-hour session + weekly) — the same numbers Claude Code's /usage shows.
/// Uses the login Claude Code already saved on this PC; the token is only ever sent to api.anthropic.com.
/// Never refreshes or rewrites the token (that stays Claude Code's job).
/// </summary>
internal static class ClaudeUsage
{
    const string Endpoint = "https://api.anthropic.com/api/oauth/usage";

    public static string CredentialsPath(string? overrideDir)
    {
        string dir = !string.IsNullOrWhiteSpace(overrideDir) ? Environment.ExpandEnvironmentVariables(overrideDir)
            : Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } env ? env
            : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
        return System.IO.Path.Combine(dir, ".credentials.json");
    }

    public static async Task<UsageResult> FetchAsync(string? overrideDir)
    {
        string file = CredentialsPath(overrideDir);
        if (!File.Exists(file)) return new(null, null, "Sign in to Claude Code first");

        string? token;
        long expiresAt = 0;
        try
        {
            using var creds = JsonDocument.Parse(await File.ReadAllTextAsync(file));
            if (!creds.RootElement.TryGetProperty("claudeAiOauth", out var oauth))
                return new(null, null, "Claude Code isn't using a Claude.ai login");
            token = oauth.TryGetProperty("accessToken", out var t) ? t.GetString() : null;
            if (oauth.TryGetProperty("expiresAt", out var e) && e.ValueKind == JsonValueKind.Number) expiresAt = e.GetInt64();
        }
        catch (Exception ex)
        {
            App.Log("claude creds: " + ex.Message);
            return new(null, null, "Couldn't read Claude Code login");
        }
        if (string.IsNullOrEmpty(token)) return new(null, null, "Sign in to Claude Code first");
        if (expiresAt > 0 && DateTimeOffset.FromUnixTimeMilliseconds(expiresAt) < DateTimeOffset.UtcNow)
            return new(null, null, "Login expired · open Claude Code");

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, Endpoint);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            req.Headers.TryAddWithoutValidation("anthropic-beta", "oauth-2025-04-20");
            req.Headers.TryAddWithoutValidation("User-Agent", "NovaBar/1.0");
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            using var res = await Net.Http.SendAsync(req);
            if (res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return new(null, null, "Login expired · open Claude Code");
            if (res.StatusCode == HttpStatusCode.TooManyRequests)
                return new(null, null, "Rate-limited · will retry");
            if (!res.IsSuccessStatusCode)
                return new(null, null, $"Usage unavailable ({(int)res.StatusCode})");

            await using var s = await res.Content.ReadAsStreamAsync();
            using var doc = await JsonDocument.ParseAsync(s);
            var root = doc.RootElement;
            var session = Window(root, "five_hour");
            var weekly = Window(root, "seven_day");
            if (session == null && weekly == null) return new(null, null, "No usage data returned");
            return new(session, weekly, null);
        }
        catch (TaskCanceledException) { return new(null, null, "Anthropic didn't respond"); }
        catch (HttpRequestException) { return new(null, null, "Offline"); }
        catch (Exception ex)
        {
            App.Log("claude usage: " + ex);
            return new(null, null, "Usage unavailable");
        }
    }

    static UsageWindow? Window(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var w) || w.ValueKind != JsonValueKind.Object) return null;
        double pct = 0;
        if (w.TryGetProperty("utilization", out var u) && u.ValueKind == JsonValueKind.Number) pct = u.GetDouble();
        DateTime? reset = null;
        if (w.TryGetProperty("resets_at", out var r) && r.ValueKind == JsonValueKind.String &&
            DateTimeOffset.TryParse(r.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
            reset = dto.LocalDateTime;
        return new UsageWindow(Math.Clamp(pct, 0, 100), reset);
    }
}
