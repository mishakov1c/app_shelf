// Reuses CountdownTests' native WPF window, UI actions, isolation, and deterministic clock.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AppShelf;

public static partial class CountdownTests
{
    internal static bool? ForcedTabataDark;
    private const string TabataCurrent = "TabataStageCurrent";
    private const string TabataNext = "TabataStageNext";

    private static MainWindow OpenStageCardWorkout(bool dark, TabataIntervals plan)
    {
        ForcedTabataDark = dark;
        ConfigStore.Save(new AppConfig {
            ShowWeather = false, ShowNetwork = false, RdpKeepAwake = false,
            CountdownDurationSeconds = 300, MinimizeToTray = false, InterfaceLanguage = "ru",
            TabataSettings = plan
        });
        return Open(false, "ru", false);
    }

    private static void AdvanceTabataCards(MainWindow window, double seconds)
    {
        Now = Now.AddSeconds(seconds);
        Call(window, "TickTabata");
        Drain();
    }

    private static void AssertStageCardText(Window window, string now, string nowType,
        string next, string nextType, string nextDuration, string clock)
    {
        Assert(Tagged<TextBlock>(window, TabataCurrent + "Caption").Text == "Сейчас" &&
            Tagged<TextBlock>(window, TabataNext + "Caption").Text == "Далее", "Stage role labels are not stable");
        Assert(Tagged<TextBlock>(window, TabataCurrent + "Title").Text == now &&
            Tagged<TextBlock>(window, TabataNext + "Title").Text == next,
            String.Format("Wrong stage titles: expected [{0}] / [{1}], found [{2}] / [{3}]",
                now, next, Tagged<TextBlock>(window, TabataCurrent + "Title").Text,
                Tagged<TextBlock>(window, TabataNext + "Title").Text));
        AssertStageCardSecondary(window, TabataCurrent + "Type", nowType);
        AssertStageCardSecondary(window, TabataNext + "Type", nextType);
        AssertStageCardSecondary(window, TabataNext + "Duration", nextDuration);
        if (now != "Готов к запуску" && now != "Завершено")
            AssertStageCardSecondary(window, TabataCurrent + "Summary", "");

        TextBlock clockBlock = Tagged<TextBlock>(window, "TabataClock");
        Assert(clockBlock.Text == clock && clockBlock.IsVisible, "Remaining time is absent from the ring");
        // A following stage's full duration can equal the current countdown at a stage
        // boundary. It remains explicitly legal only in the dedicated Next duration field.
        foreach (TextBlock t in Controls<TextBlock>(window))
        {
            if (!t.IsVisible || t == clockBlock || Object.Equals(t.Tag, TabataNext + "Duration")) continue;
            Assert(!String.Equals(t.Text, clock, StringComparison.Ordinal), "Duplicate remaining time outside the ring: " + t.Tag);
        }
        foreach (TextBlock t in Controls<TextBlock>(Tagged<Border>(window, TabataCurrent)))
        {
            if (!t.IsVisible) continue;
            Assert(!System.Text.RegularExpressions.Regex.IsMatch(t.Text ?? "", @"\b[0-9]+:[0-9]{2}\b"),
                "A duration was rendered in the current card");
        }
    }

    private static void AssertStageCardSecondary(Window window, string tag, string expected)
    {
        TextBlock element = Tagged<TextBlock>(window, tag);
        if (String.IsNullOrEmpty(expected))
            Assert(!element.IsVisible || String.IsNullOrWhiteSpace(element.Text), "Unexpected secondary text: " + tag);
        else
            Assert(element.IsVisible && element.Text == expected, "Incorrect secondary text " + tag + ": " + element.Text);
    }

    private static bool SameWithin(Rect left, Rect right, double tolerance)
    {
        return Math.Abs(left.Left - right.Left) <= tolerance && Math.Abs(left.Top - right.Top) <= tolerance &&
            Math.Abs(left.Width - right.Width) <= tolerance && Math.Abs(left.Height - right.Height) <= tolerance;
    }

    private static bool InsideWithPadding(Rect larger, Rect child)
    {
        const double tolerance = 1.25;
        return child.Left >= larger.Left - tolerance && child.Right <= larger.Right + tolerance &&
            child.Top >= larger.Top - tolerance && child.Bottom <= larger.Bottom + tolerance;
    }

