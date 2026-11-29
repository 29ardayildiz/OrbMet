using System.Text;
using System.Text.Json.Nodes;
using OrbMet.Core.Providers.Claude;

namespace OrbMet.Core.Tests;

public class ClaudeStatusLineRunnerTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 2, 12, 0, 0, TimeSpan.Zero);

    private const string Payload =
        "{\"session_id\":\"raw-session-secret\",\"cwd\":\"C:\\\\Users\\\\user\\\\secret\"," +
        "\"transcript_path\":\"C:\\\\Users\\\\user\\\\.claude\\\\transcript.jsonl\"," +
        "\"rate_limits\":{\"five_hour\":{\"used_percentage\":23,\"resets_at\":1738425600}," +
        "\"seven_day\":{\"used_percentage\":41,\"resets_at\":1738857600}}}";

    private static ClaudeStatusLineRunner BuildRunner(
        TempDirectory temp,
        IStatusLineChainRunner chain,
        out ClaudeIntegrationRecordStore integrationStore)
    {
        integrationStore = new ClaudeIntegrationRecordStore(
            temp.Combine("data", "integrations", "claude.json"));
        return new ClaudeStatusLineRunner(
            new ClaudeCaptureStore(temp.Combine("captures", "claude")),
            integrationStore,
            chain,
            () => Now,
            TimeSpan.FromSeconds(2));
    }

    private static async Task<string> RunAsync(ClaudeStatusLineRunner runner, string input)
    {
        using var output = new MemoryStream();
        await runner.RunAsync(Encoding.UTF8.GetBytes(input), output, CancellationToken.None);
        return Encoding.UTF8.GetString(output.ToArray());
    }

    private static void SetPreviousCommand(ClaudeIntegrationRecordStore store, string command) =>
        store.Write(new ClaudeIntegrationRecord
        {
            InstalledCommand = "\"C:\\OrbMet\\OrbMet.Capture.exe\" --statusline",
            HadPreviousStatusLine = true,
            PreviousStatusLine = JsonNode.Parse($"{{\"command\":{JsonValue.Create(command)!.ToJsonString()}}}"),
            InstalledAtUtc = Now,
        });

    [Fact]
    public async Task BanksTheUsageAndPrintsTheChainedOutput()
    {
        using var temp = new TempDirectory();
        var chain = new FakeChainRunner { Result = "my own status line" };
        var runner = BuildRunner(temp, chain, out var store);
        SetPreviousCommand(store, "myline.sh");

        var output = await RunAsync(runner, Payload);

        Assert.Equal("my own status line", output);
        Assert.Equal(1, chain.Calls);
        Assert.Equal("myline.sh", chain.LastCommand);
        Assert.Equal(Payload, Encoding.UTF8.GetString(chain.LastInput!));

        var capture = new ClaudeCaptureStore(temp.Combine("captures", "claude")).ReadNewest(Now);
        Assert.NotNull(capture);
        Assert.Equal(23, capture!.Windows.Single(window => window.Key == "five_hour").UsedPercent);
    }

    [Fact]
    public async Task PrintsADefaultLineWhenThereIsNoPreviousCommand()
    {
        using var temp = new TempDirectory();
        var chain = new FakeChainRunner();
        var runner = BuildRunner(temp, chain, out _);

        var output = await RunAsync(runner, Payload);

        Assert.Equal("5h 23%  ·  7d 41%", output);
        Assert.Equal(0, chain.Calls);
    }

    [Fact]
    public async Task NeverChainsToItself()
    {
        using var temp = new TempDirectory();
        var chain = new FakeChainRunner { Result = "should not run" };
        var runner = BuildRunner(temp, chain, out var store);
        SetPreviousCommand(store, "\"C:\\OrbMet\\OrbMet.Capture.exe\" --statusline");

        var output = await RunAsync(runner, Payload);

        Assert.Equal(0, chain.Calls);
        Assert.Equal("5h 23%  ·  7d 41%", output);
    }

    [Fact]
    public async Task FallsBackToTheDefaultLineWhenTheChainFails()
    {
        using var temp = new TempDirectory();
        var chain = new FakeChainRunner { Result = null };
        var runner = BuildRunner(temp, chain, out var store);
        SetPreviousCommand(store, "slow.sh");

        var output = await RunAsync(runner, Payload);

        Assert.Equal(1, chain.Calls);
        Assert.Equal("5h 23%  ·  7d 41%", output);
    }

    [Fact]
    public async Task StaysQuietAndSafeForMalformedInput()
    {
        using var temp = new TempDirectory();
        var chain = new FakeChainRunner();
        var runner = BuildRunner(temp, chain, out _);

        var output = await RunAsync(runner, "{ not json");

        Assert.Equal("OrbMet", output);
        Assert.Empty(new ClaudeCaptureStore(temp.Combine("captures", "claude")).ReadAll());
    }

    [Fact]
    public async Task StoresOnlyUsageAndNeverTheRawPayload()
    {
        using var temp = new TempDirectory();
        var runner = BuildRunner(temp, new FakeChainRunner(), out _);

        await RunAsync(runner, Payload);

        var directory = temp.Combine("captures", "claude");
        var text = string.Concat(Directory.EnumerateFiles(directory).Select(File.ReadAllText));
        Assert.Contains("five_hour", text, StringComparison.Ordinal);
        Assert.DoesNotContain("raw-session-secret", text, StringComparison.Ordinal);
        Assert.DoesNotContain("transcript", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Users", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WritesSanitizedDiagnosticsExplainingAnEmptyCapture()
    {
        using var temp = new TempDirectory();
        var diagnostics = temp.Combine("logs");
        var runner = new ClaudeStatusLineRunner(
            new ClaudeCaptureStore(temp.Combine("captures", "claude")),
            new ClaudeIntegrationRecordStore(temp.Combine("data", "integrations", "claude.json")),
            new FakeChainRunner(),
            () => Now,
            TimeSpan.FromSeconds(2),
            diagnostics);

        var output = await RunAsync(
            runner,
            "{\"session_id\":\"very-secret\",\"cwd\":\"C:\\\\Users\\\\user\"," +
            "\"model\":{\"display_name\":\"Opus\"}}");

        Assert.Equal("Opus", output);
        var text = File.ReadAllText(Path.Combine(diagnostics, "claude-statusline.json"));
        Assert.Contains("\"hasRateLimits\":false", text, StringComparison.Ordinal);
        Assert.Contains("\"jsonReadable\":true", text, StringComparison.Ordinal);
        Assert.DoesNotContain("very-secret", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Opus", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Users", text, StringComparison.Ordinal);
    }

    // The documented session fields next to the limits.
    private const string SessionPayload =
        "{\"session_id\":\"raw-session-secret\"," +
        "\"model\":{\"id\":\"claude-opus-5-5\",\"display_name\":\"Claude Opus 5.5 (1M context)\"}," +
        "\"context_window\":{\"context_window_size\":1000000,\"used_percentage\":34.4,\"remaining_percentage\":65.6}," +
        "\"effort\":{\"level\":\"high\"},\"fast_mode\":true,\"thinking\":{\"enabled\":true}," +
        "\"rate_limits\":{\"five_hour\":{\"used_percentage\":23,\"resets_at\":1738425600}," +
        "\"seven_day\":{\"used_percentage\":41,\"resets_at\":1738857600}}}";

    [Fact]
    public async Task TheDefaultLineAddsContextAndTheModelAfterTheLimits()
    {
        using var temp = new TempDirectory();
        var runner = BuildRunner(temp, new FakeChainRunner(), out _);

        var output = await RunAsync(runner, SessionPayload);

        Assert.Equal("5h 23%  ·  7d 41%  ·  ctx 34%  ·  Opus 5.5 high fast think", output);
    }

    [Fact]
    public async Task WhatThePayloadLeavesOutIsLeftOutOfTheLine()
    {
        using var temp = new TempDirectory();
        var runner = BuildRunner(temp, new FakeChainRunner(), out _);

        // Early in a session the context figure is null; fast and thinking off.
        var early = await RunAsync(
            runner,
            "{\"model\":{\"display_name\":\"Sonnet 5.5\"},\"context_window\":{\"used_percentage\":null}," +
            "\"fast_mode\":false,\"thinking\":{\"enabled\":false}}");
        var noModel = await RunAsync(runner, "{\"context_window\":{\"used_percentage\":12}}");

        Assert.Equal("Sonnet 5.5", early);
        Assert.Equal("ctx 12%", noModel);
    }

    [Fact]
    public async Task OddSessionFieldsNeverCostTheCapture()
    {
        using var temp = new TempDirectory();
        var runner = BuildRunner(temp, new FakeChainRunner(), out _);

        var output = await RunAsync(
            runner,
            "{\"model\":{\"display_name\":\"Opus\\u001b[31m 5.5\"},\"context_window\":5,\"effort\":{\"level\":\"very-high!\"}," +
            "\"fast_mode\":\"yes\",\"thinking\":true," +
            "\"rate_limits\":{\"five_hour\":{\"used_percentage\":23,\"resets_at\":1738425600}}}");

        Assert.Equal("5h 23%  ·  Opus[31m 5.5", output);
        var capture = new ClaudeCaptureStore(temp.Combine("captures", "claude")).ReadNewest(Now);
        Assert.Equal(23, capture!.Windows.Single().UsedPercent);
    }

    [Fact]
    public async Task TheSessionPartIsPrintedButNeverStored()
    {
        using var temp = new TempDirectory();
        var runner = BuildRunner(temp, new FakeChainRunner(), out _);

        await RunAsync(runner, SessionPayload);

        var text = string.Concat(Directory.EnumerateFiles(temp.Combine("captures", "claude")).Select(File.ReadAllText));
        Assert.Contains("five_hour", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Opus", text, StringComparison.Ordinal);
        Assert.DoesNotContain("context", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("high", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AChainedLineIsLeftAsTheUserMadeIt()
    {
        using var temp = new TempDirectory();
        var chain = new FakeChainRunner { Result = "my own status line" };
        var runner = BuildRunner(temp, chain, out var store);
        SetPreviousCommand(store, "myline.sh");

        var output = await RunAsync(runner, SessionPayload);

        Assert.Equal("my own status line", output);
    }

    [Theory]
    [InlineData("Claude Opus 5.5 (1M context)", "Opus 5.5")]
    [InlineData("Opus", "Opus")]
    [InlineData("  claude Haiku 4.5  ", "Haiku 4.5")]
    [InlineData("A model with a very long display name indeed", "A model with a very long")]
    public void TheModelNameIsKeptShort(string displayName, string shown)
    {
        var session = ClaudeSessionInfo.Read($"{{\"model\":{{\"display_name\":\"{displayName}\"}}}}");

        Assert.Equal(shown, session!.Model);
    }

    private sealed class FakeChainRunner : IStatusLineChainRunner
    {
        public string? Result { get; init; } = "chained";

        public int Calls { get; private set; }

        public string? LastCommand { get; private set; }

        public byte[]? LastInput { get; private set; }

        public Task<string?> RunAsync(
            string command,
            byte[] input,
            TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            Calls++;
            LastCommand = command;
            LastInput = input;
            return Task.FromResult(Result);
        }
    }
}
