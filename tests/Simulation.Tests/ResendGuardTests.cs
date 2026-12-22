using System.Text.RegularExpressions;
using GlassWorld.Contracts;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3222 (GWTL #54551) guard: every kind of AI job the core sends belongs to a system that sends it again after loading
/// (<see cref="SimulationHost.ResendPendingAfterLoad"/>), and every system that holds a job port is known here. A new
/// kind or a new system with a job port turns this red until it is resent or left out with its reason.
/// </summary>
public sealed partial class ResendGuardTests
{
    private static readonly string Core = Path.Combine(TestData.Root, "src", "Simulation.Core");

    /// <summary>The system that sends each kind again after loading.</summary>
    private static readonly Dictionary<JobKind, string> ResentBy = new()
    {
        [JobKind.Question] = "NightJobsSystem",
        [JobKind.Memory] = "NightJobsSystem",
        [JobKind.Review] = "NightJobsSystem",
        [JobKind.Chronicle] = "ChronicleNightSystem",
        [JobKind.Invention] = "InventionSystem",
        [JobKind.Build_plan] = "InventionSystem",
        [JobKind.Image] = "InventionSystem",
        [JobKind.Sound] = "InventionSystem",
        [JobKind.Process] = "ProcessSystem",
        [JobKind.Dialogue] = "DialogueSystem",
    };

    /// <summary>Kinds the core does not send (yet), with the reason; the test checks that no core file names them.</summary>
    private static readonly Dictionary<JobKind, string> NotSent = new()
    {
        [JobKind.Dream] = "no system of the core sends it yet",
        [JobKind.Model3d] = "no system of the core sends it yet",
        [JobKind.Milestone] = "no system of the core sends it yet",
    };

    /// <summary>Classes with a job port that are no job system: they pass jobs on.</summary>
    private static readonly HashSet<string> PassOn = ["JobRouter"];

    [Fact]
    public void EveryKindOfJobIsResentAfterLoadingOrLeftOutWithItsReason()
    {
        foreach (var kind in Enum.GetValues<JobKind>())
        {
            Assert.True(ResentBy.ContainsKey(kind) ^ NotSent.ContainsKey(kind), $"job kind {kind}: resent after loading by which system, or why not?");
        }

        var named = Directory.GetFiles(Core, "*.cs", SearchOption.AllDirectories)
            .SelectMany(f => KindUse().Matches(File.ReadAllText(f)).Select(m => (File: Path.GetFileName(f), Kind: Enum.Parse<JobKind>(m.Groups[1].Value))))
            .ToList();
        Assert.All(named, n => Assert.False(NotSent.ContainsKey(n.Kind), $"{n.File} sends {n.Kind}: resend it after loading (A3222)"));
    }

    [Fact]
    public void EverySystemWithAJobPortSendsItsOpenJobsAgainAfterLoading()
    {
        var host = File.ReadAllText(Path.Combine(Core, "SimulationHost.cs"));
        var resend = host[host.IndexOf("public void ResendPendingAfterLoad()", StringComparison.Ordinal)..];
        resend = resend[..resend.IndexOf("\n    }", StringComparison.Ordinal)];
        foreach (var file in Directory.GetFiles(Core, "*.cs", SearchOption.AllDirectories).Where(f => PortField().IsMatch(File.ReadAllText(f))))
        {
            var system = Path.GetFileNameWithoutExtension(file);
            if (PassOn.Contains(system))
            {
                continue;
            }

            Assert.Contains(system, ResentBy.Values);
            Assert.Contains("public void ResendPendingAfterLoad(", File.ReadAllText(file), StringComparison.Ordinal);
        }

        foreach (var call in new[] { "NightJobs.ResendPendingAfterLoad(", "ChronicleNight.ResendPendingAfterLoad(", "Inventions.ResendPendingAfterLoad(", "Processes?.ResendPendingAfterLoad(", "Dialogue.ResendPendingAfterLoad(" })
        {
            Assert.Contains(call, resend, StringComparison.Ordinal);
        }
    }

    [GeneratedRegex(@"JobKind\.([A-Z][A-Za-z0-9_]*)")]
    private static partial Regex KindUse();

    [GeneratedRegex(@"IJobPort\??\s+_[A-Za-z]+;")]
    private static partial Regex PortField();
}
