using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Presentation.World;

namespace GlassWorld.Presentation.Tests;

/// <summary>
/// A3102 (GWTL #54776, L11812): a plain stand-in picture never shows - not in the dream, the collection, the chronicle or
/// an info window; a picture the image AI painted shows as before.
/// </summary>
public sealed class InventionPicturesTests
{
    private static ImageResult Picture(string example) => ContractSerializer.Deserialize<JobStatus>(
        File.ReadAllText(Path.Combine(TestPaths.Root, "contracts", "examples", "valid", example))).Result!.Image!;

    [Fact]
    public void APaintedPictureShows()
    {
        Assert.True(InventionPictures.IsShown(Picture("job-status.image-vessel.json"), standIn: false, model: "z-image-turbo"));
        Assert.True(InventionPictures.IsShown(Picture("job-status.image-vessel.json"), standIn: false, model: null)); // the log does not say
    }

    [Fact]
    public void AStandInNeverShows()
    {
        var standIn = Picture("job-status.image-placeholder.json");
        Assert.True(standIn.Placeholder);
        Assert.False(InventionPictures.IsShown(standIn, standIn: false, model: null));

        // The core's image task keeps the stand-in mark while a new job is out.
        Assert.False(InventionPictures.IsShown(Picture("job-status.image-vessel.json"), standIn: true, model: null));

        // An older plain picture without the mark (the image AI off before A3102): the mock made it.
        Assert.False(InventionPictures.IsShown(Picture("job-status.image-vessel.json"), standIn: false, model: InventionPictures.MockModel));
    }
}
