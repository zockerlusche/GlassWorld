using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Presentation.World;
using GlassWorld.Simulation.Decisions;

namespace GlassWorld.Presentation.Tests;

/// <summary>A3183: the measured AI job time becomes set_ai_rate - only a finished measurement, only when it is new.</summary>
public sealed class AiRateTests
{
    private static readonly string Root = TestPaths.Root;

    private static BenchmarkStatus Example(string name) =>
        ContractSerializer.Deserialize<BenchmarkStatus>(File.ReadAllText(Path.Combine(Root, "contracts", "examples", "valid", name)));

    [Fact]
    public void AFinishedMeasurementGivesTheLanguageJobInMilliseconds()
    {
        var status = Example("benchmark-status.standard.json");
        Assert.Equal((int)Math.Round(status.Result!.Language!.SecondsPerJob * 1000), AiRate.JobMsOf(status));
    }

    [Fact]
    public void NoUsableMeasurementGivesNothingSoTheCoreKeepsItsFallback()
    {
        Assert.Null(AiRate.JobMsOf(null));
        Assert.Null(AiRate.JobMsOf(Example("benchmark-status.none.json")));
        var running = Example("benchmark-status.standard.json");
        running.State = BenchmarkStatusState.Running;
        Assert.Null(AiRate.JobMsOf(running));
        var noLanguage = Example("benchmark-status.standard.json");
        noLanguage.Result!.Language = null;
        Assert.Null(AiRate.JobMsOf(noLanguage));
        var zero = Example("benchmark-status.standard.json");
        zero.Result!.Language!.SecondsPerJob = 0;
        Assert.Null(AiRate.JobMsOf(zero));
    }

    [Fact]
    public void AnEndlessJobIsCutToWhatTheCoreTakes()
    {
        var slow = Example("benchmark-status.standard.json");
        slow.Result!.Language!.SecondsPerJob = 10_000;
        Assert.Equal(AiPace.MaxJobMs, AiRate.JobMsOf(slow));
    }

    [Fact]
    public void OnlyANewTimeIsSent()
    {
        Assert.Null(AiRate.CommandFor(null, null));
        Assert.Null(AiRate.CommandFor(2900, 2900));
        var command = AiRate.CommandFor(2900, null);
        Assert.Equal((AiPace.SetAiRate, 2900), (command!.Kind, command.Amount));
        Assert.Equal(1500, AiRate.CommandFor(1500, 2900)!.Amount);
    }

    [Fact]
    public void ItAsksAgainOnlyWithinTheDataAndNotAfterAFailedRun()
    {
        var data = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(Root, "content", "decider", "settings.json"))).Throughput!;
        Assert.NotNull(data.BenchmarkPollS);
        var max = data.BenchmarkPollMax ?? 0;
        var running = Example("benchmark-status.standard.json");
        running.State = BenchmarkStatusState.Running;
        Assert.True(AiRate.AskAgain(running, 1, data));
        Assert.True(AiRate.AskAgain(running, max, data));
        Assert.False(AiRate.AskAgain(running, max + 1, data));
        var failed = Example("benchmark-status.standard.json");
        failed.State = BenchmarkStatusState.Failed;
        Assert.False(AiRate.AskAgain(failed, 1, data));
        Assert.False(AiRate.AskAgain(running, 1, new ThroughputSettings { DayShare = 0.5, FallbackJobMs = 2000, MinPerHour = 1, AnswerWithinMinutes = 60 }));
    }
}
