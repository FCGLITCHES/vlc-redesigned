using Avalonia;
using Avalonia.Media;
using System.Windows.Media;

namespace System.Windows.Media.Animation
{
    public enum EasingMode { EaseIn, EaseOut, EaseInOut }
    public enum HandoffBehavior { SnapshotAndReplace, Compose }
    public enum FillBehavior { HoldEnd, Stop }

    public interface IEasingFunction { double Ease(double t); }

    public abstract class EasingFunctionBase : IEasingFunction
    {
        public EasingMode EasingMode { get; set; } = EasingMode.EaseOut;
        protected abstract double In(double t);
        public double Ease(double t) => EasingMode switch
        {
            EasingMode.EaseIn => In(t),
            EasingMode.EaseOut => 1 - In(1 - t),
            _ => t < 0.5 ? In(t * 2) / 2 : 1 - In(2 - t * 2) / 2,
        };
    }
    public sealed class QuadraticEase : EasingFunctionBase { protected override double In(double t) => t * t; }
    public sealed class CubicEase : EasingFunctionBase { protected override double In(double t) => t * t * t; }
    public sealed class SineEase : EasingFunctionBase { protected override double In(double t) => 1 - Math.Sin(Math.PI / 2 * (1 - t)); }

    public readonly record struct RepeatBehavior(double Count) { public static RepeatBehavior Forever => new(double.PositiveInfinity); }

    public abstract class Timeline
    {
        public TimeSpan Duration { get; set; }
        public TimeSpan? BeginTime { get; set; }
        public IEasingFunction? EasingFunction { get; set; }
        public FillBehavior FillBehavior { get; set; }
        public bool AutoReverse { get; set; }
        public RepeatBehavior RepeatBehavior { get; set; } = new(1);
        public event EventHandler? Completed;
        internal void End() => Completed?.Invoke(this, EventArgs.Empty);
        internal abstract object At(double t, object? start);
        public void Freeze() { }
    }

    public sealed class DoubleAnimation : Timeline
    {
        public DoubleAnimation() { }
        public DoubleAnimation(double to, TimeSpan duration) => (To, Duration) = (to, duration);
        public DoubleAnimation(double from, double to, TimeSpan duration) => (From, To, Duration) = (from, to, duration);
        public double? From { get; set; }
        public double? To { get; set; }
        internal override object At(double t, object? start)
        {
            double a = From ?? (start is double d && double.IsFinite(d) ? d : 0), b = To ?? a;
            return a + (b - a) * t;
        }
    }

    public sealed class ColorAnimation : Timeline
    {
        public ColorAnimation() { }
        public ColorAnimation(Color to, TimeSpan duration) => (To, Duration) = (to, duration);
        public ColorAnimation(Color from, Color to, TimeSpan duration) => (From, To, Duration) = (from, to, duration);
        public Color? From { get; set; }
        public Color? To { get; set; }
        internal override object At(double t, object? start)
        {
            Color a = From ?? (start is Color c ? c : default), b = To ?? a;
            byte M(byte x, byte y) => (byte)Math.Clamp(Math.Round(x + (y - x) * t), 0, 255);
            return Color.FromArgb(M(a.A, b.A), M(a.R, b.R), M(a.G, b.G), M(a.B, b.B));
        }
    }

    /// <summary>Runs animations on the frame tick, one per property; a new one takes over from where the last one was.</summary>
    internal static class Animator
    {
        private sealed class Run
        {
            public required AvaloniaObject On;
            public required AvaloniaProperty What;
            public required Timeline Line;
            public object? Start;
            public TimeSpan Since;
        }

        private static readonly List<Run> Runs = [];
        private static readonly Diagnostics.Stopwatch Clock = Diagnostics.Stopwatch.StartNew();
        private static bool _hooked;

        public static void Begin(AvaloniaObject on, AvaloniaProperty what, Timeline? line)
        {
            Runs.RemoveAll(r => ReferenceEquals(r.On, on) && r.What == what);
            if (line == null) return;
            var run = new Run { On = on, What = what, Line = line, Start = on.GetValue(what), Since = Clock.Elapsed };
            Runs.Add(run);
            if (line.BeginTime is null) on.SetValue(what, line.At(0, run.Start));
            if (!_hooked) { CompositionTarget.Rendering += Tick; _hooked = true; }
        }

        private static void Tick(object? sender, EventArgs e)
        {
            foreach (var r in Runs.ToList())
            {
                // Replaced or stopped by an earlier one's end.
                if (!Runs.Contains(r)) continue;
                var t = Clock.Elapsed - r.Since - (r.Line.BeginTime ?? TimeSpan.Zero);
                if (t < TimeSpan.Zero) continue;
                double one = r.Line.Duration.TotalMilliseconds, p = one <= 0 ? 1 : t.TotalMilliseconds / one;
                double legs = r.Line.AutoReverse ? 2 : 1;
                bool over = one <= 0 || p >= legs * r.Line.RepeatBehavior.Count;
                double x = over ? (r.Line.AutoReverse ? 0 : 1) : p % legs;
                if (x > 1) x = 2 - x;
                r.On.SetValue(r.What, r.Line.At(r.Line.EasingFunction?.Ease(x) ?? x, r.Start));
                if (!over) continue;
                Runs.Remove(r);
                if (r.Line.FillBehavior == FillBehavior.Stop) r.On.SetValue(r.What, r.Start);
                r.Line.End();
            }
            if (Runs.Count == 0 && _hooked) { CompositionTarget.Rendering -= Tick; _hooked = false; }
        }
    }
}

namespace VlcRedesign
{
    public static class AnimationExtensions
    {
        extension(AvaloniaObject o)
        {
            public void BeginAnimation(AvaloniaProperty p, System.Windows.Media.Animation.Timeline? t) => System.Windows.Media.Animation.Animator.Begin(o, p, t);
            public void BeginAnimation(AvaloniaProperty p, System.Windows.Media.Animation.Timeline? t, System.Windows.Media.Animation.HandoffBehavior h) => System.Windows.Media.Animation.Animator.Begin(o, p, t);
        }
    }
}
