using AlUmmahNow.Studio.Widgets;
using SkiaSharp;

namespace AlUmmahNow.Studio.Widgets.Drawing;

/// <summary>How a widget is drawn, apart from what it says.</summary>
/// <param name="Opacity">Of the panel only, 0 to 1. Text and charts are always solid.</param>
/// <param name="Tools">The pointer is over it, or it has the keyboard: its three buttons show</param>
/// <param name="Hot">The place under the pointer: its number in <see cref="WidgetPainter.Targets"/></param>
public readonly record struct WidgetLook(bool Dark, float Opacity, bool Tools = false, int Hot = -1, bool Busy = false);

/// <summary>A place on a widget that can be pressed, in effective pixels from the panel's corner.</summary>
public readonly record struct WidgetTarget(WidgetAction Action, SKRect Area, WidgetClip? Clip = null);

/// <summary>
/// Draws a widget onto a transparent canvas, in effective pixels; the canvas is scaled for the screen. The panel stands
/// <see cref="Halo"/> inside the picture, which leaves room for its shadow. Nothing here knows of windows: the desktop, the
/// app's previews and the review pictures are the same drawing.
/// </summary>
public static class WidgetPainter
{
    public const int Halo = 12;
    private const float Radius = 22;
    private const float ToolSize = 30;

    /// <summary>The buttons at the end of the top line.</summary>
    public static readonly IReadOnlyList<WidgetAction> Tools = [WidgetAction.Refresh, WidgetAction.Open, WidgetAction.Menu];

    /// <summary>The whole picture's size in effective pixels, shadow included.</summary>
    public static (int Width, int Height) PictureOf(WidgetSize size)
    {
        var (width, height) = WidgetPlacer.SizeOf(size);
        return (width + 2 * Halo, height + 2 * Halo);
    }

    /// <param name="pictures">The videos' pictures, those that are there</param>
    public static SKImage Render(WidgetFace face, WidgetLook look, float scale, Func<Uri, SKImage?>? pictures = null)
    {
        var (width, height) = PictureOf(face.Size);
        using var surface = SKSurface.Create(new SKImageInfo((int)Math.Round(width * scale), (int)Math.Round(height * scale), SKColorType.Bgra8888, SKAlphaType.Premul));
        surface.Canvas.Clear(SKColors.Transparent);
        Paint(surface.Canvas, face, look, scale, pictures);
        return surface.Snapshot();
    }

    public static void Paint(SKCanvas canvas, WidgetFace face, WidgetLook look, float scale, Func<Uri, SKImage?>? pictures = null)
    {
        canvas.Save();
        canvas.Scale(scale);
        canvas.Translate(Halo, Halo);
        new Drawing(canvas, face, look, scale, pictures).All();
        canvas.Restore();
    }

    /// <summary>What can be pressed: the buttons of the top line while they show, then the message's button or the videos.</summary>
    public static IReadOnlyList<WidgetTarget> Targets(WidgetFace face, bool tools)
    {
        var targets = new List<WidgetTarget>();
        if (tools)
            for (var i = 0; i < Tools.Count; i++) targets.Add(new WidgetTarget(Tools[i], ToolArea(face, i)));
        if (face.Message is { Button: not null } message) targets.Add(new WidgetTarget(message.Action, ButtonArea(face, message)));
        else if (face.Message is null)
            for (var i = 0; i < face.Clips.Count; i++)
                if (face.Clips[i].VideoId is not null) targets.Add(new WidgetTarget(WidgetAction.OpenVideo, ClipArea(face, i), face.Clips[i]));
        return targets;
    }

    private static SKRect ToolArea(WidgetFace face, int index)
    {
        var (width, _) = WidgetPlacer.SizeOf(face.Size);
        var fromEnd = 11 + (Tools.Count - 1 - index) * (ToolSize + 2);
        var left = face.RightToLeft ? fromEnd : width - fromEnd - ToolSize;
        return SKRect.Create(left, 12, ToolSize, ToolSize);
    }

    private static float Pad(WidgetFace face) => face.Size == WidgetSize.Small ? 18 : 22;

    private static SKRect ButtonArea(WidgetFace face, WidgetMessage message)
    {
        var (width, height) = WidgetPlacer.SizeOf(face.Size);
        var w = Math.Min(width - 2 * Pad(face), WidgetText.Width(message.Button!, 15, TextWeight.SemiBold) + 32);
        // Under the text, which on a panel with a disc starts beside it
        var x = Pad(face) + (face.Size == WidgetSize.Small ? 0 : 64);
        var top = face.Size == WidgetSize.Large ? height * 0.62f : height - Pad(face) - 36;
        return SKRect.Create(face.RightToLeft ? width - x - w : x, top, w, 36);
    }

    /// <summary>A video's whole line. It is as wide as the panel, a little over the text on both sides.</summary>
    private static SKRect ClipArea(WidgetFace face, int index)
    {
        var (width, _) = WidgetPlacer.SizeOf(face.Size);
        var large = face.Size == WidgetSize.Large;
        // With two lines at the top there is a little less room for each
        var owned = face.Owner is not null;
        var step = large ? owned ? 65f : 67f : owned ? 54f : 56f;
        return face.Kind == WidgetKind.Latest
            ? SKRect.Create(12, owned ? 51 : 46, width - 24, large ? 120 : owned ? 95 : 100)
            : SKRect.Create(12, (owned ? 54 : 46) + index * step, width - 24, step);
    }

    private sealed class Drawing(SKCanvas canvas, WidgetFace face, WidgetLook look, float scale, Func<Uri, SKImage?>? pictures)
    {
        private readonly WidgetPalette _p = WidgetPalette.Of(look.Dark, look.Opacity);
        private readonly bool _rtl = face.RightToLeft;
        private readonly float _w = WidgetPlacer.SizeOf(face.Size).Width;
        private readonly float _h = WidgetPlacer.SizeOf(face.Size).Height;
        private readonly float _pad = Pad(face);
        private readonly IReadOnlyList<WidgetTarget> _targets = Targets(face, look.Tools);

        /// <summary>The figures stand this much lower under two lines at the top.</summary>
        private readonly float _lower = face.Owner is null ? 0 : face.Size == WidgetSize.Small ? 6 : 5;
        private bool Small => face.Size == WidgetSize.Small;
        private bool Large => face.Size == WidgetSize.Large;

        /// <summary>One physical pixel</summary>
        private float Hair => 1 / scale;
        private bool IsHot(WidgetAction action) => look.Hot >= 0 && look.Hot < _targets.Count && _targets[look.Hot].Action == action;

        public void All()
        {
            Panel();
            Header();
            if (face.Loading) Skeleton();
            else if (face.Message is { } message) Message(message);
            else if (face.Kind == WidgetKind.Latest) Latest();
            else if (face.Kind == WidgetKind.Top) Top();
            else if (face.Kind == WidgetKind.Live) Live();
            else if (face.Groups.Count > 0) Groups();
            else Figures();
        }

        // ---- The panel ----

        private void Panel()
        {
            var rect = new SKRect(0, 0, _w, _h);
            using var shape = new SKRoundRect(rect, Radius);
            // The shadow lies outside the panel only, so a translucent panel is not darkened by its own shadow
            canvas.Save();
            canvas.ClipRoundRect(shape, SKClipOperation.Difference, antialias: true);
            using (var shadow = new SKPaint { IsAntialias = true, Color = SKColors.Black.WithAlpha(look.Dark ? (byte)110 : (byte)70), MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 4.5f) })
            {
                using var cast = new SKRoundRect(new SKRect(1, 3, _w - 1, _h + 2), Radius);
                canvas.DrawRoundRect(cast, shadow);
            }
            canvas.Restore();