    private static bool SignificantOverlap(Rect x, Rect y)
    {
        Rect overlap = Rect.Intersect(x, y);
        return !overlap.IsEmpty && overlap.Width > 1 && overlap.Height > 1;
    }

    private static Rect[] StageCardPositions(Window d, bool narrow)
    {
        Drain();
        Rect grid = VisibleBounds(d, Tagged<FrameworkElement>(d, "TabataStageCards"));
        Rect ring = VisibleBounds(d, Tagged<FrameworkElement>(d, "TabataRing"));
        Rect count = VisibleBounds(d, Tagged<TextBlock>(d, "TabataCount"));
        Rect digits = VisibleBounds(d, Tagged<TextBlock>(d, "TabataClock"));
        Border current = Tagged<Border>(d, TabataCurrent), next = Tagged<Border>(d, TabataNext);
        Rect a = VisibleBounds(d, current), b = VisibleBounds(d, next);
        Assert(Math.Abs(a.Width - b.Width) <= 1.5 && Math.Abs(a.Height - b.Height) <= 1.5,
            "Current and next cards are different sizes: " + a + "/" + b);
        Assert(current.Padding == next.Padding && current.CornerRadius.Equals(next.CornerRadius) &&
            current.BorderThickness == next.BorderThickness, "Stage card chrome is asymmetric");
        Assert(InsideWithPadding(grid, a) && InsideWithPadding(grid, b) && !SignificantOverlap(a, b),
            "Cards escaped or overlap their shared slot");
        Assert(narrow ? Math.Abs(a.Left - b.Left) <= 1.5 && a.Bottom < b.Top :
            Math.Abs(a.Top - b.Top) <= 1.5 && a.Right < b.Left, "Stage cards did not adapt: " + a + "/" + b);
        Assert(ring.Right <= grid.Left + 1.25 && !SignificantOverlap(grid, count) && InsideWithPadding(ring, digits),
            "Ring or round indicator overlaps a card or clock escaped the ring");
        TextBlock aTitle = Tagged<TextBlock>(d, TabataCurrent + "Title"), bTitle = Tagged<TextBlock>(d, TabataNext + "Title");
        Assert(Math.Abs(aTitle.FontSize - bTitle.FontSize) <= 0.01 && aTitle.FontSize >= 17 &&
            aTitle.TextWrapping != TextWrapping.NoWrap && bTitle.TextWrapping != TextWrapping.NoWrap,
            "Phase names do not share the same readable wrapped typography");
        AssertTextInsideStage(d, current);
        AssertTextInsideStage(d, next);
        Rect reset = VisibleBounds(d, Tagged<Button>(d, "TabataReset"));
        Rect toggle = VisibleBounds(d, Tagged<Button>(d, "TabataToggle"));
        Rect options = VisibleBounds(d, Tagged<Button>(d, "TabataExercises"));
        Assert(reset.Right < toggle.Left && toggle.Right < options.Left && toggle.Top >= grid.Bottom - 1,
            "Actions overlap stage projections");
        return new[] { a, b, ring, reset, toggle, options };
    }

    private static void AssertTextInsideStage(Window window, Border card)
    {
        Rect body = VisibleBounds(window, card);
        var parts = new List<Rect>();
        foreach (TextBlock t in Controls<TextBlock>(card))
        {
            if (!t.IsVisible || String.IsNullOrWhiteSpace(t.Text)) continue;
            Rect box = VisibleBounds(window, t);
            Assert(InsideWithPadding(body, box), "Visible stage text escaped its card: " + t.Tag + " " + box + " in " + body);
            foreach (Rect other in parts)
                Assert(!SignificantOverlap(box, other), "Overlapping stage text: " + t.Tag + " " + box + " / " + other);
            parts.Add(box);
        }
    }

    private static void AssertStableStageCards(Window d, bool narrow, Rect[] reference)
    {
        Rect[] current = StageCardPositions(d, narrow);
        for (int i = 0; i < reference.Length; i++)
            Assert(SameWithin(reference[i], current[i], 1.0), "Stage transition or pause moved slot " + i + ": " + reference[i] + " -> " + current[i]);
    }

    private static double StageLuminance(Color c)
    {
        return 0.2126 * StageColorComponent(c.R) + 0.7152 * StageColorComponent(c.G) + 0.0722 * StageColorComponent(c.B);
    }

    private static double StageColorComponent(byte value)
    {
        double s = value / 255.0;
        return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
    }

