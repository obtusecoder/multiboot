using System.Diagnostics;

namespace MultiBootUSB.Core;

/// <summary>
/// What the build is doing right now, for the status line under the progress bar.
/// Measured = the step moves data (copying or checking), so speed and time left make sense;
/// otherwise (erasing, converting the Windows image...) only the elapsed time is shown.
/// </summary>
public record ProgressInfo(
    string Activity,
    string? Detail,
    bool Measured,
    long WorkDone,
    long WorkTotal,
    long ItemDone,
    long ItemTotal)
{
    public int Percent => WorkTotal <= 0 ? 0 : (int)Math.Clamp(100.0 * WorkDone / WorkTotal, 0, 100);
}

/// <summary>Works out transfer speed from the last few seconds of progress.</summary>
public class SpeedMeter
{
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly Queue<(double Time, long Bytes)> samples = new();
    const double WindowSeconds = 8;

    public void Reset() => samples.Clear();

    public void Add(long bytesDone)
    {
        double now = clock.Elapsed.TotalSeconds;
        samples.Enqueue((now, bytesDone));
        while (samples.Count > 2 && now - samples.Peek().Time > WindowSeconds) samples.Dequeue();
    }

    /// <summary>Bytes per second, or 0 until there are at least 1.5 seconds of samples.</summary>
    public double BytesPerSecond
    {
        get
        {
            if (samples.Count < 2) return 0;
            var first = samples.Peek();
            var last = samples.Last();
            double span = last.Time - first.Time;
            return span < 1.5 ? 0 : Math.Max(0, (last.Bytes - first.Bytes) / span);
        }
    }

    public static string Speed(double bytesPerSecond) =>
        bytesPerSecond >= 1024 * 1024 * 1024 ? $"{bytesPerSecond / 1024 / 1024 / 1024:0.0} GB/s"
        : bytesPerSecond >= 1024 * 1024 ? $"{bytesPerSecond / 1024 / 1024:0.0} MB/s"
        : $"{bytesPerSecond / 1024:0} KB/s";

    /// <summary>"about 7 min", "about 45 s", "about 1 h 5 min".</summary>
    public static string Remaining(TimeSpan t) =>
        t.TotalSeconds < 60 ? $"{Math.Max(1, (int)Math.Ceiling(t.TotalSeconds / 5) * 5)} s"
        : t.TotalMinutes < 60 ? $"{(int)Math.Ceiling(t.TotalMinutes)} min"
        : $"{(int)t.TotalHours} h {t.Minutes} min";

    /// <summary>"2:13" or "1:02:13".</summary>
    public static string Clock(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
}
