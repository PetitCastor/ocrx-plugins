using ItemTrackerPlugin.Ingest;

namespace ItemTrackerPlugin.Tests;

/// <summary>The search behind the Settings tab's "Set to last patch reset", over a throwaway log folder.</summary>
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

    /// <summary>The player's first spawn of a session.</summary>
    private static string Spawns(string ts) =>
        $"<{ts}> [Notice] <Update Inventory Location> Player [Pilot] is changing location. " +
        "Landing [0] -> [2273540638]. Location [0] -> [2273540638]. Pending [0]";

    private string Backup(int build, string stamp, params string[] lines)
    {
        var dir = Path.Combine(_dir, "logbackups");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"Game Build({build}) {stamp}.log");
        File.WriteAllText(path, string.Join("\n", lines) + "\n");
        return path;
    }

    private string Live(params string[] lines)
    {
        var path = Path.Combine(_dir, "Game.log");
        File.WriteAllText(path, string.Join("\n", lines) + "\n");
        return path;
    }

    [Fact]
    public void The_newest_reset_in_any_log_is_found()
    {
        Backup(12519617, "26 Aug 26 (20 30 32)", CreatorOpens("2026-08-27T00:37:38.910Z"), Spawns("2026-08-27T00:39:21.956Z"));
        Backup(13165946, "13 Nov 26 (14 00 00)", CreatorOpens("2026-11-13T14:25:59.796Z"), Spawns("2026-11-13T14:31:00.000Z"));
        Live(Spawns("2026-11-27T20:00:00.000Z"));

        Assert.Equal(DateTimeOffset.Parse("2026-11-13T14:25:59.796Z"), new CharacterResetFinder().Latest(_dir));
    }

    [Fact]
    public void The_character_creator_after_the_first_spawn_is_not_a_reset()
    {
        Live(Spawns("2026-11-27T20:00:00.000Z"), CreatorOpens("2026-11-27T20:05:00.000Z"));

        Assert.Null(new CharacterResetFinder().Latest(_dir));
    }

    [Fact]
    public void A_reset_in_a_session_that_never_spawned_still_counts()
    {
        Live(CreatorOpens("2026-11-27T20:05:00.000Z"));

        Assert.Equal(DateTimeOffset.Parse("2026-11-27T20:05:00.000Z"), new CharacterResetFinder().Latest(_dir));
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
        var path = Backup(13165946, "13 Nov 26 (14 00 00)", CreatorOpens("2026-11-13T14:25:59.796Z"), Spawns("2026-11-13T14:31:00.000Z"));
        var finder = new CharacterResetFinder();
        Assert.NotNull(finder.Latest(_dir));

        // Locked against reading: only what was kept from the first read can still answer.
        using var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);

        Assert.Equal(DateTimeOffset.Parse("2026-11-13T14:25:59.796Z"), finder.Latest(_dir));
    }

    [Fact]
    public void A_rotated_log_rewritten_under_the_same_name_is_read_again()
    {
        var path = Backup(13165946, "13 Nov 26 (14 00 00)", Spawns("2026-11-13T14:31:00.000Z"));
        var finder = new CharacterResetFinder();
        Assert.Null(finder.Latest(_dir));

        File.WriteAllText(path, string.Join("\n", CreatorOpens("2026-11-13T14:25:59.796Z"), Spawns("2026-11-13T14:31:00.000Z")) + "\n");

        Assert.Equal(DateTimeOffset.Parse("2026-11-13T14:25:59.796Z"), finder.Latest(_dir));
    }

    [Fact]
    public void A_log_that_cannot_be_read_is_left_out_and_the_others_still_answer()
    {
        Backup(12519617, "26 Aug 26 (20 30 32)", CreatorOpens("2026-08-27T00:37:38.910Z"), Spawns("2026-08-27T00:39:21.956Z"));
        var live = Live(CreatorOpens("2026-11-27T20:05:00.000Z"));

        using var locked = new FileStream(live, FileMode.Open, FileAccess.Read, FileShare.None);

        Assert.Equal(DateTimeOffset.Parse("2026-08-27T00:37:38.910Z"), new CharacterResetFinder().Latest(_dir));
    }
}
