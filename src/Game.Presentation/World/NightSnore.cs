using GlassWorld.Contracts;

namespace GlassWorld.Presentation.World;

/// <summary>One breath to play: which variant of the recipe and how loud relative to the data (0..1, the scene's darkness).</summary>
/// <param name="Sound">Synth recipe id.</param>
/// <param name="Variant">A running count; the player takes it modulo the recipe's variants (the variants in turn).</param>
/// <param name="Gain">0..1: how far the scene has darkened (a breath fades in and out with the scene).</param>
/// <param name="VolumeDb">The data's volume in dB.</param>
public sealed record SnoreBreath(string Sound, int Variant, double Gain, double VolumeDb);

/// <summary>
/// A2789 (B2579/B2580, Marcel F5637 = B): the sleepers breathe and snore softly in the compute night's dream scene - one
/// breath every <c>every_s</c> real seconds while the scene shows and someone sleeps, the recipe's variants in turn,
/// fading with the scene's darkness. Real seconds only: a pause (0 seconds) holds it. Without data the sleepers stay
/// silent (B2575). Presentation only: it changes nothing in the world.
/// </summary>
/// <param name="data">look/night.json snore, or null.</param>
public sealed class NightSnore(NightSnoreSettings? data)
{
    private double _wait;
    private int _next;

    /// <summary>One frame: the breath to start now, or null.</summary>
    /// <param name="seconds">Real seconds since the last frame (0 while paused).</param>
    /// <param name="sceneShown">Whether the dream scene shows.</param>
    /// <param name="scene">How far the scene has darkened, 0..1.</param>
    /// <param name="sleepers">How many inhabitants sleep.</param>
    public SnoreBreath? Update(double seconds, bool sceneShown, double scene, int sleepers)
    {
        if (data is null || !sceneShown || sleepers <= 0)
        {
            // The next scene starts with a breath again.
            _wait = 0;
            return null;
        }

        if (seconds <= 0)
        {
            return null;
        }

        _wait -= seconds;
        if (_wait > 0)
        {
            return null;
        }

        _wait = data.EveryS;
        var variant = _next;
        _next = (_next + 1) % 1024;
        return new SnoreBreath(data.Sound, variant, Math.Clamp(scene, 0, 1), data.VolumeDb);
    }
}