    private static Color TestSolidStageBrush(Brush brush, string label)
    {
        SolidColorBrush solid = brush as SolidColorBrush;
        Assert(solid != null, "Missing explicit surface/text color for " + label);
        Color color = solid.Color;
        color.A = (byte)Math.Round(color.A * solid.Opacity);
        return color;
    }

    private static Color StageComposite(Color overlay, Color below)
    {
        double a = overlay.A / 255.0;
        return Color.FromRgb((byte)Math.Round(overlay.R * a + below.R * (1 - a)),
            (byte)Math.Round(overlay.G * a + below.G * (1 - a)),
            (byte)Math.Round(overlay.B * a + below.B * (1 - a)));
    }

    private static void AssertTabataStagePalette(Window d, bool dark)
    {
        Border current = Tagged<Border>(d, TabataCurrent), next = Tagged<Border>(d, TabataNext);
        FrameworkElement page = Tagged<FrameworkElement>(d, "TabataPage");
        // Both Grid and Border are viable template roots. Use the actual page backdrop
        // to measure any semitransparent card, not an arbitrary theme color from the test.
        Panel panel = page as Panel;
        Border pageBorder = page as Border;
        Brush background = panel != null ? panel.Background : pageBorder != null ? pageBorder.Background : null;
        Color behind = StageComposite(TestSolidStageBrush(background ?? d.Background, "page"),
            TestSolidStageBrush(d.Background, "window"));
        Color currentColor = StageComposite(TestSolidStageBrush(current.Background, "current card"), behind);
        Color nextColor = StageComposite(TestSolidStageBrush(next.Background, "next card"), behind);
        Assert(currentColor != nextColor &&
            TestSolidStageBrush(current.BorderBrush, "current stroke") != TestSolidStageBrush(next.BorderBrush, "next stroke"),
            "Accent did not distinguish the current card from the neutral next card");
        Assert(dark ? StageLuminance(nextColor) < 0.25 : StageLuminance(nextColor) > 0.60,
            "The actual rendered card is not in the requested palette: " + nextColor);
        foreach (string role in new[] { TabataCurrent, TabataNext })
        {
            Color fill = role == TabataCurrent ? currentColor : nextColor;
            Color title = StageComposite(TestSolidStageBrush(Tagged<TextBlock>(d, role + "Title").Foreground, role + " title"), fill);
            double m = StageLuminance(fill), n = StageLuminance(title);
            Assert((Math.Max(m, n) + 0.05) / (Math.Min(m, n) + 0.05) >= 3.0, "Insufficient contrast for the large title: " + role);
        }
    }

