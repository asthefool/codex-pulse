using static CodexPulse.UI;
namespace CodexPulse;

// 原始 TextBlock 负责测量、读屏和最终显示。仅在过渡期间叠加发生变化的字位。
sealed class RollingValue : Grid
{
    readonly TextBlock label;
    readonly Canvas layer = new() { IsHitTestVisible = false, ClipToBounds = true };
    readonly bool frequent;
    string? pending;
    internal bool Moving => layer.Children.Count > 0;

    public RollingValue(TextBlock number, string? previous = null, bool frequent = false)
    {
        label = number;
        this.frequent = frequent;
        Children.Add(number);
        Children.Add(layer);
        pending = previous;
        Loaded += (_, _) => Roll();
    }

    public void Update(string value)
    {
        if (label.Text == value) return;
        pending = label.Text;
        label.Text = value;
        if (!IsLoaded) return;
        // 等新字形完成排版，按实际字宽定位小数点和后缀。
        Dispatcher.InvokeAsync(Roll, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    void Roll()
    {
        if (pending is not string old) return;
        pending = null;
        string next = label.Text;
        layer.Children.Clear();
        label.Opacity = 1;
        if (!Motion.On || !IsVisible || old == next || old.Length == 0 || next.Length == 0 ||
            !label.IsArrangeValid || label.ActualWidth < 1) return;

        bool sameFormat = old.Length == next.Length &&
            old.Zip(next).All(pair => pair.First == pair.Second ||
                char.IsDigit(pair.First) && char.IsDigit(pair.Second));
        int count = sameFormat ? next.Length : 1;
        // 概览约每 155 ms 可能有一次新采样。相邻数字隔开一个字高，留出停稳时间。
        double distance = frequent ? label.ActualHeight * .88 : label.FontSize * .64;
        double x = 0;
        for (int i = 0; i < count; i++)
        {
            string from = sameFormat ? old[i].ToString() : old;
            string to = sameFormat ? next[i].ToString() : next;
            var digit = Glyph(to, x);
            digit.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double left = x;
            x += digit.DesiredSize.Width;
            if (from == to) continue;
            var prior = Glyph(from, left);
            double offset = from[0] > to[0] ? -distance : distance;
            var enter = new TranslateTransform();
            var leave = new TranslateTransform();
            digit.RenderTransform = enter;
            prior.RenderTransform = leave;
            int duration = frequent ? 112 + Math.Min(i, 4) * 4 : 165 + i * 9;
            var lastDigit = Motion.Glide(offset, 0, duration);
            if (i == count - 1 || next.AsSpan(i + 1).SequenceEqual(old.AsSpan(i + 1)))
                lastDigit.Completed += (_, _) =>
                {
                    if (layer.Children.Contains(digit))
                    {
                        label.Opacity = 1;
                        layer.Children.Clear();
                    }
                };
            enter.BeginAnimation(TranslateTransform.YProperty, lastDigit);
            digit.BeginAnimation(OpacityProperty, Motion.Ease(0, 1, duration));
            leave.BeginAnimation(TranslateTransform.YProperty, Motion.Glide(0, -offset, duration));
            prior.Opacity = 0;
            prior.BeginAnimation(OpacityProperty, Motion.Ease(1, 0, frequent ? 82 : 120));
        }
        label.Opacity = 0;
    }

    TextBlock Glyph(string value, double left)
    {
        var glyph = T(value, label.FontSize);
        glyph.FontFamily = label.FontFamily;
        glyph.FontWeight = label.FontWeight;
        glyph.Foreground = label.Foreground;
        Canvas.SetLeft(glyph, left);
        Canvas.SetTop(glyph, (ActualHeight - label.ActualHeight) / 2);
        layer.Children.Add(glyph);
        return glyph;
    }
}
