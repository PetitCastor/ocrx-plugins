using ItemTrackerPlugin.Ingest;

namespace ItemTrackerPlugin.Tests;

/// <summary>
/// The search behind the Settings tab's "Set to last patch reset", over a throwaway log folder. It must
/// find the reset the tracker itself acts on (HoldingResolver.LoadUpdates), not every creator visit.
/// </summary>
public sealed class CharacterResetFinderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"itrk-resetfinder-{Guid.NewGuid():N}");

    public CharacterResetFinderTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException ex)
        {
            Console.Error.WriteLine($"CharacterResetFinderTests: left {_dir} behind: {ex.Message}");
        }
    }

    /// <summary>The gRPC channel line the client writes when the character creator opens.</summary>
    private static string CreatorOpens(string ts) =>
        $"<{ts}> [Notice] <ReuseChannel> Reusing channel for " +
        "'sc.external.services.character_customizer.v1.CharacterCustomizerService' to endpoint " +
        "pub-sc-alpha-4100-13165946.test1.cloudimperiumgames.com:443 (transport security: 1) [Team_OnlineTech][gRPC]";

    /// <summary>The player reaching a location: the session's spawn, the first time.</summary>
    private static string Spawns(string ts) =>
        $"<{ts}> [Notice] <Update Inventory Location> Player [Pilot] is changing location. " +
        "Landing [0] -> [2273540638]. Location [0] -> [2273540638]. Pending [0]";

    private static string StartsAt(string ts) => $"<{ts}> [Notice] <X> first line";

    private static readonly DateTimeOffset NovemberReset = DateTimeOffset.Parse("2026-11-13T14:25:59.796Z");

    private string Backup(int build, string stamp, params string[] lines)
    {
        var dir = Path.Combine(_dir, "logbackups");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"Game Build({build}) {stamp}.log");
        File.WriteAllText(path, string.Join("\n", lines) + "\n");
        return path;
    }

    /// <summary>The live log carries its build in its header, not its name.</summary>
    private string Live(int build, params string[] lines)
    {
        var path = Path.Combine(_dir, "Game.log");
        File.WriteAllText(path, string.Join("\n", [$"Log started on build Build({build})", .. lines]) + "\n");
        return path;
    }

    private void PlayedAugust() =>
        Backup(12344265, "04 Aug 26 (10 17 03)", StartsAt("2026-08-04T09:00:00.000Z"), Spawns("2026-08-04T09:05:00.000Z"));

    private void ResetInNovember() =>
        Backup(13165946, "13 Nov 26 (14 00 00)",
            StartsAt("2026-11-13T14:00:00.000Z"), CreatorOpens("2026-11-13T14:25:59.796Z"), Spawns("2026-11-13T14:31:00.000Z"));

    [Fact]
    public void The_newest_patch_reset_in_any_log_is_found()
    {
        PlayedAugust();
        Backup(12519617, "26 Aug 26 (20 30 32)",
            StartsAt("2026-08-27T00:30:00.000Z"), CreatorOpens("2026-08-27T00:37:38.910Z"), Spawns("2026-08-27T00:39:21.956Z"));
        ResetInNovember();
        Live(13220821, StartsAt("2026-11-27T19:59:00.000Z"), Spawns("2026-11-27T20:00:00.000Z"));

        Assert.Equal(NovemberReset, new CharacterResetFinder().Latest(_dir));
    }

    [Fact]
    public void The_creator_after_the_first_spawn_is_not_a_reset()
    {
        PlayedAugust();
        Live(13220821, StartsAt("2026-11-27T19:59:00.000Z"), Spawns("2026-11-27T20:00:00.000Z"), CreatorOpens("2026-11-27T20:05:00.000Z"));

        Assert.Null(new CharacterResetFinder().Latest(_dir));
    }

    /// <summary>The tracker would not wipe for it, so it must not be offered as a wipe date either.</summary>
    [Fact]
    public void A_creator_in_a_later_session_of_a_build_already_played_is_not_a_patch_reset()
    {
        PlayedAugust();
        Backup(12881860, "12 Oct 26 (10 00 00)", StartsAt("2026-10-12T10:00:00.000Z"), Spawns("2026-10-12T10:05:00.000Z"));
        Backup(12881860, "14 Oct 26 (18 00 00)",
            StartsAt("2026-10-14T18:00:00.000Z"), CreatorOpens("2026-10-14T18:02:00.000Z"), Spawns("2026-10-14T18:10:00.000Z"));

        Assert.Null(new CharacterResetFinder().Latest(_dir));
    }

    [Fact]
    public void The_first_build_in_the_logs_has_no_update_to_reset_with()
    {
        ResetInNovember();

        Assert.Null(new CharacterResetFinder().Latest(_dir));
    }

    [Fact]
    public void A_reset_session_that_ended_before_spawning_still_counts_for_its_build()
    {
        PlayedAugust();
        Backup(13165946, "13 Nov 26 (14 00 00)", StartsAt("2026-11-13T14:00:00.000Z"), CreatorOpens("2026-11-13T14:25:59.796Z"));
        Backup(13165946, "13 Nov 26 (15 00 00)", StartsAt("2026-11-13T15:00:00.000Z"), Spawns("2026-11-13T15:05:00.000Z"));

        Assert.Equal(NovemberReset, new CharacterResetFinder().Latest(_dir));
    }

    [Fact]
    public void A_location_change_to_nowhere_is_not_a_spawn()
    {
        PlayedAugust();
        Backup(13165946, "13 Nov 26 (14 00 00)",
            StartsAt("2026-11-13T14:00:00.000Z"),
            "<2026-11-13T14:10:00.000Z> [Notice] <Update Inventory Location> Player [Pilot] is changing location. " +
            "Landing [0] -> [0]. Location [0] -> [0]. Pending [0]",
            CreatorOpens("2026-11-13T14:25:59.796Z"),
            Spawns("2026-11-13T14:31:00.000Z"));

        Assert.Equal(NovemberReset, new CharacterResetFinder().Latest(_dir));
    }

    [Fact]
    public void A_reset_before_the_inventory_cutoff_is_ignored()
    {
        Backup(12232306, "10 Jul 26 (10 00 00)", StartsAt("2026-07-10T10:00:00.000Z"), Spawns("2026-07-10T10:05:00.000Z"));
        Backup(12344265, "15 Jul 26 (10 00 00)",
            StartsAt("2026-07-15T10:00:00.000Z"), CreatorOpens("2026-07-15T10:02:00.000Z"), Spawns("2026-08-04T09:05:00.000Z"));

        Assert.Null(new CharacterResetFinder().Latest(_dir));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void A_blank_folder_has_no_reset(string logDir) =>
        Assert.Null(new CharacterResetFinder().Latest(logDir));

    [Fact]
    public void A_folder_that_does_not_exist_has_no_reset() =>
        Assert.Null(new CharacterResetFinder().Latest(Path.Combine(_dir, "nowhere")));

    [Fact]
    public void A_rotated_log_is_read_once()
    {
        PlayedAugust();
        ResetInNovember();
        var finder = new CharacterResetFinder();
        Assert.Equal(NovemberReset, finder.Latest(_dir));

        // Locked against reading: only what was kept from the first read can still answer.
        var path = Path.Combine(_dir, "logbackups", "Game Build(13165946) 13 Nov 26 (14 00 00).log");
        using var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);

        Assert.Equal(NovemberReset, finder.Latest(_dir));
    }

    [Fact]
    public void A_rotated_log_rewritten_under_the_same_name_is_read_again()
    {
        PlayedAugust();
        var path = Backup(13165946, "13 Nov 26 (14 00 00)", StartsAt("2026-11-13T14:00:00.000Z"), Spawns("2026-11-13T14:31:00.000Z"));
        var finder = new CharacterResetFinder();
        Assert.Null(finder.Latest(_dir));

        File.WriteAllText(path, string.Join("\n",
            StartsAt("2026-11-13T14:00:00.000Z"), CreatorOpens("2026-11-13T14:25:59.796Z"), Spawns("2026-11-13T14:31:00.000Z")) + "\n");

        Assert.Equal(NovemberReset, finder.Latest(_dir));
    }

    [Fact]
    public void A_log_that_cannot_be_read_is_left_out_and_the_others_still_answer()
    {
        PlayedAugust();
        ResetInNovember();
        var live = Live(13220821, StartsAt("2026-11-27T19:59:00.000Z"), Spawns("2026-11-27T20:00:00.000Z"));

        using var locked = new FileStream(live, FileMode.Open, FileAccess.Read, FileShare.None);

        Assert.Equal(NovemberReset, new CharacterResetFinder().Latest(_dir));
    }
}
