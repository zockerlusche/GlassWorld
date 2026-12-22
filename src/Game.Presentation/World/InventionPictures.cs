using GlassWorld.Contracts;
using GlassWorld.Simulation.Inventions;

namespace GlassWorld.Presentation.World;

/// <summary>
/// A3102 (GWTL #54776/#54781, L11812): which painted picture of an invention the game shows. A plain stand-in - marked
/// placeholder = true by the service - is never shown: the game shows the thing itself (its kit colours, its shape) or
/// nothing, never a coloured square. The mark is the switch, not the model's name. A stand-in is kept in the save, only
/// not shown. Presentation only, no Godot.
/// </summary>
public static class InventionPictures
{
    /// <summary>The picture of an invention as the game shows it, or null when it has none or only a stand-in.</summary>
    public static ImageResult? Shown(InventionSystem inventions, string typeId)
    {
        ArgumentNullException.ThrowIfNull(inventions);
        if (inventions.ImageOf(typeId) is not { } image)
        {
            return null;
        }

        var task = inventions.Images.FirstOrDefault(i => i.TypeId == typeId);
        return IsShown(image, task?.Placeholder == true) ? image : null;
    }

    /// <summary>Whether a picture shows: not when it is marked as a stand-in, in the result or in the core's image task.</summary>
    public static bool IsShown(ImageResult image, bool standIn)
    {
        ArgumentNullException.ThrowIfNull(image);
        return image.Placeholder != true && !standIn;
    }

    /// <summary>The image job of an invention's picture (its request id), or null.</summary>
    public static string? RequestOf(InventionSystem inventions, string typeId)
    {
        ArgumentNullException.ThrowIfNull(inventions);
        return inventions.Images.FirstOrDefault(i => i.TypeId == typeId)?.RequestId;
    }
}
