using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Inventions;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>A1564 (B4b/B7 R7): every new invention gets a picture job; the picture is kept, a failure retried at night.</summary>
public sealed partial class BuildingTests
{
    private static ImageGeneration ImageData => ContractSerializer.Deserialize<ImageGeneration>(File.ReadAllText(Path.Combine(EagerContent.Value, "image", "generation.json")));

    [Fact]
    public void AnInventionTheCoreRefusesNeverAsksForAPicture()
    {
        // A2794 (B2927, B3094): a name the core's blocklist refuses never reaches a picture job - only a checked
        // name can become the subject of an image prompt.
        var port = new ScriptedJobPort();
        var host = World(port, 34);
        var limit = (Content.Value.Inventions.Settings.Trigger.HoursBelow + 2) * host.World.Calendar.Settings.TicksPerHour;
        for (var i = 0; i < limit && !port.Submitted.Any(j => j.Kind == JobKind.Invention); i++)
        {
            host.World.Step();
        }

        var job = Assert.Single(port.Submitted, j => j.Kind == JobKind.Invention);
        var refused = Approved(job);
        refused.Result!.Invention!.Invention!.Name.De = "Schlachtmesser zum Zerlegen von Tieren";
        refused.Result.Invention.Invention.Name.En = "Butchering knife";
        port.Answer(job, refused);
        host.World.Run(host.World.Calendar.TicksPerDay);

        Assert.False(host.Types.Contains(InventionSystem.TypeIdFor(job.RequestId)));
        Assert.DoesNotContain(port.Submitted, j => j.Kind == JobKind.Image);
    }

    [Fact]
    public void ANewInventionAsksForItsIconAndKeepsThePicture()
    {
        var (host, port, typeId) = Invented(34);
        var job = Assert.Single(port.Submitted, j => j.Kind == JobKind.Image);
        var image = job.Payload.Image!;
        var data = ImageData;
        Assert.Equal((ImagePayloadPurpose.Icon, data.InventionIcons!.Style, data.Sizes.Icon.Width, data.Sizes.Icon.Height, typeId), (image.Purpose, image.Style, image.Width, image.Height, image.ObjectType));
        Assert.Equal(data.Priority, job.Priority);
        // A2794 (B2927): the subject is the checked name and its materials, nothing else - no player text, no free words.
        var invention = host.Inventions.Invention(typeId)!;
        var materials = Invention().Materials.Select(m => m.Replace('_', ' ')).Distinct(StringComparer.Ordinal); // as Invented approved it
        Assert.Equal($"{invention.Name.En}, made of {string.Join(", ", materials)}", image.Subject);
        Assert.Null(host.Inventions.ImageOf(typeId));

        var before = host.World.StateHash();
        var status = ContractSerializer.Deserialize<JobStatus>(File.ReadAllText(Path.Combine(TestData.Root, "contracts", "examples", "valid", "job-status.image-vessel.json")));
        status.JobId = job.RequestId;
        status.Tick = job.Tick;
        port.Answer(job, status);
        host.World.Step();
        var picture = host.Inventions.ImageOf(typeId);
        Assert.NotNull(picture);
        Assert.Equal(status.Result!.Image!.File, picture.File);
        Assert.NotEqual(before, host.World.StateHash());

        // Saved and loaded: the picture stays, the world hashes the same.
        var path = Path.Combine(_directory, "image.db");
        SaveGameStore.Save(path, StateCodec.Capture(host));
        var loaded = Restore(path, host);
        Assert.Equal(picture.File, loaded.Inventions.ImageOf(typeId)!.File);
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
    }

    [Fact]
    public void ARetryableImageFailureIsTriedAgainEachComputeNightUpToTheLimit()
    {
        var (host, port, typeId) = Invented(35);
        var limit = ImageData.InventionIcons!.MaxAttempts;
        var night = Content.Value.Inventions.Build.NightPhases;
        for (var attempt = 1; attempt <= limit; attempt++)
        {
            var job = port.Submitted.Last(j => j.Kind == JobKind.Image);
            Assert.Equal(attempt, port.Submitted.Count(j => j.Kind == JobKind.Image));
            var error = new ServiceError { ContractVersion = ContractInfo.Version, RequestId = job.RequestId, Tick = job.Tick, Code = ServiceErrorCode.Model_unavailable, Message = "image model busy", Retryable = true };
            port.AnswerError(job.RequestId, ContractSerializer.Serialize(error));
            host.World.Step();
            if (attempt == limit)
            {
                break;
            }

            Assert.True(host.Inventions.Images.Single().RetryAtNight);
            RunUntil(host, () => port.Submitted.Count(j => j.Kind == JobKind.Image) == attempt + 1, (int)host.World.Calendar.TicksPerDay * 2);
            var retry = port.Submitted.Last(j => j.Kind == JobKind.Image);
            var phase = host.World.Calendar.At(retry.Tick).Phase.ToString().ToLowerInvariant();
            Assert.Contains(night, n => n == phase);
            Assert.NotEqual(job.RequestId, retry.RequestId);
        }

        var final = host.Inventions.Images.Single();
        Assert.True(final.Failed);
        Assert.Equal(limit, final.Attempts);
        host.World.Run(host.World.Calendar.TicksPerDay * 2);
        Assert.Equal(limit, port.Submitted.Count(j => j.Kind == JobKind.Image));
        Assert.Null(host.Inventions.ImageOf(typeId));
    }