    private static void StageCardsPicture(Window d, string suffix)
    {
        IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(d).Handle;
        Assert(hwnd != IntPtr.Zero && d.IsVisible && PresentationSource.FromVisual(d) != null && !(d.Content is TimerViewport),
            "Evidence must be a shown native window, not a fitted mock or simulated viewport");
        d.UpdateLayout();
        Drain();
        Point size = ClientSize(d);
        Assert(size.X >= 480 && size.Y >= 290, "Screenshot viewport is unexpectedly small: " + size);
        Rect region = new Rect(0, 0, size.X, size.Y);
        // Render only the WPF client of the live timer HWND. Capturing the full
        // desktop/framebuffer could include other apps or a person's wallpaper.
        Matrix pixels = PresentationSource.FromVisual(d).CompositionTarget.TransformToDevice;
        double scaleX = pixels.M11, scaleY = pixels.M22;
        var capture = new RenderTargetBitmap((int)Math.Ceiling(size.X * scaleX), (int)Math.Ceiling(size.Y * scaleY),
            96 * scaleX, 96 * scaleY, PixelFormats.Pbgra32);
        var drawing = new DrawingVisual();
        using (DrawingContext ctx = drawing.RenderOpen())
            ctx.DrawRectangle(new VisualBrush(d) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = region }, null, region);
        capture.Render(drawing);
        int[] samples = new int[capture.PixelWidth * capture.PixelHeight];
        capture.CopyPixels(samples, capture.PixelWidth * 4, 0);
        var shades = new HashSet<int>();
        int opaque = 0;
        foreach (int pixel in samples)
        {
            if ((pixel >> 24 & 255) >= 200) { opaque++; shades.Add(pixel & 0xFFFFFF); }
        }
        Assert(opaque > samples.Length / 2 && shades.Count >= 32, "Blank/unusable native window render: " + suffix);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(capture));
        string evidenceRoot = new DirectoryInfo(Environment.GetEnvironmentVariable("APPSHELF_TEST_DATA")).Parent.FullName;
        using (var stream = new FileStream(Path.Combine(evidenceRoot, "tabata-cards-" + suffix + ".png"), FileMode.CreateNew, FileAccess.Write))
            png.Save(stream);
        Console.WriteLine("Tabata native WPF render {0}: {1}x{2}, DPI {3}, Client {4}", suffix,
            capture.PixelWidth, capture.PixelHeight, (96 * scaleX).ToString("0", CultureInfo.InvariantCulture), size);
    }

    private static void TestTabataStageCards()
    {
        const string shortExercise = "Скакалка", longExercise = "Приседания с гирей и паузой в нижней точке";
        Case("Tabata stage cards: dark native window, both named phases, cycle pause, last round, complete and reset", delegate
        {
            MainWindow w = null;
            try
            {
                w = OpenStageCardWorkout(true, new TabataIntervals(20, 10, 2, 2, 4, 13, new[] { shortExercise, longExercise }));
                Call(w, "ShowTabataWindow");
                Window d = Dialog(w);
                d.Width = 944;
                d.Height = 550;
                Drain();
                Rect[] baseline = StageCardPositions(d, false);
                AssertTabataStagePalette(d, true);
                AssertStageCardText(d, "Готов к запуску", "", "Подготовка", "", "00:04", "00:04");
                Click(Tagged<Button>(d, "TabataToggle"));
                AdvanceTabataCards(w, 1);
                AssertStageCardText(d, "Подготовка", "", shortExercise, "Работа", "00:20", "00:03");
                AssertStableStageCards(d, false, baseline);
                StageCardsPicture(d, "dark-wide-prepare");

                AdvanceTabataCards(w, 3);
                AssertStageCardText(d, shortExercise, "Работа", "Отдых", "", "00:10", "00:20");
                AssertStableStageCards(d, false, baseline);
                StageCardsPicture(d, "dark-wide-work");

                AdvanceTabataCards(w, 20);
                AssertStageCardText(d, "Отдых", "", longExercise, "Работа", "00:20", "00:10");
                AssertStableStageCards(d, false, baseline);
                StageCardsPicture(d, "dark-wide-rest");

                Click(Tagged<Button>(d, "TabataToggle"));
                AdvanceTabataCards(w, 120);
                Assert(((TabataTimerEngine)Get(w, "_tabataEngine")).Paused && Tagged<Button>(d, "TabataToggle").Content.Equals("Продолжить"),
                    "The pause action, time hold, or UI label was lost");
                AssertStageCardText(d, "Отдых", "", longExercise, "Работа", "00:20", "00:10");
                AssertStableStageCards(d, false, baseline);
                Click(Tagged<Button>(d, "TabataToggle"));
                AdvanceTabataCards(w, 10);
                AssertStageCardText(d, longExercise, "Работа", "Отдых между циклами", "", "00:13", "00:20");
                AssertStableStageCards(d, false, baseline);

                AdvanceTabataCards(w, 20);
                AssertStageCardText(d, "Отдых между циклами", "", shortExercise, "Работа", "00:20", "00:13");
                AssertStableStageCards(d, false, baseline);
                AdvanceTabataCards(w, 13);
                AdvanceTabataCards(w, 20);
                AdvanceTabataCards(w, 10);
                AssertStageCardText(d, longExercise, "Работа", "Завершение", "", "", "00:20");
                Assert(Tagged<TextBlock>(d, "TabataCount").Text == "Раунд 2 из 2\nЦикл 2 из 2", "Final round badge is wrong");
                AssertStableStageCards(d, false, baseline);
                StageCardsPicture(d, "dark-wide-final");

                AdvanceTabataCards(w, 20);
                AssertStageCardText(d, "Завершено", "", "—", "", "", "00:00");
                AssertStageCardSecondary(d, TabataCurrent + "Summary", "Тренировка завершена");
                AssertStableStageCards(d, false, baseline);
                StageCardsPicture(d, "dark-wide-complete");
                Click(Tagged<Button>(d, "TabataReset"));
                AssertStageCardText(d, "Готов к запуску", "", "Подготовка", "", "00:04", "00:04");
                AssertStableStageCards(d, false, baseline);
                Assert(!((TabataTimerEngine)Get(w, "_tabataEngine")).Active, "Reset restarted the timer");
            }
            finally { if (w != null) w.Close(); ForcedTabataDark = null; }
        });

        Case("Tabata stage cards: light native minimum width, long workout name, resize/maximize and effective typography", delegate
        {
            MainWindow w = null;
            try
            {
                // Include an unbroken maximum-length exercise as well as a spaced,
                // naturally wrapping title. No test string comes from a real profile.
                string token = new String('W', 60);
                w = OpenStageCardWorkout(false, new TabataIntervals(20, 10, 2, 1, 3, 40, new[] { longExercise, token }));
                Call(w, "ShowTabataWindow");
                Window d = Dialog(w);
                d.Width = d.MinWidth;
                d.Height = d.MinHeight;
                Drain();
                AssertTabataStagePalette(d, false);
                Rect[] compact = StageCardPositions(d, true);
                Assert(compact[2].Width >= 118, "Narrow native scaling made the Tabata dial smaller than 118 DIP");
                foreach (string role in new[] { TabataCurrent, TabataNext })
                {
                    TextBlock titleRun = Tagged<TextBlock>(d, role + "Title");
                    GeneralTransform transform = titleRun.TransformToAncestor(d);
                    double em = (transform.Transform(new Point(0, titleRun.FontSize)) -
                        transform.Transform(new Point(0, 0))).Length;
                    Assert(em >= 17, "Title shrank below 17 effective DIP at the native minimum: " + role + " / " + em);
                }
                Click(Tagged<Button>(d, "TabataToggle"));
                AdvanceTabataCards(w, 3);
                AssertStageCardText(d, longExercise, "Работа", "Отдых", "", "00:10", "00:20");
                TextBlock title = Tagged<TextBlock>(d, TabataCurrent + "Title");
                // A real long title fits more than one line at narrow width; ensure
                // wrapping isn't just a property applied to a single clipped line.
                double configuredLine = Double.IsNaN(title.LineHeight) ? title.FontSize * 1.15 : title.LineHeight;
                Assert(title.ActualHeight > configuredLine + 0.5 &&
                    String.Equals(Convert.ToString(title.ToolTip), longExercise, StringComparison.Ordinal), "Long name did not wrap or was not available in full");
                AssertStableStageCards(d, true, compact);
                StageCardsPicture(d, "light-narrow-long");

                Click(Tagged<Button>(d, "TabataToggle"));
                AdvanceTabataCards(w, 63);
                AssertStableStageCards(d, true, compact);
                AssertStageCardText(d, longExercise, "Работа", "Отдых", "", "00:10", "00:20");
                StageCardsPicture(d, "light-narrow-paused");

                Point normal = ClientSize(d);
                d.WindowState = WindowState.Maximized;
                Drain();
                Assert(d.WindowState == WindowState.Maximized, "Native maximize did not apply");
                if (Tagged<Grid>(d, "TabataFace").ActualWidth >= 680)
                    StageCardPositions(d, false);
                else StageCardPositions(d, true);
                AssertStageCardText(d, longExercise, "Работа", "Отдых", "", "00:10", "00:20");
                StageCardsPicture(d, "light-maximized-paused");
                d.WindowState = WindowState.Normal;
                Drain();
                Assert((ClientSize(d) - normal).Length < 2, "Native restore lost the timer client size");
                AssertStableStageCards(d, true, compact);

                Click(Tagged<Button>(d, "TabataToggle"));
                AdvanceTabataCards(w, 20);
                AssertStageCardText(d, "Отдых", "", token, "Работа", "00:20", "00:10");
                TextBlock preview = Tagged<TextBlock>(d, TabataNext + "Title");
                Assert(Convert.ToString(preview.ToolTip) == token && preview.TextWrapping != TextWrapping.NoWrap,
                    "An unbroken 60-character name lost its full description");
                AssertStableStageCards(d, true, compact);
            }
            finally { if (w != null) w.Close(); ForcedTabataDark = null; }
        });

        Case("Tabata stage cards: no exercise names in light mode, 125% and 150% content scaling", delegate
        {
            MainWindow w = null;
            try
            {
                w = OpenStageCardWorkout(false, new TabataIntervals(19, 9, 2, 1, 0, 43));
                Call(w, "ShowTabataWindow");
                Window d = Dialog(w);
                d.Width = d.MinWidth;
                d.Height = 460;
                Drain();
                AssertStageCardText(d, "Готов к запуску", "", "Работа", "", "00:19", "00:19");
                Click(Tagged<Button>(d, "TabataToggle"));
                AdvanceTabataCards(w, 2);
                AssertStageCardText(d, "Работа", "", "Отдых", "", "00:09", "00:17");
                StageCardPositions(d, true);
                StageCardsPicture(d, "light-narrow-unnamed");
                foreach (double scale in new[] { 1.25, 1.5 })
                {
                    // This measures layout at different content scales, not a
                    // physical screen/monitor DPI change. Native maximize is above.
                    SetTimerViewport(d, 855, 580, scale);
                    bool narrow = Tagged<Grid>(d, "TabataFace").ActualWidth < 680;
                    StageCardPositions(d, narrow);
                    AssertStageCardText(d, "Работа", "", "Отдых", "", "00:09", "00:17");
                }
                AdvanceTabataCards(w, 17);
                AssertStageCardText(d, "Отдых", "", "Работа", "", "00:19", "00:09");
            }
            finally { if (w != null) w.Close(); ForcedTabataDark = null; }
        });

        Case("Tabata small work area: native bounds, usable actions, and normal sizing restored", delegate
        {
            MainWindow w = null;
            try
            {
                const string exercise = "Приседания с гирей с паузой в нижней точке";
                w = OpenStageCardWorkout(true, new TabataIntervals(20, 10, 2, 2, 0, 40, new[] { exercise }));
                Call(w, "ShowTabataWindow");
                Window d = Dialog(w);
                d.Width = 659;
                d.Height = 455;
                Drain();
                double originalMinimum = d.MinHeight;
                Assert(originalMinimum == 430, "Expected the regular stacked Tabata minimum");
                // Model a 1366x768 monitor at 200% with a 48-DIP taskbar:
                // 336 DIP remains. Use real window layout, with only the work area supplied.
                Call(w, "ApplyTabataWorkArea", 336.0);
                Assert(d.MinHeight == 332 && d.ActualHeight > 430, "Work area changed the user's existing window size");
                d.Height = d.MinHeight;
                Drain();
                Assert(Math.Abs(d.ActualHeight - 332) < 1.5 &&
                    Tagged<Grid>(d, "TabataStageActions").Height == 36, "Compact native geometry did not apply");
                AssertStageCardText(d, "Готов к запуску", "", exercise, "Работа", "00:20", "00:20");
                Rect[] baseline = StageCardPositions(d, true);
                TextBlock title = Tagged<TextBlock>(d, TabataNext + "Title");
                Assert(title.FontSize == 22 && title.TextWrapping == TextWrapping.Wrap &&
                    Convert.ToString(title.ToolTip) == exercise, "Compact work area lost readable exercise text");
                Click(Tagged<Button>(d, "TabataToggle"));
                AssertStageCardText(d, exercise, "Работа", "Отдых", "", "00:10", "00:20");
                AssertStableStageCards(d, true, baseline);
                Click(Tagged<Button>(d, "TabataToggle"));
                Assert(((TabataTimerEngine)Get(w, "_tabataEngine")).Paused, "Compact pause button was not reachable");
                Click(Tagged<Button>(d, "TabataReset"));
                AssertStageCardText(d, "Готов к запуску", "", exercise, "Работа", "00:20", "00:20");
                Call(w, "ApplyTabataWorkArea", 700.0);
                Drain();
                Assert(d.MinHeight == originalMinimum && Tagged<Grid>(d, "TabataStageActions").Height == 42,
                    "Normal Tabata dimensions were not restored");
                StageCardPositions(d, true);
                Call(w, "ShowPomodoroWindow");
                Drain();
                Assert(Dialog(w) == d && d.MinHeight == 350 && Tagged<FrameworkElement>(d, "PomodoroRing").IsVisible,
                    "Work-area policy leaked into Pomodoro");
                Call(w, "ShowCountdownWindow");
                Drain();
                Assert(Dialog(w) == d && d.MinHeight == 540 && Tagged<FrameworkElement>(d, "CountdownDisplay").IsVisible,
                    "Work-area policy leaked into Countdown");
            }
            finally { if (w != null) w.Close(); ForcedTabataDark = null; }
        });
    }
}
