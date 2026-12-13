using ItemTrackerPlugin.Page;

namespace ItemTrackerPlugin.Tests;

/// <summary>Losing the page's memory costs a default place and a notice shown again: nothing here may throw.</summary>
public sealed class PageMemoryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"itrk-memory-{Guid.NewGuid():N}");

    public PageMemoryTests() => Directory.CreateDirectory(_root);

    private string File(string text)
    {
        var path = Path.Combine(_root, PageMemory.FileName);
        System.IO.File.WriteAllText(path, text);
        return path;
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""["3058615591"]""")]
    [InlineData("""{"place":7,"resetSeen":{"at":"2026-10-25"}}""")]
    [InlineData("")]
    public void A_file_that_is_not_what_it_wrote_reads_as_empty(string text)
    {
        Assert.Equal(PageMemoryState.Empty, new PageMemory(File(text)).Current);
    }

    [Fact]
    public void A_missing_file_reads_as_empty()
    {
        Assert.Equal(PageMemoryState.Empty, new PageMemory(Path.Combine(_root, "none.json")).Current);
    }

    [Fact]
    public void What_was_saved_reads_back()
    {
        var path = Path.Combine(_root, PageMemory.FileName);
        new PageMemory(path).Save(new PageMemoryState("3058615591", null));

        Assert.Equal(new PageMemoryState("3058615591", null), new PageMemory(path).Current);
    }

    /// <summary>The caller logs the failure; the state still holds for this run.</summary>
    [Fact]
    public void A_write_that_fails_keeps_the_state_for_this_run()
    {
        var memory = new PageMemory(Path.Combine(_root, "missing-folder", PageMemory.FileName));

        Assert.ThrowsAny<IOException>(() => memory.Save(new PageMemoryState("3058615591", "2026-10-25T18:30:00Z")));
        Assert.Equal(new PageMemoryState("3058615591", "2026-10-25T18:30:00Z"), memory.Current);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException ex)
        {
            // Left under temp; harmless, but said.
            Console.Error.WriteLine($"PageMemoryTests: left {_root} behind: {ex.Message}");
        }
    }
}
