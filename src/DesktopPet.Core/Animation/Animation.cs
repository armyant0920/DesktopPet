namespace DesktopPet.Core.Animation;

public enum Ease { Linear, Step, In, Out, InOut, Sine, Back }

public static class Easing
{
    public static Ease Parse(string? s) => (s ?? "linear").ToLowerInvariant() switch
    {
        "step" or "hold" => Ease.Step,
        "in" or "quadin" => Ease.In,
        "out" or "quadout" => Ease.Out,
        "inout" or "quadinout" => Ease.InOut,
        "sine" or "smooth" => Ease.Sine,
        "back" or "overshoot" => Ease.Back,
        _ => Ease.Linear,
    };

    public static bool IsKnown(string s) => s.ToLowerInvariant() is
        "linear" or "step" or "hold" or "in" or "quadin" or "out" or "quadout" or "inout" or "quadinout"
        or "sine" or "smooth" or "back" or "overshoot";

    public static double Apply(Ease e, double t) => e switch
    {
        Ease.Step => t >= 1 ? 1 : 0,
        Ease.In => t * t,
        Ease.Out => 1 - (1 - t) * (1 - t),
        Ease.InOut => t < 0.5 ? 2 * t * t : 1 - 2 * (1 - t) * (1 - t),
        Ease.Sine => 0.5 - 0.5 * Math.Cos(Math.PI * t),
        Ease.Back => 1 + 2.70158 * Math.Pow(t - 1, 3) + 1.70158 * Math.Pow(t - 1, 2),
        _ => t,
    };
}

/// <summary>關鍵影格。Ease 套用在「從上一格到這一格」的區段。</summary>
public sealed class Keyframe
{
    public double T;
    public double Num;
    public string? Str;
    public Ease Ease;
}

/// <summary>一條動畫軌道（某個通道隨時間的變化）。</summary>
public sealed class Track
{
    public string Channel { get; }
    public bool IsDiscrete { get; }
    public Keyframe[] Keys { get; }

    public Track(string channel, bool discrete, Keyframe[] keys)
    {
        Channel = channel;
        IsDiscrete = discrete;
        Keys = keys;
    }

    public double SampleNum(double t)
    {
        var k = Keys;
        if (k.Length == 0) return 0;
        if (t <= k[0].T) return k[0].Num;
        if (t >= k[^1].T) return k[^1].Num;
        for (int i = 1; i < k.Length; i++)
        {
            if (t < k[i].T)
            {
                var a = k[i - 1];
                var b = k[i];
                double span = b.T - a.T;
                double u = span <= 1e-9 ? 1 : (t - a.T) / span;
                return a.Num + (b.Num - a.Num) * Easing.Apply(b.Ease, u);
            }
        }
        return k[^1].Num;
    }

    public string? SampleStr(double t)
    {
        string? v = null;
        foreach (var key in Keys)
        {
            if (key.T <= t + 1e-9) v = key.Str;
            else break;
        }
        return v ?? (Keys.Length > 0 ? Keys[0].Str : null);
    }
}

/// <summary>動畫事件：在特定時間點觸發特效、果凍晃動等。</summary>
public sealed class ClipEvent
{
    public double T;
    /// <summary>要產生的特效名稱（對應 effects）。</summary>
    public string? Fx;
    /// <summary>果凍晃動衝量（正值＝先被壓扁）。</summary>
    public double Jiggle;
    /// <summary>左右晃動衝量。</summary>
    public double Sway;
}

/// <summary>一段動畫。</summary>
public sealed class Clip
{
    public string Name { get; init; } = "";
    public double Length { get; init; } = 1;
    public bool Loop { get; init; }
    /// <summary>大於 0 時，取樣時間會量化成這個影格率（手繪動畫的「格數感」）。</summary>
    public double Fps { get; init; }
    /// <summary>非循環動畫播完後自動接續的動畫。</summary>
    public string? Next { get; init; }
    /// <summary>播放速度倍率（1 = 原速；1.5 = 快 50%）。</summary>
    public double Rate { get; init; } = 1;
    public Dictionary<string, Track> Tracks { get; init; } = new();
    public ClipEvent[] Events { get; init; } = Array.Empty<ClipEvent>();
}

