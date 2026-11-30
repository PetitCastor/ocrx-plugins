using Xunit;

namespace SignaturePlugin.Tests;

/// <summary>
/// What tracking costs the engine, asserted. The tracker runs inside the engine's scan loop on a game machine:
/// a tick's cost is the OCR it asks for (upscaled pixels, summed over its ROIs; the counter alone, 70x44 at 6x,
/// is <see cref="TrackingStats.BaselineArea"/>) and every change to the ROI set is a push the engine republishes
/// to its UI and overlay. Tiling the screen with OCR tiles on every tick was measured at 4.8x the baseline in
/// OCR, 10x while searching, and a push on almost every tick — a lag spike on every read — so the counter reads
/// the number itself, and when it is lost the counter itself becomes the search: two or three pushes a loss.
/// </summary>
public class TrackingBudgetTests
{
    private static readonly double Baseline = TrackingStats.BaselineArea;

    private static NumberBox Number(int x, int y, int width = 56, int height = 15) => new(x, y, width, height);

    /// <summary>Nothing read: exactly the plugin before tracking — one counter ROI, no probe, no pushes.</summary>
    [Fact]
    public void Idle_costs_the_counter_alone_and_no_pushes()
    {
        var rig = new TrackerRig();

        rig.Run(200);

        Assert.Equal(0, rig.Pushes);
        Assert.Equal(0, rig.ProbeTicks);
        Assert.Equal(200 * Baseline, rig.Area);
        Assert.Equal(110_880, Baseline); // 70x44 at 6x, the figure the budget is stated in
    }

    /// <summary>A number standing still: the rect is placed once, with margin to spare (and the reserve either side
    /// for a width change), then nothing — at most 2x the baseline in OCR (a wide number like "17,200" needs a wider
    /// rect than the calibrated 70 px).</summary>
    [Fact]
    public void Tracking_a_standing_number_costs_at_most_twice_the_baseline_and_no_further_pushes()
    {
        var rig = new TrackerRig(new OcrScene().Add("17,200", Number(1273, 464)));
        rig.Run(3);
        Assert.Equal(TrackingState.Tracking, rig.Tracker.State); // a tracker that never locked would pass the rest
        Assert.Equal(1, rig.Acquired);
        var pushes = rig.Pushes;
        var area = rig.Area;

        rig.Run(200);

        Assert.Equal(pushes, rig.Pushes);
        Assert.Equal(0, rig.ProbeTicks);
        Assert.InRange((rig.Area - area) / 200 / Baseline, 1.0, 2.0);
    }

    /// <summary>The measured motion, 10 px a tick, one direction: the rect is placed with five ticks of room
    /// ahead, so it is pushed about every five ticks, never lost, and the OCR stays within 2.4x the baseline
    /// (a 120-150 px wide crop; measured on this machine the engine's OCR of a 120x44 crop at 6x takes no longer
    /// than the 70x44 one, ~4-8 ms, and only doubles past ~2x the area).</summary>
    [Fact]
    public void Tracking_a_moving_number_pushes_about_twice_a_second_and_stays_within_twice_and_a_half_the_baseline()
    {
        var rig = new TrackerRig();
        var x = 1273;
        for (var tick = 0; tick < 15; tick++)
        {
            rig.Scene.Remove(_ => true).Add("17,200", Number(x, 464));
            rig.Step();
        }

        var pushes = rig.Pushes;
        var area = rig.Area;
        const int moving = 100;
        for (var tick = 0; tick < moving; tick++)
        {
            x -= 10;
            rig.Scene.Remove(_ => true).Add("17,200", Number(x, 464));
            rig.Step();
            Assert.True(rig.LastArea <= 2.4 * Baseline + 1, $"tick {tick}: {rig.LastArea / Baseline:0.00}x");
        }

        var seconds = moving / 10.0;
        Assert.InRange((rig.Pushes - pushes) / seconds, 1.0, 2.6);
        Assert.InRange((rig.Area - area) / moving / Baseline, 1.0, 2.4);
        Assert.Equal(0, rig.ProbeTicks);
        Assert.Equal(TrackingState.Tracking, rig.Tracker.State);
    }

    /// <summary>Slow drift (2 px a tick) is cheaper still.</summary>
    [Fact]
    public void Slow_drift_pushes_less_than_twice_a_second()
    {
        var rig = new TrackerRig();
        var x = 1273;
        var y = 464.0;
        for (var tick = 0; tick < 15; tick++)
        {
            rig.Scene.Remove(_ => true).Add("17,200", Number(x, (int)y));
            rig.Step();
        }

        Assert.Equal(1, rig.Acquired);
        var pushes = rig.Pushes;
        for (var tick = 0; tick < 100; tick++)
        {
            x -= 2;
            y -= 1;
            rig.Scene.Remove(_ => true).Add("17,200", Number(x, (int)y));
            rig.Step();
        }

        Assert.InRange((rig.Pushes - pushes) / 10.0, 0, 2.0);
        Assert.Equal(TrackingState.Tracking, rig.Tracker.State); // it followed the drift: never lost, never re-acquired
        Assert.Equal(1, rig.Acquired);
    }

