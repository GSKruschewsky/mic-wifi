using System;
using System.Windows;
using System.Windows.Media;

namespace Alo
{
    enum OrbMode { Searching, Ready, Live, Muted }     // no mudo tudo apaga e um risco corta o microfone

    /// <summary>
    /// A marca do app em movimento: a bola é o "ô" e o acento são as ondas do Wi-Fi.
    /// Procurando, as ondas correm; conectado, sobra só o acento; no ar, elas seguem a voz.
    /// </summary>
    sealed class OrbView : FrameworkElement
    {
        public const double Radius = 62;
        static readonly double[] Arcs = { 24, 46, 68 };
        const double ArcWidth = 9, HalfSpan = 38 * Math.PI / 180;

        static readonly Geometry Mic = Geometry.Parse("M12,3 A3,3 0 0 1 15,6 L15,11 A3,3 0 0 1 9,11 L9,6 A3,3 0 0 1 12,3 Z M6,11 A6,6 0 0 0 18,11 M12,17 L12,21 M9,21 L15,21");

        readonly Func<float> level;
        readonly long started = Clock.Ms;
        OrbMode mode = OrbMode.Searching;
        bool attached, paused;
        double live, ready, voice, cut;     // 0..1, sempre suavizados
        TimeSpan lastFrame;

        public OrbView(Func<float> level)
        {
            this.level = level;
            IsHitTestVisible = false;
            Loaded += delegate { Animate(true); };
            Unloaded += delegate { Animate(false); };
        }

        public void Show(OrbMode newMode)
        {
            if (mode == newMode) return;
            mode = newMode;
            Animate(true);
        }

        /// <summary>Janela minimizada: nada se move até ela voltar, mesmo que o estado mude.</summary>
        public bool Paused { set { paused = value; Animate(!value); } }

        void Animate(bool on)
        {
            on &= !paused;
            if (on == attached) return;
            attached = on;
            lastFrame = TimeSpan.Zero;
            if (on) CompositionTarget.Rendering += Frame;
            else CompositionTarget.Rendering -= Frame;
        }

        void Frame(object sender, EventArgs e)
        {
            TimeSpan now = ((RenderingEventArgs)e).RenderingTime;
            // Fica aberto durante jogos e chamadas: 30 quadros por segundo bastam e poupam processador.
            if ((now - lastFrame).TotalMilliseconds < 30) return;
            double dt = lastFrame == TimeSpan.Zero ? 0.016 : Math.Min(0.1, (now - lastFrame).TotalSeconds);
            lastFrame = now;

            double liveGoal = mode == OrbMode.Live ? 1 : 0, readyGoal = mode == OrbMode.Searching ? 0 : 1;
            double voiceGoal = mode == OrbMode.Live ? level() : 0;
            live += (liveGoal - live) * Math.Min(1, dt * 14);
            ready += (readyGoal - ready) * Math.Min(1, dt * 10);
            double cutGoal = mode == OrbMode.Muted ? 1 : 0;
            cut += (cutGoal - cut) * Math.Min(1, dt * 14);
            voice += (voiceGoal - voice) * Math.Min(1, dt * (voiceGoal > voice ? 28 : 9));
            InvalidateVisual();

            // Conectado e parado não muda nada na tela: não gasta processador à toa.
            if ((mode == OrbMode.Ready || mode == OrbMode.Muted) && live < 0.004 && ready > 0.996 && voice < 0.004 && Math.Abs(cut - cutGoal) < 0.004)
            {
                live = 0; ready = 1; voice = 0; cut = cutGoal;
                Animate(false);
            }
        }

        protected override void OnRender(DrawingContext dc)
        {
            var center = new Point(ActualWidth / 2, ActualHeight - Radius - 8);
            double seconds = (Clock.Ms - started) / 1000.0;
            double strong = ready * (1 - cut);
            Color wave = Theme.Mix(Theme.Petrol, Colors.White, live);

            for (int i = 0; i < Arcs.Length; i++)
            {
                double searching = 0.12 + 0.6 * Pulse(seconds / 1.6 - i * 0.16);
                double calm = i == 0 ? Lerp(1, 0.1, cut) : 0.1;
                double talking = 0.3 + 0.7 * Clamp(voice * 3.2 - i);
                double alpha = Lerp(Lerp(searching, calm, ready), talking, live);
                DrawArc(dc, center, Radius + Arcs[i] + voice * 5 * (i + 1), wave, alpha);
            }

            Color fill = Theme.Mix(Theme.Mix(Theme.Mist, Theme.Petrol, 0.14 + 0.86 * strong), Colors.White, live);
            Color icon = Theme.Mix(Theme.Mix(Theme.Petrol, Theme.Mist, strong), Theme.Coral, live);
            dc.DrawEllipse(Theme.Brush(fill), null, center, Radius + voice * 3, Radius + voice * 3);

            const double scale = 2.3;
            var pen = new Pen(Theme.Brush(icon), 2);
            pen.StartLineCap = pen.EndLineCap = PenLineCap.Round;
            pen.LineJoin = PenLineJoin.Round;
            dc.PushTransform(new TranslateTransform(center.X - 12 * scale, center.Y - 12 * scale));
            dc.PushTransform(new ScaleTransform(scale, scale));
            dc.DrawGeometry(null, pen, Mic);
            if (cut > 0.01)
            {
                double end = 4.5 + 15 * cut;
                dc.DrawLine(RoundPen(fill, 5), new Point(4.5, 4.5), new Point(end, end));   // contorno da cor da bola: solta o risco do desenho
                dc.DrawLine(RoundPen(Theme.Coral, 2), new Point(4.5, 4.5), new Point(end, end));
            }
            dc.Pop();
            dc.Pop();
        }

        static Pen RoundPen(Color color, double width)
        {
            var pen = new Pen(Theme.Brush(color), width);
            pen.StartLineCap = pen.EndLineCap = PenLineCap.Round;
            return pen;
        }

        static void DrawArc(DrawingContext dc, Point c, double r, Color color, double alpha)
        {
            double dx = Math.Sin(HalfSpan) * r, dy = Math.Cos(HalfSpan) * r;
            var figure = new PathFigure(new Point(c.X - dx, c.Y - dy),
                new[] { new ArcSegment(new Point(c.X + dx, c.Y - dy), new Size(r, r), 0, false, SweepDirection.Clockwise, true) }, false);
            color.A = (byte)(255 * Clamp(alpha));
            var pen = new Pen(Theme.Brush(color), ArcWidth);
            pen.StartLineCap = pen.EndLineCap = PenLineCap.Round;
            dc.DrawGeometry(null, pen, new PathGeometry(new[] { figure }));
        }

        static double Pulse(double t) { return Math.Pow(0.5 + 0.5 * Math.Cos(2 * Math.PI * t), 3); }
        static double Clamp(double v) { return Math.Max(0, Math.Min(1, v)); }
        static double Lerp(double a, double b, double t) { return a + (b - a) * t; }
    }

    static class Theme
    {
        public static readonly Color Mist = Color.FromRgb(0xE8, 0xEF, 0xEE);
        public static readonly Color Ink = Color.FromRgb(0x10, 0x28, 0x2D);
        public static readonly Color Petrol = Color.FromRgb(0x17, 0x45, 0x4E);
        public static readonly Color Coral = Color.FromRgb(0xFF, 0x5A, 0x3C);

        public static Color Mix(Color a, Color b, double t)
        {
            return Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
        }

        public static SolidColorBrush Brush(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }
    }
}