/// <summary>播放動畫並觸發事件。</summary>
public sealed class AnimationPlayer
{
    public Clip? Current { get; private set; }
    public double Time { get; private set; }
    public bool Finished { get; private set; }
    public int LoopCount { get; private set; }
    private double _lastEventTime;

    public Func<string, Clip?>? Resolver { get; set; }

    public bool IsPlaying(string name) => Current?.Name == name;

    public void Play(Clip clip, bool restart = false)
    {
        if (!restart && Current == clip && !Finished) return;
        Current = clip;
        Time = 0;
        Finished = false;
        LoopCount = 0;
        _lastEventTime = -1e-6;
    }

    /// <summary>跳到目前動畫的某個時間點（不觸發之前的事件）。編輯器換定義時用來接著播。</summary>
    public void Seek(double time)
    {
        if (Current == null) return;
        Time = Math.Clamp(time, 0, Current.Length);
        _lastEventTime = Time;
        Finished = false;
    }

    public void Update(double dt, Action<ClipEvent>? onEvent)
    {
        var c = Current;
        if (c == null) return;
        if (Finished)
        {
            return;
        }
        double newTime = Time + dt * c.Rate;
        if (c.Loop && c.Length > 0)
        {
            while (newTime >= c.Length)
            {
                FireEvents(c, _lastEventTime, c.Length, onEvent);
                newTime -= c.Length;
                _lastEventTime = -1e-6;
                LoopCount++;
            }
            FireEvents(c, _lastEventTime, newTime, onEvent);
            _lastEventTime = newTime;
            Time = newTime;
        }
        else
        {
            if (newTime >= c.Length)
            {
                FireEvents(c, _lastEventTime, c.Length + 1e-6, onEvent);
                Time = c.Length;
                Finished = true;
                if (c.Next != null && Resolver?.Invoke(c.Next) is { } next)
                {
                    double overflow = (newTime - c.Length) / Math.Max(0.01, c.Rate);
                    Play(next, true);
                    if (overflow > 0) Update(overflow, onEvent);
                }
            }
            else
            {
                FireEvents(c, _lastEventTime, newTime, onEvent);
                _lastEventTime = newTime;
                Time = newTime;
            }
        }
    }

    private static void FireEvents(Clip c, double from, double to, Action<ClipEvent>? onEvent)
    {
        if (onEvent == null) return;
        foreach (var e in c.Events)
            if (e.T > from && e.T <= to) onEvent(e);
    }

    /// <summary>取樣用的時間（若有設定 fps，會量化）。</summary>
    public double SampleTime
    {
        get
        {
            var c = Current;
            if (c == null) return 0;
            return c.Fps > 0 ? Math.Floor(Time * c.Fps + 1e-6) / c.Fps : Time;
        }
    }

    public bool Has(string channel) => Current?.Tracks.ContainsKey(channel) == true;

    public double Num(string channel, double fallback)
        => Current != null && Current.Tracks.TryGetValue(channel, out var t) && !t.IsDiscrete ? t.SampleNum(SampleTime) : fallback;

    public string? Str(string channel)
        => Current != null && Current.Tracks.TryGetValue(channel, out var t) && t.IsDiscrete ? t.SampleStr(SampleTime) : null;

    /// <summary>此 clip 的 drive 通道在一個循環中的積分（以實際秒數計，用來估算每跳一次前進多遠）。</summary>
    public static double DriveIntegral(Clip clip)
    {
        double rate = Math.Max(0.01, clip.Rate);
        if (!clip.Tracks.TryGetValue("drive", out var tr) || tr.IsDiscrete) return clip.Length / rate;
        double sum = 0;
        const int n = 200;
        for (int i = 0; i < n; i++) sum += tr.SampleNum((i + 0.5) / n * clip.Length);
        return sum / n * clip.Length / rate;
    }
}