            canvas.Save();
            canvas.ClipRoundRect(shape, SKClipOperation.Intersect, antialias: true);
            using (var fill = new SKPaint { Color = _p.Surface.WithAlpha((byte)Math.Round(255 * look.Opacity)) }) canvas.DrawRect(rect, fill);
            Lattice();
            // The lantern's light, from the corner the label starts in
            var lamp = new SKPoint(X(0), 0);
            using (var light = new SKPaint { IsAntialias = true, Shader = SKShader.CreateRadialGradient(lamp, _w * 0.72f, [_p.Accent.WithAlpha(look.Dark ? (byte)20 : (byte)16), _p.Accent.WithAlpha(0)], SKShaderTileMode.Clamp) })
                canvas.DrawRect(rect, light);
            canvas.Restore();

            // The gold edge along the top that fades into the outline, as on the app's cards
            using var edge = new SKPaint
            {
                IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = Math.Max(1, Hair),
                Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, _h),
                    look.Dark ? [_p.Accent.WithAlpha(190), _p.Motif.WithAlpha(64), _p.TextMuted.WithAlpha(46)] : [_p.Motif.WithAlpha(230), _p.Motif.WithAlpha(120), _p.Outline.WithAlpha(80)],
                    [0, 0.35f, 1], SKShaderTileMode.Clamp),
            };
            using var line = new SKRoundRect(SKRect.Inflate(rect, -0.5f, -0.5f), Radius - 0.5f);
            canvas.DrawRoundRect(line, edge);
        }

        /// <summary>The eight-fold star lattice of the Fanous lantern, cut into the far corner and gone before it reaches a word.</summary>
        private void Lattice()
        {
            const float cell = 46;
            using var stars = new SKPath();
            for (var row = 0; row < 5; row++)
                for (var column = 0; column < 7; column++)
                {
                    var centre = new SKPoint(X(_w - 6 - column * cell), 6 + row * cell);
                    for (var turn = 0; turn < 2; turn++)
                        for (var corner = 0; corner <= 4; corner++)
                        {
                            var angle = Math.PI / 4 * turn + Math.PI / 2 * corner;
                            var point = new SKPoint(centre.X + (float)Math.Cos(angle) * cell / 2, centre.Y + (float)Math.Sin(angle) * cell / 2);
                            if (corner == 0) stars.MoveTo(point);
                            else stars.LineTo(point);
                        }
                }
            using var ink = new SKPaint
            {
                IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1,
                Shader = SKShader.CreateRadialGradient(new SKPoint(X(_w), 0), Large ? 230 : 170, [_p.Motif.WithAlpha(look.Dark ? (byte)46 : (byte)84), _p.Motif.WithAlpha(0)], SKShaderTileMode.Clamp),
            };
            canvas.DrawPath(stars, ink);
        }

        // ---- The top line ----

        private void Header()
        {
            var owner = face.Owner;
            var middle = owner is null ? 27f : 23f;
            var sign = face.Kind switch
            {
                WidgetKind.Channel => WidgetSign.Channel, WidgetKind.Views => WidgetSign.Eye, WidgetKind.Subscribers => WidgetSign.People, WidgetKind.WatchTime => WidgetSign.Watch,
                WidgetKind.Latest => WidgetSign.Film, WidgetKind.Top => WidgetSign.Rank, WidgetKind.Live => WidgetSign.Air, _ => WidgetSign.Globe,
            };
            if (owner is null) Sign(sign, new SKPoint(X(_pad + 9), middle), 18, look.Dark ? _p.Accent : _p.Edge);
            else Logo(owner, new SKPoint(X(_pad + LogoSize / 2 - 2), 31));
            var end = look.Tools ? _w - 11 - Tools.Count * (ToolSize + 2) - 4 : _w - _pad;
            if (look.Tools)
                for (var i = 0; i < Tools.Count; i++) Tool(Tools[i], ToolArea(face, i));

            var at = _pad + (owner is null ? 26f : LogoSize + 7);
            // A small overview is named by its channel, which needs all of the first line: the time goes to the second
            var second = owner is not null && Small && face.Kind == WidgetKind.Channel && !look.Tools && face.Stamp is not null;
            if (second && face.Stamp is { } late)
            {
                TextToEnd(late.Text, end, middle + 23.5f, 12.5f, TextWeight.Regular, late.Sign == WidgetSign.Clock ? _p.TextMuted : _p.TextSecondary);
                if (late.Sign != WidgetSign.Clock) Sign(late.Sign, new SKPoint(X(end - WidgetText.Width(late.Text, 12.5f, TextWeight.Regular) - 12), middle + 19), 12, _p.TextSecondary);
            }

            if (owner is not null) Fitted(owner.Line, at, middle + 23.5f, 13, TextWeight.Medium, _p.TextSecondary, end - at - (second ? StampWidth(face.Stamp!.Text) - (face.Stamp.Sign == WidgetSign.Clock ? 14 : 0) : 0));
            var label = WidgetText.Width(face.Label, 15.5f, TextWeight.SemiBold);
            if (!look.Tools && !second && face.Stamp is { } stamp)
            {
                // Always when the figures are from; in words where the widget is wide enough
                var words = !Small && at + label + 16 + StampWidth(stamp.Long) <= end - (face.Context.Length > 0 ? 12 + WidgetText.Width(face.Context, 14, TextWeight.Regular) : 0);
                var text = words ? stamp.Long : stamp.Text;
                var quiet = stamp.Sign == WidgetSign.Clock;
                TextToEnd(text, end, middle + 4.5f, 12.5f, quiet ? TextWeight.Regular : TextWeight.Medium, quiet ? _p.TextMuted : _p.TextSecondary);
                // A small widget's name comes before the clock beside the time
                var signed = !quiet || (!words && at + label + 12 + StampWidth(text) <= end);
                if (signed) Sign(stamp.Sign, new SKPoint(X(end - WidgetText.Width(text, 12.5f, quiet ? TextWeight.Regular : TextWeight.Medium) - 12), middle), 12, quiet ? _p.TextMuted : _p.TextSecondary);
                end -= signed ? StampWidth(text) + 8 : WidgetText.Width(text, 12.5f, TextWeight.Medium) + 8;
            }

            if (face.OnAir is { } air && end - at > 60) at += Pill(air, at, middle) + 9;
            // With the buttons a narrow widget may have no room for its name: its sign stays
            if (end - at >= Math.Min(label, 54)) at += Fitted(face.Label, at, middle + 5.5f, 15.5f, TextWeight.SemiBold, _p.Text, end - at);
            if (Small) return;
            foreach (var context in new[] { face.LongContext, face.Context })
            {
                if (context is not { Length: > 0 } || at + 9 + WidgetText.Width(context, 14, TextWeight.Regular) > end) continue;
                Text(context, at + 9, middle + 5, 14, TextWeight.Regular, _p.TextMuted);
                break;
            }
        }

        private const float LogoSize = 32;

        /// <summary>The channel's round logo; its initials on gold until it is there, as in the app.</summary>
        private void Logo(WidgetOwnerLine owner, SKPoint at)
        {
            const float radius = LogoSize / 2;
            if (owner.Logo is { } uri && pictures?.Invoke(uri) is { } picture)
            {
                using var round = new SKPath();
                round.AddCircle(at.X, at.Y, radius);
                var side = Math.Min(picture.Width, picture.Height);
                canvas.Save();
                canvas.ClipPath(round, SKClipOperation.Intersect, antialias: true);
                canvas.DrawImage(picture, SKRect.Create((picture.Width - side) / 2f, (picture.Height - side) / 2f, side, side), SKRect.Create(at.X - radius, at.Y - radius, LogoSize, LogoSize), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
                canvas.Restore();
            }
            else
            {
                var night = WidgetPalette.Night;
                using (var gold = new SKPaint { IsAntialias = true, Shader = SKShader.CreateLinearGradient(new SKPoint(0, at.Y - radius), new SKPoint(0, at.Y + radius), [night.Glow, night.Accent], SKShaderTileMode.Clamp) }) canvas.DrawCircle(at, radius, gold);
                var size = owner.Initials.Length > 1 ? 12.5f : 15f;
                var letters = WidgetText.Shape(owner.Initials, size, TextWeight.SemiBold, _rtl);
                using var ink = new SKPaint { IsAntialias = true, Color = _p.OnPrimary };
                letters.Draw(canvas, at.X - letters.Width / 2, at.Y + size * 0.36f, ink);
            }

            using var ring = Stroke(_p.Motif.WithAlpha(look.Dark ? (byte)150 : (byte)200), 1.2f);
            canvas.DrawCircle(at, radius, ring);
        }

        private static float StampWidth(string text) => WidgetText.Width(text, 12.5f, TextWeight.Medium) + 20;

        private float Pill(string text, float start, float middle)
        {
            var width = WidgetText.Width(text, 12.5f, TextWeight.SemiBold) + 28;
            var area = Mirrored(SKRect.Create(start, middle - 11, width, 22));
            if (look.Dark)
            {
                using var glow = new SKPaint { IsAntialias = true, Color = _p.Live.WithAlpha(90), MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 6) };
                canvas.DrawRoundRect(area, 11, 11, glow);
            }

            using (var fill = new SKPaint { IsAntialias = true, Color = _p.Live }) canvas.DrawRoundRect(area, 11, 11, fill);
            using (var dot = new SKPaint { IsAntialias = true, Color = _p.OnLive }) canvas.DrawCircle(X(start + 11), middle, 3.2f, dot);
            Text(text, start + 19, middle + 4.4f, 12.5f, TextWeight.SemiBold, _p.OnLive);
            return width;
        }

        private void Tool(WidgetAction action, SKRect area)
        {
            var hot = IsHot(action);
            if (hot)
            {
                using var back = new SKPaint { IsAntialias = true, Color = _p.Outline.WithAlpha(look.Dark ? (byte)90 : (byte)60) };
                canvas.DrawRoundRect(area, 8, 8, back);
            }

            using var ink = Stroke(hot ? _p.Text : _p.TextSecondary, 1.6f);
            using var fill = new SKPaint { IsAntialias = true, Color = ink.Color };
            var (x, y) = (area.MidX, area.MidY);
            switch (action)
            {
                case WidgetAction.Refresh:
                    using (var arc = new SKPath())
                    {
                        arc.AddArc(SKRect.Create(x - 6, y - 6, 12, 12), -50, 290);
                        ink.Color = look.Busy ? ink.Color.WithAlpha(110) : ink.Color;
                        canvas.DrawPath(arc, ink);
                    }
                    fill.Color = ink.Color;
                    Shape(fill, (x + 1.4f, y - 8.2f), (x + 7.2f, y - 6.6f), (x + 3, y - 1.8f));
                    break;
                case WidgetAction.Open:
                    var side = _rtl ? -1 : 1;
                    Lines(ink, (x - side * 1, y - 5), (x - side * 5.5f, y - 5), (x - side * 5.5f, y + 5.5f), (x + side * 5, y + 5.5f), (x + side * 5, y + 1));
                    Lines(ink, (x + side * 2.5f, y - 6.5f), (x + side * 6.5f, y - 6.5f), (x + side * 6.5f, y - 2.5f));
                    Lines(ink, (x + side * 6.2f, y - 6.2f), (x - side * 0.5f, y + 0.5f));
                    break;
                default:
                    for (var i = -1; i <= 1; i++) canvas.DrawCircle(x + i * 5.2f, y, 1.6f, fill);
                    break;
            }
        }

        // ---- Figures ----

        private void Figures()
        {
            if (face.Headline is not { } headline) return;
            var baseline = (Large ? 112f : Small ? 90f : 98f) + _lower;
            Headline(headline, face.Aside, baseline);
            if (Small)
            {
                if (face.Aside is { } aside) SmallAside(aside, 118 + _lower);
                if (face.Stats.Count > 0) SmallStats();
                else Chart(new SKRect(_pad, 140 + _lower, _w - _pad, _h - 20), labels: false);
                return;
            }

            if (!Large && face.Stats.Count > 0) Tiles(face.Stats, 122 + _lower, 200 + _lower, face.Stats.Count);
            else if (!Large) Chart(new SKRect(_pad, 124 + _lower, _w - _pad, 184), labels: true);
            else
            {
                Chart(new SKRect(_pad, 154, _w - _pad, 262), labels: true);
                var columns = face.Stats.Count <= 4 ? 2 : 3;
                var rows = (face.Stats.Count + columns - 1) / columns;
                for (var row = 0; row < rows; row++)
                {
                    var top = 300 + row * 74f;
                    Rule(top);
                    Tiles(face.Stats.Skip(row * columns).Take(columns).ToList(), top + 6, top + 74, columns);
                }
            }
        }

        private void Rule(float y)
        {
            using var rule = Stroke(_p.Outline.WithAlpha(60), Math.Max(1, Hair));
            canvas.DrawLine(_pad, y, _w - _pad, y, rule);
        }

        /// <summary>The number, and at the other side what it is compared with.</summary>
        private void Headline(WidgetHeadline headline, WidgetAside? aside, float baseline)
        {
            var size = Large ? 62f : Small ? 45f : 54f;
            var end = _w - _pad;
            var beside = Small || aside is null ? 0 : AsideWidth(aside);
            // A long figure gets smaller, never cut and never into its neighbour
            var room = end - _pad - (beside > 0 ? beside + 18 : 0);
            // What follows it first: the number is what the widget is for
            var lesser = headline.After.Length > 3 ? 0.4f : 0.5f;
            var width = HeadlineWidth(headline, size, lesser);
            if (width > room && headline.After.Length > 0)
            {
                lesser = Math.Max(0.3f, lesser * (room - WidgetText.Width(headline.Number, size, TextWeight.SemiBold)) / Math.Max(1, width - WidgetText.Width(headline.Number, size, TextWeight.SemiBold)));
                width = HeadlineWidth(headline, size, lesser);
            }

            if (width > room) size *= room / width;
            var at = _pad - size * 0.03f;
            at += Text(headline.Number, at, baseline, size, TextWeight.SemiBold, _p.Text) + 2;
            if (headline.After.Length > 0) Text(headline.After.Trim(' ', '\u00A0'), at + Space(headline, size), baseline, size * lesser, TextWeight.SemiBold, _p.TextMuted);
            if (Small || aside is null) return;
            TextToEnd(aside.Caption, end, baseline, CaptionSize, TextWeight.Regular, _p.TextMuted);
            if (aside.Figure.Length == 0) return;
            TextToEnd(aside.Figure, end, baseline - 21, FigureSize, TextWeight.SemiBold, Of(aside.Tone));
            Sign(aside.Sign, new SKPoint(X(end - WidgetText.Width(aside.Figure, FigureSize, TextWeight.SemiBold) - 12), baseline - 27), 14, Of(aside.Tone));
        }

        private static float Space(WidgetHeadline h, float size) => h.After[0] is ' ' or '\u00A0' ? size * 0.12f : 0;

        private static float HeadlineWidth(WidgetHeadline h, float size, float lesser) =>
            WidgetText.Width(h.Number, size, TextWeight.SemiBold) + (h.After.Length > 0 ? 2 + Space(h, size) + WidgetText.Width(h.After.Trim(' ', '\u00A0'), size * lesser, TextWeight.SemiBold) : 0);

        private const float FigureSize = 18, CaptionSize = 13.5f;

        private static float AsideWidth(WidgetAside a) => Math.Max(
            WidgetText.Width(a.Figure, FigureSize, TextWeight.SemiBold) + (a.Sign == WidgetSign.None ? 0 : 20),
            WidgetText.Width(a.Caption, CaptionSize, TextWeight.Regular));

        private SKColor Of(WidgetTone tone) => tone switch { WidgetTone.Good => _p.Success, WidgetTone.Bad => _p.Error, _ => _p.TextSecondary };

        private void SmallAside(WidgetAside aside, float baseline)
        {
            var at = _pad;
            if (aside.Sign != WidgetSign.None)
            {
                Sign(aside.Sign, new SKPoint(X(at + 6), baseline - 5), 13, Of(aside.Tone));
                at += 17;
            }

            if (aside.Figure.Length > 0) at += Text(aside.Figure, at, baseline, 14.5f, TextWeight.SemiBold, Of(aside.Tone)) + 6;
            Fitted(aside.Caption, at, baseline, 14, TextWeight.Regular, _p.TextMuted, _w - _pad - at);
        }

        /// <summary>Two more figures in a small widget, a line each.</summary>
        private void SmallStats()
        {
            Rule(138 + _lower);
            for (var i = 0; i < face.Stats.Count; i++)
            {
                var stat = face.Stats[i];
                var baseline = 163 + _lower + i * (_lower > 0 ? 27f : 29f);
                var end = _w - _pad;
                TextToEnd(stat.Value, end, baseline, 15.5f, TextWeight.SemiBold, _p.Text);
                end -= WidgetText.Width(stat.Value, 15.5f, TextWeight.SemiBold) + 8;
                if (stat.Note is { } note && end - _pad - 24 - WidgetText.Width(note, 13, TextWeight.SemiBold) >= WidgetText.Width(stat.Label, 13.5f, TextWeight.Regular))
                {
                    TextToEnd(note, end, baseline, 13, TextWeight.SemiBold, Of(stat.Tone));
                    end -= WidgetText.Width(note, 13, TextWeight.SemiBold) + 9;
                    Sign(stat.Sign, new SKPoint(X(end), baseline - 4.5f), 10, Of(stat.Tone));
                    end -= 12;
                }

                Fitted(stat.Label, _pad, baseline, 13.5f, TextWeight.Regular, _p.TextMuted, end - _pad);
            }
        }

        /// <summary>Figures side by side: what it is, the figure, how it changed.</summary>
        private void Tiles(IReadOnlyList<WidgetStat> stats, float top, float bottom, int columns)
        {
            var step = (_w - 2 * _pad) / columns;
            using var rule = Stroke(_p.Outline.WithAlpha(60), Math.Max(1, Hair));
            for (var i = 0; i < stats.Count; i++)
            {
                var stat = stats[i];
                var left = _pad + i * step + (i == 0 ? 0 : 16);
                var room = step - (i == 0 ? 0 : 16) - (i == columns - 1 ? 0 : 12);
                if (i > 0) canvas.DrawLine(X(left - 16), top + 6, X(left - 16), bottom - 6, rule);
                Fitted(stat.Label, left, top + 17, 13, TextWeight.Regular, _p.TextMuted, room);
                var size = 21f;
                var value = WidgetText.Width(stat.Value, size, TextWeight.SemiBold);
                if (value > room) size *= room / value;
                Text(stat.Value, left, top + 42, size, TextWeight.SemiBold, _p.Text);
                if (stat.Note is not { } note) continue;
                // Beside the figure where there is room for it, else under it
                var noted = WidgetText.Width(note, 13, TextWeight.SemiBold) + (stat.Sign == WidgetSign.None ? 0 : 14);
                var beside = columns == 2 && value + 10 + noted <= room;
                var (at, line) = beside ? (left + value + 10, top + 42) : (left, top + 62);
                if (stat.Sign != WidgetSign.None)
                {
                    Sign(stat.Sign, new SKPoint(X(at + 5), line - 4.5f), 10.5f, Of(stat.Tone));
                    at += 14;
                }

                Text(note, at, line, 13, stat.Sign == WidgetSign.None ? TextWeight.Regular : TextWeight.SemiBold, stat.Sign == WidgetSign.None ? _p.TextMuted : Of(stat.Tone));
            }
        }

        private void Groups()
        {
            var titled = face.Groups.Count > 1;
            var count = face.Groups.Sum(g => g.Rows.Count);
            var top = titled ? face.Owner is null ? 50f : 56f : face.Owner is null ? 56f : 60f;
            var spare = _h - _pad - top - (titled ? face.Groups.Count * 27 + (face.Groups.Count - 1) * 10 : 0);
            var step = Math.Min(titled ? 27 : 31, spare / count);
            var rows = face.Groups.SelectMany(g => g.Rows).ToList();
            var values = rows.Max(r => WidgetText.Width(r.Value, 14, TextWeight.SemiBold));
            var notes = rows.Max(r => r.Note is null ? 0 : WidgetText.Width(r.Note, 13, TextWeight.Regular)) + 14;
            var names = Math.Min(_w * 0.36f, rows.Max(r => WidgetText.Width(r.Name, 14, TextWeight.Regular)));
            // A full track is all of the views, so the bar and the figure beside it say the same thing
            foreach (var group in face.Groups)
            {
                if (titled)
                {
                    Text(group.Title, _pad, top + 17, 13, TextWeight.SemiBold, look.Dark ? _p.Motif : _p.Edge);
                    top += 27;
                }

                foreach (var row in group.Rows)
                {
                    var baseline = top + step / 2 + 5;
                    Fitted(row.Name, _pad, baseline, 14, TextWeight.Regular, _p.TextSecondary, names);
                    TextToEnd(row.Value, _w - _pad, baseline, 14, TextWeight.SemiBold, _p.Text);
                    if (row.Note is { } note) TextToEnd(note, _w - _pad - values - 12, baseline, 13, TextWeight.Regular, _p.TextMuted);
                    Bar(new SKRect(_pad + names + 14, baseline - 8, _w - _pad - values - notes - 12, baseline - 2), (float)row.Share, _p.Accent);
                    top += step;
                }

                top += 10;
            }
        }

        private void Bar(SKRect track, float share, SKColor ink)
        {
            var radius = track.Height / 2;
            using (var back = new SKPaint { IsAntialias = true, Color = _p.Outline.WithAlpha(look.Dark ? (byte)56 : (byte)50) }) canvas.DrawRoundRect(Mirrored(track), radius, radius, back);
            if (share <= 0) return;
            var filled = Mirrored(SKRect.Create(track.Left, track.Top, Math.Max(track.Height, track.Width * Math.Min(1, share)), track.Height));
            using var paint = new SKPaint { IsAntialias = true, Shader = SKShader.CreateLinearGradient(new SKPoint(0, track.Top), new SKPoint(0, track.Bottom), Lit(ink), SKShaderTileMode.Clamp) };
            canvas.DrawRoundRect(filled, radius, radius, paint);
        }

        /// <summary>Light on the top of a bar, its own colour at the foot: what gives it body.</summary>
        private SKColor[] Lit(SKColor ink) => look.Dark ? [_p.Edge, ink] : [_p.Primary, WidgetPalette.Mix(_p.Primary, ink, 0.55f)];

        // ---- Videos ----

        private void Thumb(WidgetClip clip, SKRect area)
        {
            area = Mirrored(area);
            using var shape = new SKRoundRect(area, 9);
            canvas.Save();
            canvas.ClipRoundRect(shape, SKClipOperation.Intersect, antialias: true);
            if (clip.Picture is { } uri && pictures?.Invoke(uri) is { } picture)
            {
                // Filled, never stretched
                var ratio = Math.Max(area.Width / picture.Width, area.Height / picture.Height);
                var (w, h) = (area.Width / ratio, area.Height / ratio);
                canvas.DrawImage(picture, SKRect.Create((picture.Width - w) / 2, (picture.Height - h) / 2, w, h), area, new SKSamplingOptions(SKCubicResampler.Mitchell));
            }
            else
            {
                using (var back = new SKPaint { Color = look.Dark ? _p.Raised : WidgetPalette.Mix(_p.Surface, _p.Outline, 0.18f) }) canvas.DrawRect(area, back);
                Sign(clip.Hidden ? WidgetSign.Lock : WidgetSign.Film, new SKPoint(area.MidX, area.MidY), area.Height * 0.34f, _p.Motif.WithAlpha(look.Dark ? (byte)170 : (byte)255));
            }

            canvas.Restore();
            using var line = Stroke(look.Dark ? _p.Motif.WithAlpha(70) : _p.Outline.WithAlpha(90), Math.Max(1, Hair));
            canvas.DrawRoundRect(shape, line);
        }

        /// <summary>The line under the pointer.</summary>
        private void Lift(int clip)
        {
            if (look.Hot < 0 || look.Hot >= _targets.Count || !ReferenceEquals(_targets[look.Hot].Clip, face.Clips[clip])) return;
            using var back = new SKPaint { IsAntialias = true, Color = _p.Outline.WithAlpha(look.Dark ? (byte)44 : (byte)34) };
            canvas.DrawRoundRect(ClipArea(face, clip), 12, 12, back);
        }

        private void Latest()
        {
            var clip = face.Clips[0];
            Lift(0);
            var thumb = Large ? SKRect.Create(_pad, face.Owner is null ? 54 : 58, 184, 103.5f) : face.Owner is null ? SKRect.Create(_pad, 52, 156, 87.75f) : SKRect.Create(_pad, 57, 149, 83.8f);
            Thumb(clip, thumb);
            var at = thumb.Right + 16;
            var size = Large ? 17f : 16f;
            var lines = WidgetText.Wrap(clip.Title, size, TextWeight.SemiBold, _w - _pad - at, clip.Note is null || Large ? 3 : 2);
            var step = size + 6.5f;
            var height = lines.Count * step + (clip.Note is null ? 0 : 20);
            var line = thumb.MidY - height / 2 + size;
            foreach (var part in lines)
            {
                Text(part, at, line, size, TextWeight.SemiBold, _p.Text);
                line += step;
            }

            if (clip.Note is { } note) Fitted(note, at, line, 13, TextWeight.Regular, _p.TextMuted, _w - _pad - at);
            if (!Large)
            {
                Tiles(face.Stats, 150, 206, 3);
                return;
            }

            Tiles(face.Stats.Take(3).ToList(), 172, 226, 3);
            Rule(240);
            if (face.ChartTitle is { } title) Text(title, _pad, 263, 13, TextWeight.SemiBold, look.Dark ? _p.Motif : _p.Edge);
            if (face.ChartSpan is { } span) TextToEnd(span, _w - _pad, 263, 13, TextWeight.Regular, _p.TextMuted);
            Chart(new SKRect(_pad, 280, _w - _pad, 356), labels: true);
            Tiles(face.Stats.Skip(3).ToList(), 390, 444, 2);
        }

        private void Top()
        {
            for (var i = 0; i < face.Clips.Count; i++)
            {
                var clip = face.Clips[i];
                var area = ClipArea(face, i);
                Lift(i);
                var thumb = Large ? SKRect.Create(_pad, area.MidY - 27, 96, 54) : SKRect.Create(_pad, area.MidY - 23, 81.8f, 46);
                Thumb(clip, thumb);
                var at = thumb.Right + 14;
                var room = _w - _pad - at;
                var ink = clip.Hidden ? _p.TextSecondary : _p.Text;
                var lines = Large ? WidgetText.Wrap(clip.Title, 14.5f, TextWeight.Medium, room, 2) : [WidgetText.Fit(clip.Title, 14.5f, TextWeight.Medium, room)];
                var line = area.MidY - (lines.Count * 19 + 18) / 2f + 14.5f;
                foreach (var part in lines)
                {
                    Text(part, at, line, 14.5f, TextWeight.Medium, ink);
                    line += 19;
                }

                Fitted(clip.Note ?? clip.Value, at, line, 13, TextWeight.Regular, _p.TextMuted, room);
            }
        }

        // ---- Live ----

        private void Live()
        {
            var baseline = (Small ? 88f : 98f) + _lower;
            if (face.Headline is { } headline) Headline(headline, face.Aside, baseline);
            var caption = face.HeadlineNote;
            if (Small)
            {
                var line = 114f + _lower;
                if (caption is not null)
                {
                    Text(caption, _pad, line, 14, TextWeight.Regular, _p.TextMuted);
                    if (face.Aside is { Figure.Length: > 0 } since)
                    {
                        Rule(186);
                        Text(since.Caption, _pad, 207, 13, TextWeight.Regular, _p.TextMuted);
                        TextToEnd(since.Figure, _w - _pad, 207, 14, TextWeight.SemiBold, _p.TextSecondary);
                    }
                }
                else if (face.Aside is { } aside) SmallAside(aside, line);

                if (face.Line is { } title) Lines(title, 146 + _lower, 14.5f, caption is null ? 3 : 2);
                return;
            }

            if (caption is not null) Text(caption, _pad, baseline + 24, 14, TextWeight.Regular, _p.TextMuted);
            Rule(face.Headline is null ? 60 + _lower : 136 + _lower);
            if (face.Line is not { } name) return;
            var lines = WidgetText.Wrap(name, 17, TextWeight.Medium, _w - 2 * _pad, 2).Count;
            var middle = (lines == 2 ? 161 : 168) + _lower;
            Lines(name, middle, 17, 2);
            if (face.Note is { } note) Text(note, _pad, middle + (lines - 1) * 23.5f + 22, 13.5f, TextWeight.Regular, _p.TextMuted);
        }

        private void Lines(string text, float baseline, float size, int most)
        {
            foreach (var part in WidgetText.Wrap(text, size, TextWeight.Medium, _w - 2 * _pad, most))
            {
                Text(part, _pad, baseline, size, TextWeight.Medium, _p.Text);
                baseline += size + 6.5f;
            }
        }

        // ---- Charts ----

        private void Chart(SKRect area, bool labels)
        {
            if (face.Chart is not { } chart) return;
            using (var ground = Stroke(_p.Outline.WithAlpha(look.Dark ? (byte)70 : (byte)80), Math.Max(1, Hair))) canvas.DrawLine(area.Left, area.Bottom + 0.5f, area.Right, area.Bottom + 0.5f, ground);
            // One scale for both periods, and the figure at the top is its end: no line runs through it
            var most = Math.Max(1, Math.Max(chart.Values.Max(), chart.Before?.Max() ?? 0));
            if (chart.Top is { } top) Scale(area, area.Top, top);
            if (chart.Bars) Bars(area, chart.Values, most);
            else Curve(area, chart.Values, most);
            if (chart.Before is { Count: > 2 } before) Shadow(area, before, most, chart.Bars);
            if (chart.Average is { } average && average > 0)
            {
                var y = area.Bottom - (area.Height - 4) * (float)(average / most);
                using var dash = Stroke(_p.Text.WithAlpha(150), 1.3f);
                dash.PathEffect = SKPathEffect.CreateDash([5, 5], 0);
                canvas.DrawLine(area.Left, y, area.Right, y, dash);
            }

            if (labels) Axis(area, chart);
        }

        /// <summary>The period before, as a quiet dotted line over this one.</summary>
        private void Shadow(SKRect area, IReadOnlyList<double> values, double most, bool bars)
        {
            var step = bars ? area.Width / values.Count : (area.Width - 6) / (values.Count - 1);
            var first = area.Left + (bars ? step / 2 : 0);
            using var line = Smooth(values.Select((v, i) => new SKPoint(X(first + i * step), area.Bottom - 2 - (area.Height - 4) * (float)(v / most))).ToArray());
            using var ink = Before();
            canvas.DrawPath(line, ink);
        }

        private SKPaint Before()
        {
            var ink = Stroke(look.Dark ? _p.Text.WithAlpha(205) : _p.Text.WithAlpha(180), 1.7f);
            ink.PathEffect = SKPathEffect.CreateDash([0.5f, 4.5f], 0);
            return ink;
        }

        private void Axis(SKRect area, WidgetChart chart)
        {
            var baseline = area.Bottom + 20;
            var from = Text(chart.From, area.Left, baseline, 13, TextWeight.Regular, _p.TextMuted);
            TextToEnd(chart.To, area.Right, baseline, 13, TextWeight.Medium, _p.TextSecondary);
            if (chart.Middle is not { } middle) return;
            var key = chart.Before is not null || chart.Average is not null ? 24 : 0;
            var width = WidgetText.Width(middle, 13, TextWeight.Regular) + key;
            var (left, right) = (area.Left + from + 14, area.Right - WidgetText.Width(chart.To, 13, TextWeight.Medium) - 14);
            if (width > right - left) return;
            var at = Math.Clamp(_w / 2 - width / 2, left, right - width);
            if (key > 0)
            {
                using var ink = chart.Before is not null ? Before() : Stroke(_p.Text.WithAlpha(150), 1.3f);
                if (chart.Before is null) ink.PathEffect = SKPathEffect.CreateDash([5, 5], 0);
                canvas.DrawLine(X(at), baseline - 4.5f, X(at + 16), baseline - 4.5f, ink);
            }

            Text(middle, at + key, baseline, 13, TextWeight.Regular, _p.TextMuted);
        }

        /// <summary>The busiest day's figure on a faint line at its height.</summary>
        private void Scale(SKRect area, float y, string top)
        {
            using var dash = Stroke(_p.Outline.WithAlpha(90), 1);
            dash.PathEffect = SKPathEffect.CreateDash([2, 4], 0);
            canvas.DrawLine(area.Left, y, area.Right, y, dash);
            Text(top, area.Left, y - 6, 13, TextWeight.Regular, _p.TextMuted);
        }

        private void Curve(SKRect area, IReadOnlyList<double> values, double most)
        {
            if (values.Count < 3) return;
            // Room at the end for the light around today
            var right = area.Right - 6;
            var points = values.Select((v, i) => new SKPoint(X(area.Left + (right - area.Left) * i / (values.Count - 1)), area.Bottom - 2 - (area.Height - 4) * (float)(v / most))).ToArray();
            var full = points[..^1];
            Glowing(full, area, smooth: true);
            using (var way = Stroke(look.Dark ? _p.Glow : _p.Accent, 2.2f))
            {
                way.PathEffect = SKPathEffect.CreateDash([0.5f, 5], 0);
                canvas.DrawLine(full[^1], points[^1], way);
            }
            Lamp(points[^1]);
        }

        /// <summary>A line with its light: a glow around it and a fall of colour under it.</summary>
        private void Glowing(SKPoint[] points, SKRect area, bool smooth, SKColor? colour = null)
        {
            var ink = colour ?? (look.Dark ? _p.Glow : _p.Accent);
            using var line = smooth ? Smooth(points) : Straight(points);
            using (var under = new SKPath(line))
            {
                under.LineTo(points[^1].X, area.Bottom);
                under.LineTo(points[0].X, area.Bottom);
                under.Close();
                var tint = colour ?? _p.Primary;
                using var paint = new SKPaint { IsAntialias = true, Shader = SKShader.CreateLinearGradient(new SKPoint(0, points.Min(p => p.Y)), new SKPoint(0, area.Bottom), [tint.WithAlpha(look.Dark ? (byte)120 : (byte)130), tint.WithAlpha(look.Dark ? (byte)34 : (byte)40), tint.WithAlpha(0)], [0, 0.55f, 1], SKShaderTileMode.Clamp) };
                canvas.DrawPath(under, paint);
            }
            if (look.Dark)
            {
                using var glow = Stroke(ink.WithAlpha(120), 5);
                glow.MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 4);
                canvas.DrawPath(line, glow);
            }
            using var stroke = Stroke(ink, 2.4f);
            canvas.DrawPath(line, stroke);
        }

        private void Lamp(SKPoint at, SKColor? colour = null)
        {
            var ink = colour ?? (look.Dark ? _p.Glow : _p.Accent);
            using (var halo = new SKPaint { IsAntialias = true, Shader = SKShader.CreateRadialGradient(at, 13, [ink.WithAlpha(look.Dark ? (byte)150 : (byte)90), ink.WithAlpha(0)], SKShaderTileMode.Clamp) }) canvas.DrawCircle(at, 13, halo);
            using (var ring = new SKPaint { IsAntialias = true, Color = ink }) canvas.DrawCircle(at, 5, ring);
            using var core = new SKPaint { IsAntialias = true, Color = look.Dark ? new SKColor(0xFF, 0xF6, 0xDF) : _p.Raised };
            canvas.DrawCircle(at, 2.4f, core);
        }

        private void Bars(SKRect area, IReadOnlyList<double> values, double most)
        {
            if (values.Count == 0) return;
            var step = area.Width / values.Count;
            var width = Math.Min(34, (float)Math.Floor(step * 0.62f));
            for (var i = 0; i < values.Count; i++)
            {
                var left = area.Left + i * step + (step - width) / 2;
                var today = i == values.Count - 1;
                if (values[i] <= 0)
                {
                    using var none = new SKPaint { IsAntialias = true, Color = _p.Outline.WithAlpha(130) };
                    canvas.DrawRoundRect(Mirrored(SKRect.Create(left, area.Bottom - 2, width, 2)), 1, 1, none);
                    continue;
                }
                var height = Math.Max(4, area.Height * (float)(values[i] / most));
                var bar = Mirrored(SKRect.Create(left, area.Bottom - height, width, height));
                using var shape = new SKRoundRect();
                var round = Math.Min(4, width / 2);
                shape.SetRectRadii(bar, [new(round, round), new(round, round), new(0, 0), new(0, 0)]);
                if (today)
                {
                    var ink = look.Dark ? _p.Glow : _p.Accent;
                    using var inside = new SKPaint { IsAntialias = true, Color = _p.Primary.WithAlpha(look.Dark ? (byte)70 : (byte)80) };
                    canvas.DrawRoundRect(shape, inside);
                    using var line = Stroke(ink, 1.6f);
                    using var outline = new SKRoundRect();
                    outline.SetRectRadii(SKRect.Inflate(bar, -0.8f, -0.8f), [new(round, round), new(round, round), new(0, 0), new(0, 0)]);
                    canvas.DrawRoundRect(outline, line);
                    continue;
                }
                using var paint = new SKPaint { IsAntialias = true, Shader = SKShader.CreateLinearGradient(new SKPoint(0, bar.Top), new SKPoint(0, area.Bottom), Lit(_p.Accent), SKShaderTileMode.Clamp) };
                canvas.DrawRoundRect(shape, paint);
            }
        }

        // ---- Without figures ----

        private void Skeleton()
        {
            using var bone = new SKPaint { IsAntialias = true, Color = _p.Outline.WithAlpha(look.Dark ? (byte)54 : (byte)46) };
            void Bone(float x, float y, float w, float h, float round = 6) => canvas.DrawRoundRect(Mirrored(SKRect.Create(x, y, w, h)), round, round, bone);
            if (face.Kind is WidgetKind.Top or WidgetKind.Latest)
            {
                var rows = face.Kind == WidgetKind.Latest ? 1 : Large ? 6 : 3;
                for (var i = 0; i < rows; i++)
                {
                    var area = ClipArea(face, i);
                    var height = face.Kind == WidgetKind.Latest ? area.Height - 14 : Large ? 54 : 46;
                    Bone(_pad, area.MidY - height / 2, height * 16 / 9, height, 9);
                    var at = _pad + height * 16 / 9 + 14;
                    Bone(at, area.MidY - 16, (_w - _pad - at) * (0.92f - i % 3 * 0.12f), 12);
                    Bone(at, area.MidY + 6, 90, 10);
                }

                if (face.Kind == WidgetKind.Top) return;
                for (var i = 0; i < 3; i++) Bone(_pad + i * 142, Large ? 196 : 168, 90, 24);
                if (!Large) return;
            }
            else if (face.Kind == WidgetKind.Audience)
            {
                for (var i = 0; i < (Large ? 11 : 5); i++)
                {
                    Bone(_pad, 62 + i * (Large ? 35 : 31), 110 - i % 3 * 18, 12);
                    Bone(_pad + 130, 65 + i * (Large ? 35 : 31), (_w - 2 * _pad - 130) * (1 - i * 0.075f), 6, 3);
                }

                return;
            }
            else
            {
                Bone(_pad, (Small ? 58 : 62) + _lower, Small ? 104 : 140, 34);
                if (!Small)
                {
                    Bone(_w - _pad - 70, 62 + _lower, 70, 14);
                    Bone(_w - _pad - 110, 84 + _lower, 110, 12);
                }
                else Bone(_pad, 106 + _lower, 128, 12);
            }

            if (face.Kind == WidgetKind.Live)
            {
                Bone(_pad, 150, _w - 2 * _pad, 12);
                Bone(_pad, 174, (_w - 2 * _pad) * 0.6f, 12);
                return;
            }

            var (top, bottom) = face.Kind == WidgetKind.Latest ? (288f, 356f) : Large ? (152f, 262f) : Small ? (146f, _h - 20) : (124f, 184f);
            for (var i = 0; i < 12; i++)
            {
                var step = (_w - 2 * _pad) / 12;
                var height = (bottom - top) * (0.35f + 0.3f * (float)(1 + Math.Sin(i * 0.9)) / 2 + i * 0.02f);
                Bone(_pad + i * step + step * 0.19f, bottom - height, step * 0.62f, height);
            }

            if (Large)
                for (var i = 0; i < 6; i++) Bone(_pad + i % 3 * 142, (face.Kind == WidgetKind.Latest ? 398 : 318) + i / 3 * 70, 96, i / 3 == 1 && face.Kind == WidgetKind.Latest ? 0 : 26);
        }

        private void Message(WidgetMessage message)
        {
            var room = _w - 2 * _pad;
            var titles = WidgetText.Wrap(message.Title, 18, TextWeight.SemiBold, Small ? room : room - 64, 2);
            var body = WidgetText.Wrap(message.Body, 14.5f, TextWeight.Regular, Small ? room : room - 64, 4);
            var text = titles.Count * 24 + body.Count * 20;
            // In the middle of what is left under the label and over the button
            var button = message.Button is null ? _h - _pad : ButtonArea(face, message).Top - 8;
            var under = face.Owner is null ? 46 : 54;
            var y = Small ? under + 6 : Large && message.Button is not null ? button - text - 10 : under + (button - under - text) / 2;
            var at = _pad;
            if (!Small)
            {
                using (var disc = new SKPaint { IsAntialias = true, Color = _p.Accent.WithAlpha(look.Dark ? (byte)40 : (byte)28) }) canvas.DrawCircle(X(_pad + 24), y + 24, 24, disc);
                Sign(message.Sign, new SKPoint(X(_pad + 24), y + 24), 24, look.Dark ? _p.Glow : _p.Accent);
                at = _pad + 64;
            }
            else if (message.Button is null) Sign(message.Sign, new SKPoint(X(_pad + 15), _h - _pad - 15), 30, _p.Outline.WithAlpha(150));

            var line = y + 18;
            foreach (var part in titles)
            {
                Text(part, at, line, 18, TextWeight.SemiBold, _p.Text);
                line += 24;
            }

            line += 1;
            foreach (var part in body)
            {
                Text(part, at, line, 14.5f, TextWeight.Regular, _p.TextSecondary);
                line += 20;
            }

            if (message.Button is not { } name) return;
            var area = ButtonArea(face, message);
            var night = WidgetPalette.Night;
            using (var fill = new SKPaint { IsAntialias = true, Shader = SKShader.CreateLinearGradient(new SKPoint(0, area.Top), new SKPoint(0, area.Bottom), IsHot(message.Action) ? [night.Edge, night.Glow] : [night.Glow, night.Accent], SKShaderTileMode.Clamp) }) canvas.DrawRoundRect(area, 10, 10, fill);
            var word = WidgetText.Shape(WidgetText.Fit(name, 15, TextWeight.SemiBold, area.Width - 16), 15, TextWeight.SemiBold, _rtl);
            using var ink = new SKPaint { IsAntialias = true, Color = _p.OnPrimary };
            word.Draw(canvas, area.MidX - word.Width / 2, area.MidY + 5.2f, ink);
        }

        // ---- Signs ----

        private void Sign(WidgetSign sign, SKPoint at, float size, SKColor colour)
        {
            if (sign == WidgetSign.None) return;
            canvas.Save();
            canvas.Translate(at.X, at.Y);
            canvas.Scale(size / 20);
            using var ink = Stroke(colour, sign is WidgetSign.Up or WidgetSign.Down or WidgetSign.Level ? 2.6f : 1.9f);
            using var fill = new SKPaint { IsAntialias = true, Color = colour };
            switch (sign)
            {
                case WidgetSign.People:
                    canvas.DrawCircle(-2.5f, -3.6f, 3.7f, ink);
                    Curved(ink, "M -9.2 8.2 C -9.2 3.9 -6.4 2.2 -2.5 2.2 C 1.4 2.2 4.2 3.9 4.2 8.2");
                    Curved(ink, "M 3.6 -7 C 5.9 -6.8 7.1 -5.3 7.1 -3.5 C 7.1 -1.8 6 -0.4 4.2 -0.1 M 6 2.5 C 8.2 3.2 9.4 5 9.4 8.2");
                    break;
                case WidgetSign.Eye:
                    Curved(ink, "M -9.4 0 C -6.8 -4.6 -3.6 -6.6 0 -6.6 C 3.6 -6.6 6.8 -4.6 9.4 0 C 6.8 4.6 3.6 6.6 0 6.6 C -3.6 6.6 -6.8 4.6 -9.4 0 Z");
                    canvas.DrawCircle(0, 0, 2.9f, ink);
                    break;
                case WidgetSign.Channel:
                    // Three bars that rise, within a frame
                    canvas.DrawRoundRect(SKRect.Create(-8.8f, -8.8f, 17.6f, 17.6f), 4, 4, ink);
                    Lines(ink, (-4.2f, 4.4f), (-4.2f, 1));
                    Lines(ink, (0, 4.4f), (0, -1.6f));
                    Lines(ink, (4.2f, 4.4f), (4.2f, -4.4f));
                    break;
                case WidgetSign.Watch:
                    canvas.DrawCircle(0, 0, 8.6f, ink);
                    Shape(fill, (-2.4f, -4.1f), (4.6f, 0), (-2.4f, 4.1f));
                    break;
                case WidgetSign.Film:
                    canvas.DrawRoundRect(SKRect.Create(-9.2f, -7, 18.4f, 14), 3.4f, 3.4f, ink);
                    Shape(fill, (-2.4f, -3.4f), (3.8f, 0), (-2.4f, 3.4f));
                    break;
                case WidgetSign.Rank:
                    // A cup
                    Curved(ink, "M -5 -8 L 5 -8 L 5 -2.6 C 5 0.6 2.8 2.6 0 2.6 C -2.8 2.6 -5 0.6 -5 -2.6 Z");
                    Curved(ink, "M -5 -6.2 L -8.6 -6.2 C -8.6 -3 -7.4 -1 -4.6 -0.8 M 5 -6.2 L 8.6 -6.2 C 8.6 -3 7.4 -1 4.6 -0.8 M 0 2.8 L 0 7.6 M -4.4 8 L 4.4 8");
                    break;
                case WidgetSign.Air:
                    canvas.DrawCircle(0, 0, 2.6f, fill);
                    Curved(ink, "M -4.4 -4.4 C -6.9 -1.9 -6.9 1.9 -4.4 4.4 M 4.4 -4.4 C 6.9 -1.9 6.9 1.9 4.4 4.4 M -7.4 -7.4 C -11.4 -3.4 -11.4 3.4 -7.4 7.4 M 7.4 -7.4 C 11.4 -3.4 11.4 3.4 7.4 7.4");
                    break;
                case WidgetSign.Globe:
                    canvas.DrawCircle(0, 0, 8.6f, ink);
                    Curved(ink, "M -8.6 0 L 8.6 0 M 0 -8.6 C 5 -4 5 4 0 8.6 C -5 4 -5 -4 0 -8.6");
                    break;
                case WidgetSign.Calendar:
                    canvas.DrawRoundRect(SKRect.Create(-8.4f, -6.8f, 16.8f, 15), 3, 3, ink);
                    Curved(ink, "M -8.4 -1.8 L 8.4 -1.8 M -4 -9 L -4 -5 M 4 -9 L 4 -5");
                    break;
                case WidgetSign.Up:
                    Shape(fill, (0, -7), (8, 6), (-8, 6));
                    break;
                case WidgetSign.Down:
                    Shape(fill, (0, 7), (8, -6), (-8, -6));
                    break;
                case WidgetSign.Level:
                    Lines(ink, (-7, 0), (7, 0));
                    break;
                case WidgetSign.Warning:
                    Curved(ink, "M 0 -8.4 L 9.2 7.6 L -9.2 7.6 Z");
                    Lines(ink, (0, -2.6f), (0, 2.2f));
                    canvas.DrawCircle(0, 5, 1.2f, fill);
                    break;
                case WidgetSign.Clock:
                    canvas.DrawCircle(0, 0, 8.4f, ink);
                    Lines(ink, (0, -4.8f), (0, 0.4f), (3.6f, 2.4f));
                    break;
                case WidgetSign.Offline:
                    Curved(ink, "M -4.6 6.2 L 5 6.2 C 7.6 6.2 9.2 4.6 9.2 2.4 C 9.2 0.2 7.6 -1.3 5.4 -1.4 C 4.8 -4.4 2.6 -6 -0.2 -6 C -3.2 -6 -5.4 -4 -5.7 -1.3 C -7.9 -1.1 -9.2 0.4 -9.2 2.4 C -9.2 4.6 -7.4 6.2 -4.6 6.2 Z");
                    Lines(ink, (-7.6f, -8), (7.6f, 8.6f));
                    break;
                case WidgetSign.Lock:
                    canvas.DrawRoundRect(SKRect.Create(-6.6f, -1.4f, 13.2f, 9.8f), 2.4f, 2.4f, ink);
                    Curved(ink, "M -4 -1.6 L -4 -4.2 C -4 -6.8 -2.4 -8.4 0 -8.4 C 2.4 -8.4 4 -6.8 4 -4.2 L 4 -1.6");
                    break;
                case WidgetSign.Key:
                    canvas.DrawCircle(-4.2f, 0, 4.4f, ink);
                    Lines(ink, (0.2f, 0), (9, 0), (9, 3.8f));
                    Lines(ink, (5, 0), (5, 3));
                    break;
            }
            canvas.Restore();
        }

        // ---- Small tools ----

        /// <summary>From the reading side to the picture's own coordinates</summary>
        private float X(float fromStart) => _rtl ? _w - fromStart : fromStart;

        private SKRect Mirrored(SKRect r) => _rtl ? new SKRect(_w - r.Right, r.Top, _w - r.Left, r.Bottom) : r;

        private float Text(string text, float fromStart, float baseline, float size, TextWeight weight, SKColor colour)
        {
            var line = WidgetText.Shape(text, size, weight, _rtl);
            using var ink = new SKPaint { IsAntialias = true, Color = colour };
            line.Draw(canvas, _rtl ? _w - fromStart - line.Width : fromStart, baseline, ink);
            return line.Width;
        }

        /// <summary>The text from the start, cut where its room ends.</summary>
        private float Fitted(string text, float fromStart, float baseline, float size, TextWeight weight, SKColor colour, float room) =>
            Text(WidgetText.Fit(text, size, weight, room), fromStart, baseline, size, weight, colour);

        private void TextToEnd(string text, float end, float baseline, float size, TextWeight weight, SKColor colour) =>
            Text(text, end - WidgetText.Width(text, size, weight), baseline, size, weight, colour);

        private static SKPaint Stroke(SKColor colour, float width) =>
            new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = width, Color = colour, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };

        private void Lines(SKPaint paint, params (float X, float Y)[] points)
        {
            using var path = Straight([.. points.Select(p => new SKPoint(p.X, p.Y))]);
            canvas.DrawPath(path, paint);
        }

        private void Shape(SKPaint paint, params (float X, float Y)[] points)
        {
            using var path = new SKPath();
            path.MoveTo(points[0].X, points[0].Y);
            foreach (var (x, y) in points.Skip(1)) path.LineTo(x, y);
            path.Close();
            canvas.DrawPath(path, paint);
        }

        private void Curved(SKPaint paint, string svg)
        {
            using var path = SKPath.ParseSvgPathData(svg);
            canvas.DrawPath(path, paint);
        }

        private static SKPath Straight(SKPoint[] points)
        {
            var path = new SKPath();
            path.MoveTo(points[0]);
            foreach (var point in points.Skip(1)) path.LineTo(point);
            return path;
        }

        /// <summary>A curve through every point that never swings above or below its neighbours (monotone cubic): no day looks higher than it was.</summary>
        private static SKPath Smooth(SKPoint[] p)
        {
            var path = new SKPath();
            path.MoveTo(p[0]);
            var n = p.Length;
            var slope = new float[n - 1];
            for (var i = 0; i < n - 1; i++) slope[i] = (p[i + 1].Y - p[i].Y) / (p[i + 1].X - p[i].X);
            var tangent = new float[n];
            (tangent[0], tangent[n - 1]) = (slope[0], slope[n - 2]);
            for (var i = 1; i < n - 1; i++)
                tangent[i] = slope[i - 1] * slope[i] <= 0 ? 0 : 2 * slope[i - 1] * slope[i] / (slope[i - 1] + slope[i]);
            for (var i = 0; i < n - 1; i++)
            {
                var third = (p[i + 1].X - p[i].X) / 3;
                path.CubicTo(p[i].X + third, p[i].Y + tangent[i] * third, p[i + 1].X - third, p[i + 1].Y - tangent[i + 1] * third, p[i + 1].X, p[i + 1].Y);
            }
            return path;
        }
    }
}
