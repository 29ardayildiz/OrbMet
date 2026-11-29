using System.Globalization;

namespace OrbMet.Core.Providers.Claude;

/// <summary>
/// The short line OrbMet prints when it owns the status line outright: the
/// limits, then how full the context window is, then the model with its
/// settings, as in "5h 40%  ·  7d 52%  ·  ctx 34%  ·  Opus 5.5 high think".
/// Anything the payload leaves out is left out of the line.
/// </summary>
internal static class DefaultStatusLine
{
    private const string Separator = "  ·  ";

    public static string Build(ClaudeCaptureRecord? record, ClaudeSessionInfo? session = null)
    {
        var parts = new List<string>();
        foreach (var window in record?.Windows ?? Array.Empty<ClaudeCaptureWindow>())
        {
            var label = window.Key switch
            {
                "five_hour" => "5h",
                "seven_day" => "7d",
                "spend_limit" => "spend",
                _ => null,
            };

            if (label is null || window.UsedPercent is not { } percent)
            {
                continue;
            }

            parts.Add($"{label} {Percent(percent)}");
        }

        if (session?.ContextPercent is { } context)
        {
            parts.Add($"ctx {Percent(context)}");
        }

        if (session is not null)
        {
            var model = new[] { session.Model, session.Effort, session.Fast ? "fast" : null, session.Thinking ? "think" : null }
                .Where(part => part is not null);
            var text = string.Join(" ", model);
            if (text.Length > 0)
            {
                parts.Add(text);
            }
        }

        return parts.Count == 0 ? "OrbMet" : string.Join(Separator, parts);
    }

    private static string Percent(double value) => $"{value.ToString("0", CultureInfo.InvariantCulture)}%";
}