    private static JobStatus ImageStatus(GenerationJob job, string example, string file)
    {
        var status = ContractSerializer.Deserialize<JobStatus>(File.ReadAllText(Path.Combine(TestData.Root, "contracts", "examples", "valid", example)));
        status.JobId = job.RequestId;
        status.Tick = job.Tick;
        status.Result!.Image!.File = file;
        return status;
    }

    [Fact]
    public void AStandInPictureShowsAtOnceAndTheRealOneIsFetchedInALaterComputeNight()
    {
        // A3102 (GWTL #53865): the player's ComfyUI was off - the service sends a stand-in. The invention shows it at
        // once, and the core asks again in a later compute night; the real picture then replaces it.
        var (host, port, typeId) = Invented(34);
        var night = Content.Value.Inventions.Build.NightPhases;
        var first = port.Submitted.Single(j => j.Kind == JobKind.Image);
        port.Answer(first, ImageStatus(first, "job-status.image-placeholder.json", "img-stand-in-1.png"));
        host.World.Step();
        Assert.Equal("img-stand-in-1.png", host.Inventions.ImageOf(typeId)?.File);
        var task = host.Inventions.Images.Single();
        Assert.True(task.Placeholder && task.RetryAtNight && !task.Failed);

        // Saved and loaded while it waits: the stand-in and the waiting stay, the world hashes the same.
        var path = Path.Combine(_directory, "stand-in.db");
        SaveGameStore.Save(path, StateCodec.Capture(host));
        var loaded = Restore(path, host);
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
        Assert.Equal(task, loaded.Inventions.Images.Single());

        RunUntil(host, () => port.Submitted.Count(j => j.Kind == JobKind.Image) == 2, (int)host.World.Calendar.TicksPerDay * 2);
        var second = port.Submitted.Last(j => j.Kind == JobKind.Image);
        var phase = host.World.Calendar.At(second.Tick).Phase.ToString().ToLowerInvariant();
        Assert.Contains(night, n => n == phase);
        Assert.Equal("img-stand-in-1.png", host.Inventions.ImageOf(typeId)?.File); // shows while the job is out

        // A second stand-in changes nothing that shows (the thing keeps its colour) and waits again.
        port.Answer(second, ImageStatus(second, "job-status.image-placeholder.json", "img-stand-in-2.png"));
        host.World.Step();
        Assert.Equal("img-stand-in-1.png", host.Inventions.ImageOf(typeId)?.File);
        Assert.True(host.Inventions.Images.Single().RetryAtNight);

        RunUntil(host, () => port.Submitted.Count(j => j.Kind == JobKind.Image) == 3, (int)host.World.Calendar.TicksPerDay * 2);
        var third = port.Submitted.Last(j => j.Kind == JobKind.Image);
        port.Answer(third, ImageStatus(third, "job-status.image-vessel.json", "img-real.png"));
        host.World.Step();
        Assert.Equal("img-real.png", host.Inventions.ImageOf(typeId)?.File);
        var real = host.Inventions.Images.Single();
        Assert.False(real.Placeholder || real.RetryAtNight || real.Failed);
        host.World.Run(host.World.Calendar.TicksPerDay * 2);
        Assert.Equal(3, port.Submitted.Count(j => j.Kind == JobKind.Image));
    }

    [Fact]
    public void AStandInPictureStaysWhenTheAttemptsRunOut()
    {
        // A3102: never a real picture within the data's attempts - the stand-in stays, no further job goes out.
        var (host, port, typeId) = Invented(35);
        var limit = ImageData.InventionIcons!.MaxAttempts;
        for (var attempt = 1; attempt <= limit; attempt++)
        {
            var job = port.Submitted.Last(j => j.Kind == JobKind.Image);
            port.Answer(job, ImageStatus(job, "job-status.image-placeholder.json", $"img-stand-in-{attempt}.png"));
            host.World.Step();
            if (attempt < limit)
            {
                RunUntil(host, () => port.Submitted.Count(j => j.Kind == JobKind.Image) == attempt + 1, (int)host.World.Calendar.TicksPerDay * 2);
            }
        }

        var final = host.Inventions.Images.Single();
        Assert.True(final.Placeholder);
        Assert.False(final.RetryAtNight);
        Assert.Equal(limit, final.Attempts);
        host.World.Run(host.World.Calendar.TicksPerDay * 2);
        Assert.Equal(limit, port.Submitted.Count(j => j.Kind == JobKind.Image));
        Assert.Equal("img-stand-in-1.png", host.Inventions.ImageOf(typeId)?.File);
    }
}