    /// <summary>A signature that changes width by a digit or two (centred on the badge, as the captures show) while
    /// the counter has been placed costs no push: the reserve either side of the number holds it.</summary>
    [Fact]
    public void A_number_that_changes_width_while_it_fits_costs_no_push()
    {
        var rig = new TrackerRig();
        var centre = 1301.0;
        void Show(string text, int width)
        {
            rig.Scene.Remove(_ => true).Add(text, Number((int)Math.Round(centre - width / 2.0), 464, width));
            rig.Run(10);
        }

        Show("17,200", 56); // placed (and pushed) once
        Assert.Equal(1, rig.Acquired);
        var pushes = rig.Pushes;

        Show("2,000", 46);
        Show("117,200", 66);
        Show("10,000", 56);
        Show("2,000", 46);
        Show("17,200", 56);

        Assert.Equal(pushes, rig.Pushes);
        Assert.Equal(1, rig.Acquired);
        Assert.Equal(TrackingState.Tracking, rig.Tracker.State);
    }

    /// <summary>Lost: the counter becomes a probe of at most 2.4x the baseline's OCR — on every tick of the loss,
    /// which is why it is that small — and when the search ends it is the calibrated counter again, for nothing.</summary>
    [Fact]
    public void A_lost_number_is_probed_within_two_and_a_half_times_the_baseline_and_the_search_ends()
    {
        var rig = new TrackerRig(new OcrScene().Add("17,200", Number(1273, 464)));
        rig.Run(15);
        rig.Scene.Remove(_ => true);

        var worst = 0.0;
        for (var tick = 0; tick < 60; tick++)
        {
            rig.Step();
            if (rig.LastWasProbe)
                worst = Math.Max(worst, rig.LastArea / Baseline);
        }

        Assert.True(rig.ProbeTicks > 0);
        Assert.True(worst <= 2.4, $"worst probe tick {worst:0.00}x");
        Assert.Equal(1, rig.MostRois);
        Assert.Equal(TrackingState.Idle, rig.Tracker.State);

        // The search has ended: the next 100 ticks are the idle cost.
        var area = rig.Area;
        var probeTicks = rig.ProbeTicks;
        var pushes = rig.Pushes;
        rig.Run(100);
        Assert.Equal(probeTicks, rig.ProbeTicks);
        Assert.Equal(pushes, rig.Pushes);
        Assert.Equal(100 * Baseline, rig.Area - area);
    }

    /// <summary>A number that is gone for good: the probe out, the calibrated rect back — two pushes, not a pair
    /// for every search.</summary>
    [Fact]
    public void A_vanished_number_costs_two_pushes()
    {
        var rig = new TrackerRig(new OcrScene().Add("17,200", Number(1273, 464)));
        rig.Run(15);
        rig.Scene.Remove(_ => true);
        var pushes = rig.Pushes;

        rig.Run(60);

        Assert.Equal(2, rig.Pushes - pushes);
        Assert.Equal(1, rig.MostRois);
    }

    /// <summary>The number turns up elsewhere in the probe — a new target: the probe out, the counter onto the
    /// place, and then it is read, which costs nothing more.</summary>
    [Fact]
    public void A_number_that_reappears_elsewhere_costs_two_pushes()
    {
        var rig = new TrackerRig(new OcrScene().Add("17,200", Number(1273, 464)));
        rig.Run(15);
        rig.Scene.Remove(_ => true);
        var pushes = rig.Pushes;

        rig.Run(10);
        rig.Scene.Add("2,000", Number(1190, 420, 46));
        rig.Run(50);

        Assert.Equal(TrackingState.Tracking, rig.Tracker.State);
        Assert.Equal(2, rig.Acquired);
        Assert.Equal(2, rig.Pushes - pushes); // the probe out, the counter onto the place
        Assert.Equal(1, rig.MostRois);
    }

    /// <summary>A decoy the probe takes for the number: the probe out, onto the decoy, back to the calibrated
    /// rect when the counter cannot read it.</summary>
    [Fact]
    public void A_decoy_costs_three_pushes()
    {
        var scene = new OcrScene().Add("17,200", Number(1273, 464));
        scene.Blind = (rect, scale) => scale >= 5 && rect.X < 1400 && rect.X + rect.Width > 1090 && rect.Y < 440 && rect.Y + rect.Height > 380;
        var rig = new TrackerRig(scene);
        rig.Run(15);
        scene.Remove(_ => true);
        var pushes = rig.Pushes;

        rig.Run(5);
        scene.Add("11,200", Number(1150, 420, 56));
        rig.Run(60);

        Assert.Equal(1, rig.Rejected);
        Assert.Equal(TrackingState.Idle, rig.Tracker.State);
        Assert.Equal(3, rig.Pushes - pushes); // the probe out, onto the decoy, back
        Assert.Equal(1, rig.MostRois);
    }
}
