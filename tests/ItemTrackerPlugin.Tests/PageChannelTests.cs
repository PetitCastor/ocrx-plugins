using System.Globalization;
using ItemTrackerPlugin.Page;
using Ocrx.Sdk;
using Ocrx.Sdk.Testing;

namespace ItemTrackerPlugin.Tests;

public sealed class PageChannelTests
{
    [Fact]
    public async Task State_is_kept_for_a_page_that_opens_later_and_a_reply_is_not()
    {
        var services = new FakePluginServices();
        var page = new PageChannel(services);

        page.Post("""{"type":"ocrx:view-settings","data":{"n":1}}""");
        page.Send("""{"type":"ocrx:folder-picked","path":"E:\\SC\\LIVE"}""");
        page.Post("""{"type":"ocrx:view-settings","data":{"n":2}}""");
        await page.Drained;

        Assert.Contains("""{"type":"ocrx:folder-picked","path":"E:\\SC\\LIVE"}""", services.SentToPage);
        Assert.Equal("""{"type":"ocrx:view-settings","data":{"n":2}}""", services.SentToPage.Last(m => m.Contains("view-settings", StringComparison.Ordinal)));
        Assert.Equal(["""{"type":"ocrx:view-settings","data":{"n":2}}"""], services.PageState);
    }

    /// <summary>Handed over from many threads under their own locks: each type's copies reach the page in order, the newest last.</summary>
    [Fact]
    public async Task Each_type_reaches_the_page_in_order_and_ends_on_its_newest_copy()
    {
        var services = new FakePluginServices();
        var page = new PageChannel(services);

        for (var i = 0; i < 200; i++) page.Post($$"""{"type":"t{{i % 3}}","n":{{i}}}""");
        await page.Drained;

        for (var t = 0; t < 3; t++)
        {
            var sent = services.SentToPage.Where(m => m.Contains($"\"t{t}\"", StringComparison.Ordinal)).Select(N).ToList();
            Assert.Equal(sent.Order(), sent);
            Assert.Equal(Enumerable.Range(0, 200).Last(i => i % 3 == t), sent[^1]);
        }
    }

    /// <summary>A burst of rebuilds while the pipe is busy writes the newest document once, not every stale one.</summary>
    [Fact]
    public async Task Copies_that_pile_up_behind_a_slow_write_collapse_to_the_newest_one()
    {
        var services = new FakePluginServices();
        var written = new List<string>();
        var writing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var page = new PageChannel(services, async (json, _) =>
        {
            lock (written) written.Add(json);
            writing.TrySetResult();
            await release.Task;
        });

        page.Post("""{"type":"a","n":1}""");
        await writing.Task;
        page.Post("""{"type":"a","n":2}""");
        page.Post("""{"type":"a","n":3}""");
        page.Send("""{"type":"reply","n":1}""");
        page.Post("""{"type":"b","n":1}""");
        page.Post("""{"type":"a","n":4}""");
        release.SetResult();
        await page.Drained;

        Assert.Equal(["""{"type":"a","n":1}""", """{"type":"a","n":4}""", """{"type":"reply","n":1}""", """{"type":"b","n":1}"""], written);
    }

    [Fact]
    public async Task A_message_over_the_relay_limit_is_logged_and_the_next_one_still_goes()
    {
        var services = new FakePluginServices();
        var page = new PageChannel(services);
        var huge = $$"""{"type":"ocrx:view-data","data":"{{new string('x', PluginPage.MaxMessageBytes)}}"}""";

        page.Post(huge);
        page.Post("""{"type":"ocrx:view-settings"}""");
        await page.Drained;

        Assert.Contains(services.Logs, m => m.Contains("a message for the page was refused", StringComparison.Ordinal));
        Assert.Equal(["""{"type":"ocrx:view-settings"}"""], services.SentToPage);
    }

    [Fact]
    public async Task A_write_that_fails_is_logged_and_the_next_one_still_goes()
    {
        var services = new FakePluginServices();
        var written = new List<string>();
        var page = new PageChannel(services, (json, _) =>
        {
            if (json.Contains("\"bad\"", StringComparison.Ordinal)) throw new InvalidOperationException("the pipe broke");
            written.Add(json);
            return Task.CompletedTask;
        });

        page.Send("""{"type":"bad"}""");
        page.Send("""{"type":"good"}""");
        await page.Drained;

        Assert.Contains(services.Logs, m => m.Contains("could not send a message to the page: the pipe broke", StringComparison.Ordinal));
        Assert.Equal(["""{"type":"good"}"""], written);
    }

    [Theory]
    [InlineData("""{"type":"ocrx:view-data","data":{"type":"nested"}}""", "ocrx:view-data")]
    [InlineData("""{"data":{"type":"nested","list":[1,{"type":"x"}]},"type":"late"}""", "late")]
    [InlineData("""{"data":{"type":"nested"}}""", null)]
    [InlineData("""{"type":7}""", null)]
    [InlineData("""["type"]""", null)]
    [InlineData("""not json""", null)]
    public void The_key_is_the_top_level_type_only(string json, string? expected)
    {
        Assert.Equal(expected, PageChannel.TopLevelType(json));
    }

    private static int N(string m) =>
        int.Parse(m[(m.IndexOf("\"n\":", StringComparison.Ordinal) + 4)..^1], CultureInfo.InvariantCulture);
}
