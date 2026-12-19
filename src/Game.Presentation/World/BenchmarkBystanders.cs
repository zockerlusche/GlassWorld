using GlassWorld.Contracts;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.View;

namespace GlassWorld.Presentation.World;

/// <summary>
/// A3134 (B6 R18, GWTL #52304, #52316): the benchmark's crowd as drawn bystanders of the game scene - one snapshot per
/// crowd figure at a moment of the run, borrowing the look of a core inhabitant (its template) and walking and acting
/// as the crowd plan says. The ids lie in their own range (<see cref="BenchmarkCrowdPlan.IdPrefix"/>), which the core
/// never gives, so a bystander can never stand for an inhabitant. With <c>crowd.open_questions</c> each has one open
/// question that still puzzles it, so its question mark hangs over its head. Presentation only: nothing is written
/// into the core.
/// </summary>
public sealed class BenchmarkBystanders
{
    private readonly BenchmarkCrowdPlan _plan;
    private readonly IReadOnlyList<InhabitantSnapshot> _templates;
    private readonly string _walkGait;
    private readonly bool _questions;

    /// <summary>Creates the bystanders of a crowd plan.</summary>
    /// <param name="plan">The crowd plan (ids, homes, groups, walking).</param>
    /// <param name="templates">The core inhabitants whose looks the figures borrow, in the plan's template order.</param>
    /// <param name="crowd">The crowd data (walking gait, open questions).</param>
    public BenchmarkBystanders(BenchmarkCrowdPlan plan, IReadOnlyList<InhabitantSnapshot> templates, BenchmarkCrowd crowd)
    {
        ArgumentNullException.ThrowIfNull(crowd);
        _plan = plan ?? throw new ArgumentNullException(nameof(plan));
        _templates = templates ?? throw new ArgumentNullException(nameof(templates));
        if (_templates.Count == 0 || _plan.Figures.Any(f => f.Template >= _templates.Count))
        {
            throw new ArgumentException("every crowd figure needs a template inhabitant", nameof(templates));
        }

        if (_templates.Any(t => t.Id.StartsWith(BenchmarkCrowdPlan.IdPrefix, StringComparison.Ordinal)))
        {
            throw new ArgumentException($"an inhabitant id lies in the bystanders' range '{BenchmarkCrowdPlan.IdPrefix}'", nameof(templates));
        }

        _walkGait = crowd.WalkGait;
        _questions = crowd.OpenQuestions == true;
    }

    /// <summary>The crowd plan the bystanders follow (camera keys follow its walkers).</summary>
    public BenchmarkCrowdPlan Plan => _plan;

    /// <summary>Number of bystanders.</summary>
    public int Count => _plan.Figures.Count;

    /// <summary>The bystanders at a moment of the run (seconds since its start), in the plan's order.</summary>
    public IReadOnlyList<InhabitantSnapshot> At(double timeS) => [.. _plan.Figures.Select(f => Of(f, timeS))];

    private InhabitantSnapshot Of(CrowdFigure figure, double timeS)
    {
        var (x, z) = _plan.Position(figure, timeS);
        IReadOnlyList<string> questions = _questions ? [figure.Id + "_q"] : [];
        return _templates[figure.Template] with
        {
            Id = figure.Id,
            Position = new Position(x, z),
            Action = _plan.Action(figure, timeS),
            Gait = _plan.GroupOf(figure).Walks ? _walkGait : null,
            TargetId = null,
            OpenQuestionIds = questions,
            PuzzlingQuestionIds = questions,
            Facing = null,
            Topic = null,
            Held = null,
        };
    }
}
