using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Media;

namespace UsageRings;

public enum LimitStyle { FiveHour, SevenDay, Extra, Model1, Model2 }

public record LimitInfo(string Label, double Percent, DateTimeOffset? ResetsAt, LimitStyle Style);

public record UsageSnapshot(List<LimitInfo> Limits, string? Plan, DateTimeOffset FetchedAt);

public class UsageException(string message, bool backoff = false) : Exception(message)
{
    public bool Backoff { get; } = backoff;
}

/// <summary>
/// Reads the OAuth token that Claude Code keeps in ~/.claude/.credentials.json and
/// calls Anthropic's /api/oauth/usage endpoint for the subscription limits.
/// The token is only read, never refreshed or rewritten, so Claude Code keeps sole ownership of it.
/// </summary>
public static class UsageClient
{
    const string UsageUrl = "https://api.anthropic.com/api/oauth/usage";
    const string BetaHeader = "oauth-2025-04-20";

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    static string CredentialsPath
    {
        get
        {
            var configDir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
            if (string.IsNullOrEmpty(configDir))
                configDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
            return Path.Combine(configDir, ".credentials.json");
        }
    }

    public static async Task<UsageSnapshot> FetchAsync()
    {
        var (token, plan, expiresAt) = ReadCredentials();
        if (expiresAt is { } exp && exp < DateTimeOffset.UtcNow)
            throw new UsageException("Login expired. Run Claude Code once to refresh it.");

        using var req = new HttpRequestMessage(HttpMethod.Get, UsageUrl);
        req.Headers.Add("Authorization", "Bearer " + token);
        req.Headers.Add("anthropic-beta", BetaHeader);
        req.Headers.Add("User-Agent", "UsageRings/1.0");

        using var resp = await Http.SendAsync(req);
        if (resp.StatusCode == HttpStatusCode.Unauthorized)
            throw new UsageException("Login rejected. Run Claude Code once to refresh it.");
        if (resp.StatusCode == (HttpStatusCode)429)
            throw new UsageException("Rate limited, will retry later.", backoff: true);
        if (!resp.IsSuccessStatusCode)
            throw new UsageException($"Server returned {(int)resp.StatusCode}.");

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        return new UsageSnapshot(Parse(doc.RootElement), plan, DateTimeOffset.Now);
    }

    static (string token, string? plan, DateTimeOffset? expiresAt) ReadCredentials()
    {
        var path = CredentialsPath;
        if (!File.Exists(path))
            throw new UsageException("No Claude Code login found. Sign in to Claude Code first.");

        string json;
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var sr = new StreamReader(fs))
            json = sr.ReadToEnd();

        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("claudeAiOauth", out var oauth) ||
            !oauth.TryGetProperty("accessToken", out var tok) || tok.GetString() is not { Length: > 0 } token)
            throw new UsageException("Claude Code is not signed in with a Claude subscription.");

        string? plan = oauth.TryGetProperty("subscriptionType", out var p) ? p.GetString() : null;
        DateTimeOffset? exp = oauth.TryGetProperty("expiresAt", out var e) && e.ValueKind == JsonValueKind.Number
            ? DateTimeOffset.FromUnixTimeMilliseconds(e.GetInt64()) : null;
        return (token, plan, exp);
    }

    static List<LimitInfo> Parse(JsonElement root)
    {
        var list = new List<LimitInfo>();

        if (Limit(root, "five_hour") is { } fh) list.Add(new("5-Hour", fh.pct, fh.reset, LimitStyle.FiveHour));
        if (Limit(root, "seven_day") is { } sd) list.Add(new("7-Day", sd.pct, sd.reset, LimitStyle.SevenDay));

        // Per-model weekly limits. Newer responses list them under "limits" with a model scope;
        // older ones use seven_day_opus / seven_day_sonnet.
        var models = new List<(string name, double pct, DateTimeOffset? reset)>();
        if (root.TryGetProperty("limits", out var limits) && limits.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in limits.EnumerateArray())
            {
                if (entry.TryGetProperty("scope", out var scope) && scope.ValueKind == JsonValueKind.Object &&
                    scope.TryGetProperty("model", out var model) && model.ValueKind == JsonValueKind.Object &&
                    model.TryGetProperty("display_name", out var dn) && dn.GetString() is { Length: > 0 } name &&
                    entry.TryGetProperty("percent", out var pc) && pc.ValueKind == JsonValueKind.Number)
                {
                    models.Add((name, pc.GetDouble(), Date(entry, "resets_at")));
                }
            }
        }
        if (models.Count == 0)
        {
            if (Limit(root, "seven_day_opus") is { } op) models.Add(("Opus", op.pct, op.reset));
            if (Limit(root, "seven_day_sonnet") is { } so) models.Add(("Sonnet", so.pct, so.reset));
        }
        for (int i = 0; i < models.Count; i++)
            list.Add(new(models[i].name, models[i].pct, models[i].reset, i % 2 == 0 ? LimitStyle.Model1 : LimitStyle.Model2));

        if (root.TryGetProperty("extra_usage", out var ex) && ex.ValueKind == JsonValueKind.Object &&
            ex.TryGetProperty("is_enabled", out var en) && en.ValueKind == JsonValueKind.True &&
            ex.TryGetProperty("utilization", out var ut) && ut.ValueKind == JsonValueKind.Number)
        {
            list.Add(new("Extra", ut.GetDouble(), null, LimitStyle.Extra));
        }

        return list;
    }

    static (double pct, DateTimeOffset? reset)? Limit(JsonElement root, string key)
    {
        if (!root.TryGetProperty(key, out var el) || el.ValueKind != JsonValueKind.Object) return null;
        if (!el.TryGetProperty("utilization", out var u) || u.ValueKind != JsonValueKind.Number) return null;
        return (u.GetDouble(), Date(el, "resets_at"));
    }

    static DateTimeOffset? Date(JsonElement el, string key) =>
        el.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String &&
        DateTimeOffset.TryParse(v.GetString(), out var d) ? d : null;

    /// <summary>Color ramps from the original app: low (&lt;70%), mid (&lt;90%), high.</summary>
    public static Color ColorFor(LimitStyle style, double pct)
    {
        string[] ramp = style switch
        {
            LimitStyle.FiveHour => ["#34C759", "#FF9500", "#FF3B30"],
            LimitStyle.SevenDay => ["#C084FC", "#B450F0", "#B41EA0"],
            LimitStyle.Extra => ["#FF9ECD", "#EC4899", "#D946EF"],
            LimitStyle.Model1 => ["#FFC864", "#FBBF24", "#FF6432"],
            _ => ["#64C8FF", "#007AFF", "#4F46E5"],
        };
        var hex = pct < 70 ? ramp[0] : pct < 90 ? ramp[1] : ramp[2];
        return (Color)ColorConverter.ConvertFromString(hex);
    }
}
