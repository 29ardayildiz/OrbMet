using System.Text;
using System.Text.Json;

namespace OrbMet.Core.Providers.Claude;

/// <summary>
/// The parts of a status-line payload that describe the session rather than
/// the account: how full the context window is, and the model with its
/// effort, fast and thinking settings. Read only to print OrbMet's own line,
/// never stored, and kept apart from the usage parser so an unexpected field
/// here can never cost a capture. Context fullness is not quota and is never
/// turned into one.
/// </summary>
internal sealed record ClaudeSessionInfo(double? ContextPercent, string? Model, string? Effort, bool Fast, bool Thinking)
{
    private const int MaxModelLength = 24;

    /// <summary>What the payload says about the session; nothing for unreadable JSON.</summary>
    public static ClaudeSessionInfo? Read(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            return new ClaudeSessionInfo(
                Percent(Child(root, "context_window"), "used_percentage"),
                ModelName(Text(Child(root, "model"), "display_name")),
                Word(Text(Child(root, "effort"), "level")),
                Flag(root, "fast_mode"),
                Flag(Child(root, "thinking"), "enabled"));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>"Claude Opus 5.5 (1M context)" is "Opus 5.5": the line stays short.</summary>
    private static string? ModelName(string? displayName)
    {
        if (displayName is null)
        {
            return null;
        }

        var name = displayName.Trim();
        if (name.StartsWith("Claude ", StringComparison.OrdinalIgnoreCase))
        {
            name = name["Claude ".Length..];
        }

        var bracket = name.IndexOf('(');
        if (bracket > 0)
        {
            name = name[..bracket];
        }

        // Nothing that could steer the terminal reaches it.
        var clean = new StringBuilder();
        foreach (var character in name.Trim())
        {
            if (!char.IsControl(character))
            {
                clean.Append(character);
            }
        }

        var text = clean.ToString().Trim();
        if (text.Length > MaxModelLength)
        {
            text = text[..MaxModelLength].TrimEnd();
        }

        return text.Length > 0 ? text : null;
    }

    /// <summary>An effort level such as "high" or "xhigh"; anything else is left out.</summary>
    private static string? Word(string? text) =>
        text is { Length: > 0 and <= 10 } && text.All(char.IsAsciiLetter) ? text.ToLowerInvariant() : null;

    private static double? Percent(JsonElement? element, string name) =>
        element is { } parent &&
        parent.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.Number &&
        value.GetDouble() is var percent &&
        double.IsFinite(percent) && percent >= 0
            ? percent
            : null;

    private static bool Flag(JsonElement? element, string name) =>
        element is { } parent && parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static string? Text(JsonElement? element, string name) =>
        element is { } parent &&
        parent.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String &&
        value.GetString() is { Length: > 0 } text
            ? text
            : null;

    private static JsonElement? Child(JsonElement element, string name) =>
        element.TryGetProperty(name, out var child) && child.ValueKind == JsonValueKind.Object ? child : null;
}
