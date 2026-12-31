// AppShelf - native WPF launcher for Windows.
// Compatible with C# 5 / .NET Framework 4.8 and .NET 8 WPF.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using System.Threading;
using System.Security.Principal;
using System.Globalization;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace AppShelf
{
    internal static class UiLanguage
    {
        internal const string Russian = "ru-RU";
        internal const string English = "en-US";
        internal const string Automatic = "auto";
        internal const string RussianName = "Русский";
        internal const string EnglishName = "English";
        // One UI language for the lifetime of the primary window/process.
        // Do not change CurrentCulture, persisted strings, identifiers or numbers.
        private static string current = Russian;
        internal static string Current { get { return current; } }

        internal static string Normalize(string value)
        {
            if (String.Equals(value, Automatic, StringComparison.OrdinalIgnoreCase)) return Automatic;
            if (String.Equals(value, English, StringComparison.OrdinalIgnoreCase)) return English;
            return Russian;
        }

        internal static string Resolve(string preference, string windowsLanguage)
        {
            string mode = Normalize(preference);
            if (mode != Automatic) return mode;
            return !String.IsNullOrEmpty(windowsLanguage) &&
                (windowsLanguage.Equals("ru", StringComparison.OrdinalIgnoreCase) ||
                 windowsLanguage.StartsWith("ru-", StringComparison.OrdinalIgnoreCase)) ? Russian : English;
        }

        internal static void BeginSession(string preference, string windowsLanguage)
        {
            current = Resolve(preference, windowsLanguage);
            AppUpdate.LocalizeText = T;
            PluginPackageStore.LocalizeText = T;
        }

        internal static string T(string russian, string english)
        {
            return Current == English ? english : russian;
        }
    }

    [DataContract]
    public sealed class AppItem
    {
        // Transient link for staged edits; not part of the DataContract.
        private AppItem _original;

        internal AppItem Copy()
        {
            AppItem copy = (AppItem)MemberwiseClone();
            copy._original = this;
            return copy;
        }

        internal AppItem ApplySavedCopy()
        {
            if (_original == null) return this;
            _original.Path = Path;
            _original.Name = Name;
            _original.RunAsAdmin = RunAsAdmin;
            _original.Group = Group;
            _original.SourcePath = SourcePath;
            _original.Kind = Kind;
            return _original;
        }

        [DataMember(Name = "path")]
        public string Path;

        [DataMember(Name = "name")]
        public string Name;

        [DataMember(Name = "runAsAdmin", EmitDefaultValue = false)]
        public bool RunAsAdmin;

        [DataMember(Name = "group", EmitDefaultValue = false)]
        public string Group;

        [DataMember(Name = "sourcePath", EmitDefaultValue = false)]
        public string SourcePath;

        // Optional marker: old apps.json entries remain unchanged.
        [DataMember(Name = "kind", EmitDefaultValue = false)]
        public string Kind;
    }

    // Only placement metadata is persisted: no snapshots, commands or trust flags.
    [DataContract]
    public sealed class PluginWidgetPlacementConfig
    {
        [DataMember(Name = "pluginId")] public string PluginId;
        [DataMember(Name = "widgetId")] public string WidgetId;
        // Absent on all historical placements, including a real package named appshelf.core.
        [DataMember(Name = "builtIn", EmitDefaultValue = false)] public bool BuiltIn;
        internal string SourceId { get { return BuiltIn ? CoreWidgetSource.Id : PluginId; } }
        [DataMember(Name = "version")] public string Version;
        [DataMember(Name = "title")] public string Title;
        [DataMember(Name = "size")] public string Size;
        [DataMember(Name = "row")] public int Row;
        [DataMember(Name = "column")] public int Column;
        internal PluginWidgetPlacementConfig Copy() { return (PluginWidgetPlacementConfig)MemberwiseClone(); }
    }

    [DataContract]
    public sealed class PluginWidgetGroupConfig
    {
        [DataMember(Name = "number")] public int Number;
        [DataMember(Name = "title")] public string Title;
        [DataMember(Name = "zone")] public string Zone;
        [DataMember(Name = "order")] public int Order;
        [DataMember(Name = "collapsed", EmitDefaultValue = false)] public bool Collapsed;
        [DataMember(Name = "widgets")] public List<PluginWidgetPlacementConfig> Widgets;
        internal PluginWidgetGroupConfig Copy()
        {
            PluginWidgetGroupConfig copy = (PluginWidgetGroupConfig)MemberwiseClone();
            copy.Widgets = Widgets == null ? null : Widgets.ConvertAll(delegate(PluginWidgetPlacementConfig p) { return p == null ? null : p.Copy(); });
            return copy;
        }
        private static bool Valid(string text, int max)
        {
            return !String.IsNullOrWhiteSpace(text) && text.Length <= max && text.IndexOf('\0') < 0;
        }
        private static bool Match(string text, string pattern)
        {
            return text != null && System.Text.RegularExpressions.Regex.IsMatch(text, pattern,
                System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        }
        private static bool ValidPlacementIdentity(PluginWidgetPlacementConfig p)
        {
            return p != null && Valid(p.PluginId, 100) &&
                (!p.BuiltIn || (p.PluginId == CoreWidgetSource.LayoutId && p.Size != "indicator")) &&
                Match(p.PluginId, @"\A[a-z][a-z0-9-]{0,31}(?:\.[a-z][a-z0-9-]{0,31}){1,3}\z") &&
                Match(p.WidgetId, @"\A[a-z][a-z0-9_.-]{0,63}\z") &&
                Match(p.Version, @"\A(?:0|[1-9][0-9]{0,4})\.(?:0|[1-9][0-9]{0,4})\.(?:0|[1-9][0-9]{0,4})\z") &&
                Valid(p.Title, 100);
        }

        // Two columns preserve saved tile sizes. At most two rows per
        // admitted widget, with only the existing global 32-widget budget.
        internal const int WidgetBudget = 32;
        internal const int Columns = 2;
        internal const int MaxRows = 2 * WidgetBudget;

        internal static void Validate(List<PluginWidgetGroupConfig> groups, List<PluginWidgetPlacementConfig> indicators = null)
        {
            HashSet<string> indicatorKeys = new HashSet<string>(StringComparer.Ordinal);
            if (indicators != null)
            {
                if (indicators.Count > 6) throw new InvalidDataException(UiLanguage.T("Слишком много индикаторов плагинов.", "Too many plugin indicators."));
                foreach (PluginWidgetPlacementConfig p in indicators)
                {
                    if (!ValidPlacementIdentity(p) || p.Size != "indicator" || p.Row != 0 || p.Column != 0 ||
                        !indicatorKeys.Add(p.PluginId + "\n" + p.WidgetId))
                        throw new InvalidDataException(UiLanguage.T("Некорректный индикатор плагина.", "Invalid plugin indicator."));
                }
            }
            if (groups == null) return;
            if (groups.Count > 32) throw new InvalidDataException(UiLanguage.T("Слишком много групп виджетов.", "Too many widget groups."));
            HashSet<int> numbers = new HashSet<int>();
            HashSet<string> keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (PluginWidgetGroupConfig group in groups)
            {
                if (group == null || group.Number <= 0 || group.Number > 1000000000 || !numbers.Add(group.Number) ||
                    !Valid(group.Title, 100) || !Match(group.Zone, @"\A(top|middle|bottom)-(left|center|right)\z") ||
                    group.Order < 0 || group.Widgets == null || group.Widgets.Count < 1 || group.Widgets.Count > WidgetBudget)
                    throw new InvalidDataException(UiLanguage.T("Некорректная группа виджетов.", "Invalid widget group."));
                bool[,] cells = new bool[MaxRows, Columns];
                foreach (PluginWidgetPlacementConfig p in group.Widgets)
                {
                    if (!ValidPlacementIdentity(p) || !keys.Add(p.SourceId + "\n" + p.WidgetId) ||
                        keys.Count > WidgetBudget || indicatorKeys.Contains(p.SourceId + "\n" + p.WidgetId) ||
                        (p.Size != "full" && p.Size != "half-horizontal" && p.Size != "half-vertical" && p.Size != "quarter"))
                        throw new InvalidDataException(UiLanguage.T("Некорректное размещение виджета.", "Invalid widget placement."));
                    int rows = p.Size == "full" || p.Size == "half-vertical" ? 2 : 1;
                    int columns = p.Size == "full" || p.Size == "half-horizontal" ? 2 : 1;
                    if (p.Row < 0 || p.Row > MaxRows - rows || p.Column < 0 || p.Column > Columns - columns)
                        throw new InvalidDataException(UiLanguage.T("Виджет выходит за границы группы.", "Widget exceeds group bounds."));
                    for (int row = p.Row; row < p.Row + rows; row++)
                        for (int col = p.Column; col < p.Column + columns; col++)
                        {
                            if (cells[row, col]) throw new InvalidDataException(UiLanguage.T("Виджеты пересекаются.", "Widgets overlap."));
                            cells[row, col] = true;
                        }
                }
            }
        }
    }


    // Free canvas coordinates are measured in grid cells, not physical pixels.
    // The same geometry is used for application and plugin widget cards.
    [DataContract]
    public sealed class FreeCanvasRect
    {
        [DataMember(Name = "x")] public int X;
        [DataMember(Name = "y")] public int Y;
        [DataMember(Name = "width")] public int Width;
        [DataMember(Name = "height")] public int Height;
        [DataMember(Name = "manualHeight", EmitDefaultValue = false)] public int ManualHeight;
        // Old files have neither anchor. The near edges are already represented
        // by X/Y. Far-edge distances are in DIPs and survive a grid step change.
        [DataMember(Name = "anchorX", EmitDefaultValue = false)] public string AnchorX;
        [DataMember(Name = "anchorY", EmitDefaultValue = false)] public string AnchorY;
        [DataMember(Name = "rightGap", EmitDefaultValue = false)] public double? RightGap;
        [DataMember(Name = "bottomGap", EmitDefaultValue = false)] public double? BottomGap;
        // Explicit drag above row zero, in DIPs. Older readers still get a valid body position.
        [DataMember(Name = "headerLift", EmitDefaultValue = false)] public int HeaderLift;

        public FreeCanvasRect(int x, int y, int width, int height)
        { X = x; Y = y; Width = width; Height = height; }

        public FreeCanvasRect Copy()
        { return (FreeCanvasRect)MemberwiseClone(); }
    }

    // BEGIN HEADER BAND GEOMETRY
    // Pure DIP geometry. Callers take live transformed bounds once per layout
    // pass; this policy never rewrites saved canvas preferences or body cards.
    internal struct HeaderBandRect
    {
        internal readonly double X, Y, Width, Height;
        internal HeaderBandRect(double x, double y, double width, double height)
        { X = x; Y = y; Width = width; Height = height; }
        internal double Right { get { return X + Width; } }
        internal double Bottom { get { return Y + Height; } }
        internal bool IsValid
        {
            get
            {
                return Finite(X) && Finite(Y) && Width > 0 && Height > 0 &&
                    Finite(Right) && Finite(Bottom) && Right > X && Bottom > Y;
            }
        }

        internal static bool Finite(double value)
        { return !Double.IsNaN(value) && !Double.IsInfinity(value); }

        internal bool Intersects(HeaderBandRect other)
        { return X < other.Right && Right > other.X && Y < other.Bottom && Bottom > other.Y; }
    }

    internal static class HeaderBandPlacement
    {
        internal static HeaderBandRect? TryPlace(bool explicitTopIntent, bool restoreIntent,
            HeaderBandRect headerMiddle, HeaderBandRect searchReservation, HeaderBandRect canvasViewport,
            double requestedLeft, double requestedTop, double width, double height,
            IEnumerable<HeaderBandRect> occupied)
        {
            if (!explicitTopIntent || !headerMiddle.IsValid || !searchReservation.IsValid ||
                !canvasViewport.IsValid || !HeaderBandRect.Finite(requestedLeft) ||
                !HeaderBandRect.Finite(requestedTop)) return null;

            // The middle visual starts AFTER the left command islands. Use the
            // measured reservation, never the editor (which can be collapsed).
            double left = Math.Max(headerMiddle.X, canvasViewport.X);
            double right = Math.Min(Math.Min(headerMiddle.Right, searchReservation.X), canvasViewport.Right);
            double top = Math.Max(headerMiddle.Y, canvasViewport.Y);
            double bottom = Math.Min(headerMiddle.Bottom, canvasViewport.Bottom);
            if (right <= left || bottom <= top || width > right - left) return null;
            if (requestedTop < top || requestedTop >= bottom) return null;

            // Existing explicit intent may slide left/right as the window
            // changes width. A fresh drag outside the lane is rejected instead
            // of jumping unexpectedly. Any collision falls back to the body.
            double x = restoreIntent ? Math.Max(left, Math.Min(requestedLeft, right - width)) : requestedLeft;
            var candidate = new HeaderBandRect(x, requestedTop, width, height);
            if (!candidate.IsValid || x < left || candidate.Right > right ||
                candidate.Bottom > canvasViewport.Bottom) return null;
            if (occupied != null)
                foreach (HeaderBandRect other in occupied)
                    if (!other.IsValid || candidate.Intersects(other)) return null;
            return candidate;
        }
    }
    // END HEADER BAND GEOMETRY

    public static class FreeCanvasLayout
    {
        // Bound persisted coordinates and arithmetic even for malformed profiles.
        public const int MaxCells = 4096;

        public static bool IsValid(FreeCanvasRect rect)
        {
            return rect != null && rect.X >= 0 && rect.Y >= 0 &&
                rect.Width > 0 && rect.Height > 0 && rect.ManualHeight >= 0 && rect.ManualHeight <= rect.Height &&
                rect.Width <= MaxCells && rect.Height <= MaxCells &&
                rect.X <= MaxCells - rect.Width && rect.Y <= MaxCells - rect.Height;
        }

        public static bool Intersects(FreeCanvasRect a, FreeCanvasRect b)
        {
            return IsValid(a) && IsValid(b) &&
                a.X < b.X + b.Width && b.X < a.X + a.Width &&
                a.Y < b.Y + b.Height && b.Y < a.Y + a.Height;
        }

        public static bool CanPlace(FreeCanvasRect candidate, IEnumerable<FreeCanvasRect> occupied)
        {
            if (!IsValid(candidate)) return false;
            if (occupied != null)
                foreach (FreeCanvasRect other in occupied)
                    if (Intersects(candidate, other)) return false;
            return true;
        }

        // Return the earliest free position, top to bottom, then left to right.
        // It is sufficient to inspect y=0 and existing bottom edges: a free
        // rectangle can be moved upwards until it touches one of those edges.
        // Jump across intersecting rectangles instead of scanning every cell.
        // Never mutate caller-owned positions (including on a failed placement).
        public static FreeCanvasRect FindFirstFree(int width, int height, int columns,
            IEnumerable<FreeCanvasRect> occupied)
        {
            if (columns <= 0 || columns > MaxCells || width <= 0 || width > columns ||
                height <= 0 || height > MaxCells) return null;
            List<FreeCanvasRect> cards = new List<FreeCanvasRect>();
            SortedSet<int> rows = new SortedSet<int>();
            rows.Add(0);
            if (occupied != null)
                foreach (FreeCanvasRect rect in occupied)
                {
                    if (!IsValid(rect)) continue;
                    cards.Add(rect);
                    if (rect.Y + rect.Height <= MaxCells - height)
                        rows.Add(rect.Y + rect.Height);
                }

            foreach (int y in rows)
            {
                int x = 0;
                while (x <= columns - width)
                {
                    FreeCanvasRect candidate = new FreeCanvasRect(x, y, width, height);
                    int next = x;
                    foreach (FreeCanvasRect other in cards)
                        if (Intersects(candidate, other))
                            next = Math.Max(next, other.X + other.Width);
                    if (next == x) return candidate;
                    x = next;
                }
            }
            return null;
        }

        // Find the nearest free position within a bounded viewport, without
        // changing card dimensions. The feasible X intervals only change when
        // Y crosses an obstacle edge. Inspect those edges and the preferred Y,
        // then choose the closest X in each gap. No per-cell grid scanning.
        public static FreeCanvasRect FindNearestFree(FreeCanvasRect preferred, int columns, int rows,
            IEnumerable<FreeCanvasRect> occupied)
        {
            if (!IsValid(preferred) || columns <= 0 || columns > MaxCells || rows <= 0 || rows > MaxCells ||
                preferred.Width > columns || preferred.Height > rows) return null;
            int maxX = columns - preferred.Width, maxY = rows - preferred.Height;
            int wantedX = Math.Min(maxX, preferred.X), wantedY = Math.Min(maxY, preferred.Y);
            List<FreeCanvasRect> cards = new List<FreeCanvasRect>();
            SortedSet<int> candidates = new SortedSet<int> { 0, maxY, wantedY };
            if (occupied != null)
                foreach (FreeCanvasRect rect in occupied)
                {
                    if (!IsValid(rect)) continue;
                    cards.Add(rect);
                    candidates.Add(Math.Max(0, Math.Min(maxY, rect.Y - preferred.Height)));
                    candidates.Add(Math.Max(0, Math.Min(maxY, rect.Y + rect.Height)));
                }
            FreeCanvasRect best = null;
            int bestDistance = Int32.MaxValue, bestVertical = Int32.MaxValue;
            foreach (int y in candidates)
            {
                int vertical = Math.Abs(y - preferred.Y);
                if (vertical > bestDistance) continue;
                // Obstacles forbid inclusive intervals of candidate origins.
                List<FreeCanvasRect> row = cards.FindAll(delegate(FreeCanvasRect rect) {
                    return y < rect.Y + rect.Height && rect.Y < y + preferred.Height;
                });
                row.Sort(delegate(FreeCanvasRect left, FreeCanvasRect right) { return left.X.CompareTo(right.X); });
                int start = 0;
                foreach (FreeCanvasRect rect in row)
                {
                    int blockedStart = rect.X - preferred.Width + 1, blockedEnd = rect.X + rect.Width - 1;
                    if (blockedEnd < start) continue;
                    if (blockedStart > maxX) break;
                    ConsiderNearest(preferred, wantedX, y, start, Math.Min(maxX, blockedStart - 1),
                        ref best, ref bestDistance, ref bestVertical);
                    start = Math.Max(start, blockedEnd + 1);
                    if (start > maxX) break;
                }
                ConsiderNearest(preferred, wantedX, y, start, maxX, ref best, ref bestDistance, ref bestVertical);
            }
            return best;
        }

        private static void ConsiderNearest(FreeCanvasRect preferred, int wantedX, int y, int start, int end,
            ref FreeCanvasRect best, ref int distance, ref int verticalDistance)
        {
            if (start > end) return;
            int x = Math.Max(start, Math.Min(end, wantedX));
            int vertical = Math.Abs(y - preferred.Y);
            int total = Math.Abs(x - preferred.X) + vertical;
            // Prefer the original row for equally close choices, then stable
            // top-to-bottom/left-to-right order to avoid resize jitter.
            if (best != null && (total > distance || (total == distance &&
                (vertical > verticalDistance || (vertical == verticalDistance &&
                (y > best.Y || (y == best.Y && x >= best.X))))))) return;
            best = new FreeCanvasRect(x, y, preferred.Width, preferred.Height) { ManualHeight = preferred.ManualHeight };
            distance = total; verticalDistance = vertical;
        }

        // A monitor profile is opt-in; an empty map is a valid reset layout.
        // Device name identifies the Windows display in this topology, not its physical size.
        public static string MonitorKey(string device, int width, int height, int dpiX, int dpiY)
        {
            if (String.IsNullOrWhiteSpace(device) || width <= 0 || height <= 0 || dpiX <= 0 || dpiY <= 0) return null;
            return String.Format(CultureInfo.InvariantCulture, "{0}|{1}x{2}|{3}x{4}",
                device.ToUpperInvariant(), width, height, dpiX, dpiY);
        }

        public static Dictionary<string, Dictionary<string, FreeCanvasRect>> CopyMonitorPositions(
            Dictionary<string, Dictionary<string, FreeCanvasRect>> source, bool? widgets)
        {
            if (source == null) return null;
            var result = new Dictionary<string, Dictionary<string, FreeCanvasRect>>(StringComparer.OrdinalIgnoreCase);
            foreach (var profile in source)
            {
                if (String.IsNullOrWhiteSpace(profile.Key) || profile.Key.Length > 256 || profile.Value == null) continue;
                var positions = new Dictionary<string, FreeCanvasRect>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in profile.Value)
                    if (IsValid(item.Value) && (item.Key.StartsWith("app:", StringComparison.OrdinalIgnoreCase) ||
                        item.Key.StartsWith("widget:", StringComparison.OrdinalIgnoreCase)) &&
                        (!widgets.HasValue || item.Key.StartsWith(widgets.Value ? "widget:" : "app:", StringComparison.OrdinalIgnoreCase)))
                        positions[item.Key] = item.Value.Copy();
                result[profile.Key] = positions;
            }
            return result.Count == 0 ? null : result;
        }

        public static Dictionary<string, Dictionary<string, FreeCanvasRect>> MergeMonitorPositions(
            Dictionary<string, Dictionary<string, FreeCanvasRect>> apps, Dictionary<string, FreeCanvasRect> appDefault, int appStep,
            Dictionary<string, Dictionary<string, FreeCanvasRect>> widgets, Dictionary<string, FreeCanvasRect> widgetDefault, int widgetStep,
            int targetStep)
        {
            apps = CopyMonitorPositions(apps, false);
            widgets = CopyMonitorPositions(widgets, true);
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (apps != null) keys.UnionWith(apps.Keys);
            if (widgets != null) keys.UnionWith(widgets.Keys);
            if (keys.Count == 0) return null;
            var result = new Dictionary<string, Dictionary<string, FreeCanvasRect>>(StringComparer.OrdinalIgnoreCase);
            foreach (string key in keys)
            {
                Dictionary<string, FreeCanvasRect> left, right;
                if (apps == null || !apps.TryGetValue(key, out left)) left = appDefault;
                if (widgets == null || !widgets.TryGetValue(key, out right)) right = widgetDefault;
                result[key] = MergePositions(left, appStep, right, widgetStep, targetStep) ??
                    new Dictionary<string, FreeCanvasRect>(StringComparer.OrdinalIgnoreCase);
            }
            return result;
        }

        public static bool HasMonitorWidgetPositions(Dictionary<string, Dictionary<string, FreeCanvasRect>> source)
        {
            if (source != null)
                foreach (var profile in source.Values)
                    if (SelectPositions(profile, true).Count != 0) return true;
            return false;
        }

        public static Dictionary<string, FreeCanvasRect> SelectPositions(Dictionary<string, FreeCanvasRect> source, bool widgets)
        {
            Dictionary<string, FreeCanvasRect> result = new Dictionary<string, FreeCanvasRect>(StringComparer.OrdinalIgnoreCase);
            if (source != null)
                foreach (KeyValuePair<string, FreeCanvasRect> item in source)
                    if (item.Key.StartsWith(widgets ? "widget:" : "app:", StringComparison.OrdinalIgnoreCase) && IsValid(item.Value))
                        result[item.Key] = item.Value.Copy();
            return result;
        }

        public static Dictionary<string, FreeCanvasRect> MergePositions(
            Dictionary<string, FreeCanvasRect> apps, int appStep,
            Dictionary<string, FreeCanvasRect> widgets, int widgetStep, int targetStep)
        {
            Dictionary<string, FreeCanvasRect> result = SelectPositions(apps, false);
            foreach (string key in new List<string>(result.Keys))
                result[key] = ConvertStep(result[key], appStep, targetStep);
            foreach (KeyValuePair<string, FreeCanvasRect> item in SelectPositions(widgets, true))
                result[item.Key] = ConvertStep(item.Value, widgetStep, targetStep);
            return result.Count == 0 ? null : result;
        }

        // Produce one atomic layout, never mutate input positions. Alignment
        // keeps the original row when possible; otherwise moves down to avoid a collision.
        public static string NormalizeViewportMode(string mode)
        { return mode == "scroll" || mode == "scale" || mode == "collapse" ? mode : "adaptive"; }

        public static int NormalizeStep(int? value)
        { return value == 10 || value == 20 || value == 30 || value == 40 ? value.Value : 20; }

        public static FreeCanvasRect ConvertStep(FreeCanvasRect rect, int oldStep, int newStep)
        {
            if (!IsValid(rect)) return null;
            oldStep = NormalizeStep(oldStep); newStep = NormalizeStep(newStep);
            if (oldStep == newStep) return rect.Copy();
            int width = Math.Max(1, Snap((double)rect.Width * oldStep, newStep));
            int height = Math.Max(1, Snap((double)rect.Height * oldStep, newStep));
            return new FreeCanvasRect(Math.Min(MaxCells - width, Snap((double)rect.X * oldStep, newStep)),
                Math.Min(MaxCells - height, Snap((double)rect.Y * oldStep, newStep)), width, height)
            { ManualHeight = Math.Min(height, Snap((double)rect.ManualHeight * oldStep, newStep)),
              AnchorX = rect.AnchorX, AnchorY = rect.AnchorY, RightGap = rect.RightGap, BottomGap = rect.BottomGap,
              HeaderLift = rect.HeaderLift };
        }

        public static int Snap(double dip, int step)
        {
            if (step <= 0 || Double.IsNaN(dip) || Double.IsInfinity(dip))
                throw new ArgumentOutOfRangeException(step <= 0 ? "step" : "dip");
            return (int)Math.Min(MaxCells, Math.Max(0, Math.Round(dip / step,
                MidpointRounding.AwayFromZero)));
        }
    }

    // Resolved temporary/adaptive canvas composition captured before fullscreen.
    // Fitted adaptive layouts re-run against the captured normal viewport so content
    // changes stay current; temporary layouts keep their order at the new width.
    internal sealed class FreeCanvasViewportSnapshot
    {
        internal string Mode;
        internal bool Temporary;
        internal List<string> Order;
        internal double ViewportWidth, ViewportHeight;
        internal string ViewportMode;
    }

    // Shared board: both kinds of group are measured and packed by the same
    // layout pass. Saved geometry is never rewritten by a measure/arrange pass.
    internal sealed class FreeCanvasBoard : Panel
    {
        internal const int Step = 20;
        internal int CellStep { get; private set; }
        private int InitialColumns { get { return (int)Math.Ceiling(800.0 / CellStep); } }
        private int MinimumColumns { get { return (int)Math.Ceiling(200.0 / CellStep); } }
        private const double Gap = 8;
        private sealed class Entry
        {
            internal string Key;
            internal Border Card;
            internal System.Windows.Controls.Primitives.Thumb Grip;
            internal Button Compact;
            internal bool TemporarilyExpanded;
            internal Rect DisplayRect, CompactRect;
            internal int Columns;
            internal FreeCanvasRect Preferred, Effective, DisplayGeometry;
        }
        private readonly List<Entry> entries = new List<Entry>();
        private static readonly DependencyProperty ResizeHoverCleanupProperty = DependencyProperty.RegisterAttached(
            "ResizeHoverCleanup", typeof(Action), typeof(FreeCanvasBoard), new PropertyMetadata(null));
        private readonly Border preview;
        private bool showGrid;
        private FreeCanvasRect previewRect;
        private string dragKey;
        private Vector dragOffset;
        private double viewportWidth = Double.PositiveInfinity;
        private double viewportHeight;
        private Rect headerLane = Rect.Empty;
        internal readonly List<Rect> HeaderRects = new List<Rect>();
        internal double VerticalOffset;
        private string viewportMode = "scroll";
        private string activeMode = "scroll";
        private double displayScale = 1;
        private bool temporaryStacked;
        private List<string> temporaryOrder;
        private FreeCanvasViewportSnapshot fullscreenLayout;
        internal bool IsTemporaryLayout { get { return activeMode == "adaptive" || activeMode == "collapse" || displayScale < 0.999; } }
        internal double DisplayScale { get { return displayScale; } }
        internal bool FillViewportOnArrange { get; set; }
        internal Func<string, FreeCanvasRect, bool> CommitPlacement;
        internal Func<bool> CanEdit;

        internal FreeCanvasBoard() : this(Step) { }

        internal FreeCanvasBoard(int step)
        {
            CellStep = FreeCanvasLayout.NormalizeStep(step);
            Background = Brushes.Transparent;
            AllowDrop = true;
            HorizontalAlignment = HorizontalAlignment.Left;
            VerticalAlignment = VerticalAlignment.Top;
            ClipToBounds = true;
            preview = new Border { Visibility = Visibility.Collapsed, IsHitTestVisible = false,
                BorderBrush = new SolidColorBrush(Color.FromRgb(106, 176, 255)),
                BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(Color.FromArgb(45, 106, 176, 255)) };
            SetZIndex(preview, 20);
            Children.Add(preview);
        }

        internal void SetViewport(double width, string mode)
        {
            if (Double.IsNaN(width) || width <= 0) return;
            mode = FreeCanvasLayout.NormalizeViewportMode(mode);
            if (viewportMode == mode && (viewportWidth == width || Math.Abs(viewportWidth - width) < 0.5)) return;
            viewportWidth = width; viewportMode = mode;
            InvalidateMeasure();
        }

        internal void SetViewportHeight(double height)
        {
            if (Double.IsNaN(height) || Double.IsInfinity(height) || height <= 0 || Math.Abs(viewportHeight - height) < 0.5) return;
            viewportHeight = height;
            InvalidateMeasure();
        }

        // Coordinates stay relative to the original body. Only a deliberate
        // upward drag may use the measured gap between the header controls.
        internal void SetHeaderLane(Rect lane)
        {
            if (headerLane == lane) return;
            headerLane = lane;
            ClipToBounds = lane.IsEmpty;
            InvalidateMeasure();
        }

        private bool FitsHeader(FreeCanvasRect rect)
        {
            if (headerLane.IsEmpty || rect.Y != 0 || rect.HeaderLift <= 0) return false;
            Rect card = PixelRect(rect);
            return card.Left >= headerLane.Left && card.Right <= headerLane.Right &&
                card.Top >= headerLane.Top && card.Top < headerLane.Bottom &&
                card.Bottom <= viewportHeight + 0.5;
        }

        // Only occupy the rows actually used below the header. Reserve at
        // least one row so that two collapsed groups cannot share a slot.
        private FreeCanvasRect BodyFootprint(FreeCanvasRect rect)
        {
            if (rect.HeaderLift <= 0) return rect;
            return new FreeCanvasRect(rect.X, rect.Y, rect.Width, Math.Max(1, rect.Height - rect.HeaderLift / CellStep));
        }

        internal void AddCard(string key, Border card, int columns, FreeCanvasRect saved)
        {
            card.Width = Double.NaN;
            card.Height = Double.NaN;
            card.Margin = new Thickness(0);
            card.HorizontalAlignment = HorizontalAlignment.Stretch;
            card.VerticalAlignment = VerticalAlignment.Stretch;
            Entry entry = new Entry { Key = key, Card = card,
                Columns = Math.Max(MinimumColumns, Math.Min(InitialColumns, columns)),
                Preferred = FreeCanvasLayout.IsValid(saved) ? saved.Copy() : null };
            entries.Add(entry);
            Children.Add(card);
            // Resize handles are siblings, not wrappers: existing tile/widget
            // ownership, context menus and drop targets stay intact.
            System.Windows.Controls.Primitives.Thumb grip = new System.Windows.Controls.Primitives.Thumb
            {
                Cursor = Cursors.SizeNWSE, ToolTip = UiLanguage.T("Изменить размер группы", "Resize group"),
                Background = Brushes.Transparent, Focusable = false
            };
            FrameworkElementFactory hit = new FrameworkElementFactory(typeof(Border));
            hit.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            FrameworkElementFactory mark = new FrameworkElementFactory(typeof(TextBlock));
            mark.SetValue(TextBlock.TextProperty, "◢");
            mark.SetValue(TextBlock.ForegroundProperty, new SolidColorBrush(Color.FromRgb(150, 168, 193)));
            mark.SetValue(TextBlock.FontSizeProperty, 12.0);
            mark.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right);
            mark.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Bottom);
            ControlTemplate template = new ControlTemplate(typeof(System.Windows.Controls.Primitives.Thumb));
            hit.AppendChild(mark);
            template.VisualTree = hit;
            grip.Template = template;
            grip.Opacity = 0;
            bool cardHovered = false, gripHovered = false, resizing = false;
            Action updateGrip = delegate
            {
                bool visible = !IsTemporaryLayout && !CardCollapsed(entry) && (CanEdit == null || CanEdit()) &&
                    (cardHovered || gripHovered || resizing);
                grip.Opacity = visible ? 1 : 0;
            };
            // Reused widget cards move to a fresh board whenever the main
            // layout rebuilds. Replace old listeners instead of retaining old boards.
            var previousHover = card.GetValue(ResizeHoverCleanupProperty) as Action;
            if (previousHover != null) previousHover();
            MouseEventHandler entered = delegate { cardHovered = true; updateGrip(); };
            MouseEventHandler left = delegate { cardHovered = false; updateGrip(); };
            card.MouseEnter += entered;
            card.MouseLeave += left;
            card.SetValue(ResizeHoverCleanupProperty, new Action(delegate
            {
                card.MouseEnter -= entered; card.MouseLeave -= left;
            }));
            grip.MouseEnter += delegate { gripHovered = true; updateGrip(); };
            grip.MouseLeave += delegate { gripHovered = false; updateGrip(); };
            grip.IsVisibleChanged += delegate { updateGrip(); };
            System.Windows.Automation.AutomationProperties.SetAutomationId(grip, "main-group-resize");
            System.Windows.Automation.AutomationProperties.SetName(grip, Convert.ToString(grip.ToolTip));
            entry.Grip = grip;
            SetZIndex(grip, 10);
            Children.Add(grip);
            string title = System.Windows.Automation.AutomationProperties.GetName(card);
            if (String.IsNullOrWhiteSpace(title)) title = key;
            Button compact = new Button { Content = title + "  ▸", Tag = title,
                MinHeight = 34, Padding = new Thickness(8, 4, 8, 4),
                Background = FluentUi.Surface, Foreground = FluentUi.Foreground,
                BorderBrush = FluentUi.BorderColor, HorizontalContentAlignment = HorizontalAlignment.Left,
                Visibility = Visibility.Hidden, ToolTip = UiLanguage.T("Временно раскрыть группу", "Temporarily expand group") };
            entry.Compact = compact;
            compact.Click += delegate { ToggleTemporaryGroup(key); };
            Children.Add(compact);
            FreeCanvasRect initial = null, candidate = null;
            Point start = new Point();
            grip.DragStarted += delegate
            {
                if (entry.Effective == null || IsTemporaryLayout || (CanEdit != null && !CanEdit())) return;
                initial = entry.Effective.Copy(); candidate = initial.Copy();
                start = Mouse.GetPosition(this);
                resizing = true;
                updateGrip();
                ShowGrid(true);
            };
            grip.DragDelta += delegate
            {
                if (initial == null) return;
                // Thumb can report a displacement from its unchanged starting
                // geometry on every event. Never accumulate those values.
                candidate = ResizeFromPointer(key, initial, start, Mouse.GetPosition(this));
                ShowPreview(candidate);
            };
            grip.DragCompleted += delegate(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
            {
                FreeCanvasRect result = candidate;
                bool changed = initial != null && result != null &&
                    (result.Width != initial.Width || result.Height != initial.Height);
                initial = candidate = null; resizing = false; ShowGrid(false); updateGrip();
                if (!e.Canceled && changed && CommitPlacement != null &&
                    (CanEdit == null || CanEdit())) CommitPlacement(key, result);
            };
        }

        private int WidthFor(Entry entry)
        {
            return Math.Min(FreeCanvasLayout.MaxCells, entry.Preferred == null ?
                Math.Min(entry.Columns, Double.IsInfinity(viewportWidth) ? InitialColumns : Math.Max(MinimumColumns, (int)Math.Floor(viewportWidth / CellStep))) :
                Math.Max(MinimumColumns, entry.Preferred.Width));
        }

        private static bool CardCollapsed(Entry entry)
        {
            Expander expander = entry.Card.Child as Expander;
            if (expander != null) return !expander.IsExpanded;
            // Widget cards contain the heading and a separately collapsible cell grid.
            StackPanel body = entry.Key.StartsWith("widget:", StringComparison.Ordinal) ? entry.Card.Child as StackPanel : null;
            return body != null && body.Children.Count == 2 && body.Children[1] is Grid &&
                body.Children[1].Visibility == Visibility.Collapsed;
        }

        private int HeightFor(Entry entry, int width, int manual)
        {
            entry.Card.Measure(new Size(width * CellStep - Gap, Double.PositiveInfinity));
            bool collapsed = CardCollapsed(entry);
            return (int)Math.Min(FreeCanvasLayout.MaxCells, Math.Max(Math.Max(collapsed ? 1 : 2, collapsed ? 0 : manual),
                Math.Ceiling((entry.Card.DesiredSize.Height + Gap) / CellStep)));
        }

        private double? EdgeGap(string anchor, string side, double distance)
        {
            if (Double.IsInfinity(distance) || Double.IsNaN(distance)) return null;
            return anchor == side || (anchor == "auto" && distance >= -0.5 && distance <= CellStep + 0.5)
                ? (double?)Math.Max(0, distance) : null;
        }

        // Resolve Auto once, at the user's chosen position. Measuring another
        // display or entering F11 must never redefine which edge was near.
        private void RecordAnchors(Entry entry, FreeCanvasRect result)
        {
            FreeCanvasRect old = entry.Preferred;
            FreeCanvasRect current = entry.Effective;
            if (String.IsNullOrEmpty(result.AnchorX)) result.AnchorX = old == null ? "auto" : old.AnchorX;
            if (String.IsNullOrEmpty(result.AnchorY)) result.AnchorY = old == null ? "auto" : old.AnchorY;
            if (result.HeaderLift > 0 && result.AnchorY == "bottom") result.AnchorY = "top";
            bool sameX = current != null && result.X == current.X && result.Width == current.Width;
            bool sameY = current != null && result.Y == current.Y && result.Height == current.Height;
            Rect bounds = PixelRect(result);
            result.RightGap = sameX && old != null && result.AnchorX == old.AnchorX && old.RightGap.HasValue ? old.RightGap :
                EdgeGap(result.AnchorX, "right", viewportWidth - (sameX ? entry.DisplayRect.Right : bounds.Right));
            result.BottomGap = sameY && old != null && result.AnchorY == old.AnchorY && old.BottomGap.HasValue ? old.BottomGap :
                EdgeGap(result.AnchorY, "bottom", viewportHeight - (sameY ? entry.DisplayRect.Bottom : bounds.Bottom));
            if (result.HeaderLift > 0) result.BottomGap = null;
        }

        internal MenuItem AnchorMenu(string key)
        {
            MenuItem menu = new MenuItem { Header = UiLanguage.T("Привязка группы", "Group anchors") };
            menu.Items.Add(AnchorAxis(key, true));
            menu.Items.Add(AnchorAxis(key, false));
            return menu;
        }

        private MenuItem AnchorAxis(string key, bool horizontal)
        {
            MenuItem axis = new MenuItem { Header = horizontal ? UiLanguage.T("По горизонтали", "Horizontal") :
                UiLanguage.T("По вертикали", "Vertical") };
            foreach (string value in new[] { "auto", horizontal ? "left" : "top", horizontal ? "right" : "bottom", "none" })
            {
                string option = value;
                string label = option == "auto" ? UiLanguage.T("Авто", "Auto") :
                    option == "left" ? UiLanguage.T("Слева", "Left") : option == "right" ? UiLanguage.T("Справа", "Right") :
                    option == "top" ? UiLanguage.T("Сверху", "Top") : option == "bottom" ? UiLanguage.T("Снизу", "Bottom") :
                    UiLanguage.T("Без привязки", "No anchor");
                MenuItem choice = new MenuItem { Header = label, Tag = option, IsCheckable = true };
                choice.Click += delegate {
                    Entry entry = Find(key);
                    if (entry == null || entry.Effective == null || CommitPlacement == null || IsTemporaryLayout ||
                        (CanEdit != null && !CanEdit())) return;
                    FreeCanvasRect candidate = entry.Effective.Copy();
                    if (horizontal) candidate.AnchorX = option;
                    else
                    {
                        candidate.AnchorY = option;
                        if (option == "bottom") candidate.HeaderLift = 0;
                    }
                    CommitPlacement(key, candidate);
                };
                axis.Items.Add(choice);
            }
            axis.SubmenuOpened += delegate {
                Entry entry = Find(key);
                FreeCanvasRect saved = entry == null ? null : entry.Preferred;
                string current = saved == null ? "auto" : (horizontal ? saved.AnchorX : saved.AnchorY) ?? "none";
                foreach (MenuItem choice in axis.Items)
                {
                    choice.IsChecked = (string)choice.Tag == current;
                    choice.IsEnabled = entry != null && entry.Effective != null && !IsTemporaryLayout && (CanEdit == null || CanEdit());
                }
            };
            return axis;
        }

        // Effective collapsed geometry must remain valid for collision detection,
        // while the expanded manual height stays in the persisted preference.
        internal FreeCanvasRect PreferenceForEdit(string key, FreeCanvasRect candidate)
        {
            Entry entry = Find(key);
            if (entry == null || !FreeCanvasLayout.IsValid(candidate)) return null;
            FreeCanvasRect result = candidate.Copy();
            RecordAnchors(entry, result);
            // An axis menu command supplies exactly one mode. The other axis
            // may be temporarily displaced on a smaller screen.
            bool changeX = !String.IsNullOrEmpty(candidate.AnchorX), changeY = !String.IsNullOrEmpty(candidate.AnchorY);
            if (entry.Preferred != null && changeX != changeY)
            {
                FreeCanvasRect saved = entry.Preferred.Copy();
                if (changeX)
                {
                    saved.X = result.X;
                    saved.AnchorX = result.AnchorX;
                    saved.RightGap = result.RightGap;
                }
                else
                {
                    saved.Y = result.Y;
                    saved.HeaderLift = result.HeaderLift;
                    saved.AnchorY = result.AnchorY;
                    saved.BottomGap = result.BottomGap;
                }
                return FreeCanvasLayout.IsValid(saved) ? saved : null;
            }
            if (CardCollapsed(entry) && entry.Preferred != null)
            {
                result.ManualHeight = entry.Preferred.ManualHeight;
                result.Height = Math.Max(result.Height, result.ManualHeight);
            }
            return FreeCanvasLayout.IsValid(result) ? result : null;
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            FreeCanvasViewportSnapshot layout = fullscreenLayout;
            if (layout != null)
            {
                Size? frozen = MeasureFullscreenLayout(layout, availableSize);
                if (frozen.HasValue) return frozen.Value;
            }
            return MeasureRegularLayout(availableSize);
        }

        private static bool FarEdge(string mode, string edge, double? gap)
        {
            return (mode == edge || mode == "auto") && gap.HasValue && gap.Value >= 0 && !Double.IsInfinity(gap.Value);
        }

        private Rect Project(FreeCanvasRect saved, FreeCanvasRect geometry, double width, double height)
        {
            Rect rect = PixelRect(geometry);
            if (saved == null || geometry == null) return rect;
            if (!Double.IsInfinity(width) && width > 0 && FarEdge(saved.AnchorX, "right", saved.RightGap))
                rect.X = Math.Max(0, width - rect.Width - saved.RightGap.Value);
            if (geometry.HeaderLift == 0 && height > 0 && FarEdge(saved.AnchorY, "bottom", saved.BottomGap))
                rect.Y = Math.Max(0, height - rect.Height - saved.BottomGap.Value);
            return rect;
        }

        private int FitCells(double extent)
        {
            return extent <= 0 || Double.IsInfinity(extent) ? FreeCanvasLayout.MaxCells :
                (int)Math.Min(FreeCanvasLayout.MaxCells, Math.Floor((extent + Gap + 0.5) / CellStep));
        }

        // Keep editing and collision tests on the grid. Apply the sub-cell
        // remainder to the visuals only if all measured cards still fit.
        private void ResolveDisplayBounds(bool adapted, double width, double height)
        {
            bool shifted = false;
            foreach (Entry entry in entries)
            {
                FreeCanvasRect geometry = adapted ? entry.DisplayGeometry : entry.Effective;
                Rect grid = PixelRect(geometry);
                Rect target = Project(entry.Preferred, geometry, width, height);
                if (!adapted)
                {
                    // A collision may already have moved this card elsewhere.
                    if (Math.Abs(target.X - grid.X) >= CellStep) target.X = grid.X;
                    if (Math.Abs(target.Y - grid.Y) >= CellStep) target.Y = grid.Y;
                }
                entry.DisplayRect = target;
                if (target != grid) shifted = true;
            }
            if (!shifted) return;
            for (int i = 0; i < entries.Count; ++i)
                for (int j = 0; j < i; ++j)
                    if (entries[i].DisplayRect.IntersectsWith(entries[j].DisplayRect))
                    {
                        foreach (Entry entry in entries)
                            entry.DisplayRect = PixelRect(adapted ? entry.DisplayGeometry : entry.Effective);
                        return;
                    }
        }

        private void MeasureEffectiveLayout(bool useHeader = true)
        {
            List<FreeCanvasRect> occupied = new List<FreeCanvasRect>();
            var anchored = new List<Entry>();
            var headerEntries = new List<Entry>();
            int columns = FitCells(viewportWidth), rows = FitCells(viewportHeight);
            foreach (Entry entry in entries)
            {
                int width = WidthFor(entry), manual = entry.Preferred == null || CardCollapsed(entry) ? 0 : entry.Preferred.ManualHeight;
                int height = HeightFor(entry, width, manual);
                entry.Grip.Measure(new Size(18, 18));
                entry.Effective = null;
                entry.DisplayGeometry = null;
                if (entry.Preferred == null) continue;
                FreeCanvasRect candidate = new FreeCanvasRect(entry.Preferred.X, entry.Preferred.Y, width, height) { ManualHeight = manual };
                Rect target = Project(entry.Preferred, candidate, viewportWidth, viewportHeight);
                bool projected = target != PixelRect(candidate);
                if (projected)
                {
                    if (target.X != candidate.X * CellStep)
                        candidate.X = Math.Max(0, Math.Min(columns - width, FreeCanvasLayout.Snap(target.X, CellStep)));
                    if (target.Y != candidate.Y * CellStep)
                        candidate.Y = Math.Max(0, Math.Min(rows - height, FreeCanvasLayout.Snap(target.Y, CellStep)));
                }
                if (useHeader && entry.Preferred.HeaderLift > 0 && entry.Preferred.Y == 0 && !headerLane.IsEmpty)
                {
                    candidate.HeaderLift = Math.Min(entry.Preferred.HeaderLift, (int)Math.Floor(-headerLane.Top));
                    if (!FitsHeader(candidate) || target.Left < headerLane.Left || target.Right > headerLane.Right)
                        candidate.HeaderLift = 0;
                }
                if (projected || entry.Preferred.HeaderLift > 0)
                {
                    entry.Effective = candidate;
                    if (entry.Preferred.HeaderLift > 0) headerEntries.Add(entry);
                    else anchored.Add(entry);
                    continue;
                }
                if (FreeCanvasLayout.CanPlace(candidate, occupied))
                {
                    entry.Effective = candidate;
                    occupied.Add(candidate);
                }
            }
            // Fixed groups take precedence. Reserve every unobstructed target
            // before trying to close gaps around a displaced group.
            var blocked = new List<Entry>();
            // A card falling back from the header must yield to existing
            // side/bottom anchors, even if it came first in the config.
            anchored.AddRange(headerEntries);
            foreach (Entry entry in anchored)
            {
                FreeCanvasRect footprint = BodyFootprint(entry.Effective);
                if (FreeCanvasLayout.CanPlace(footprint, occupied)) occupied.Add(footprint);
                else blocked.Add(entry);
            }
            foreach (Entry entry in blocked)
            {
                FreeCanvasRect target = entry.Effective;
                target.HeaderLift = 0;
                FreeCanvasRect fitted = FreeCanvasLayout.FindNearestFree(target, columns, rows, occupied);
                if (fitted != null)
                {
                    fitted.ManualHeight = target.ManualHeight;
                    occupied.Add(fitted);
                }
                entry.Effective = fitted;
            }
            foreach (Entry entry in entries)
            {
                if (entry.Effective != null) continue;
                int width = WidthFor(entry), manual = entry.Preferred == null || CardCollapsed(entry) ? 0 : entry.Preferred.ManualHeight;
                int height = HeightFor(entry, width, manual);
                int availableColumns = Double.IsInfinity(viewportWidth) ? InitialColumns : Math.Max(1, (int)Math.Floor(viewportWidth / CellStep));
                entry.Effective = FreeCanvasLayout.FindFirstFree(width, height, Math.Max(availableColumns, width), occupied);
                if (entry.Effective != null)
                {
                    entry.Effective.ManualHeight = manual;
                    occupied.Add(entry.Effective);
                }
            }
            ResolveDisplayBounds(false, viewportWidth, viewportHeight);
        }

        private Size MeasureRegularLayout(Size availableSize, bool useHeader = true)
        {
            temporaryStacked = false;
            temporaryOrder = null;
            MeasureEffectiveLayout(useHeader);
            int rows = 0;
            bool raised = false;
            double contentWidth = 0, contentHeight = 0;
            foreach (Entry entry in entries)
            {
                if (entry.Effective == null) continue;
                if (entry.Effective.HeaderLift > 0) raised = true;
                rows = Math.Max(rows, entry.Effective.Y + entry.Effective.Height);
                contentWidth = Math.Max(contentWidth, entry.DisplayRect.Right);
                contentHeight = Math.Max(contentHeight, entry.DisplayRect.Bottom);
            }
            // The trailing grid gap and four extra cells are not visible content.
            // Fill the viewport for dragging, but do not invent scrollable space.
            bool finite = !Double.IsInfinity(viewportWidth);
            bool overflow = finite && contentWidth > viewportWidth + 0.5;
            string next = overflow ? viewportMode : "scroll";
            // A temporary fit may move or scale cards horizontally. Return
            // them to the body until their original positions fit again.
            if (raised && next != "scroll") return MeasureRegularLayout(availableSize, false);
            if (activeMode == "collapse" && next != "collapse")
                foreach (Entry entry in entries) entry.TemporarilyExpanded = false;
            activeMode = next;
            displayScale = next == "scale" ? Math.Max(0.75, Math.Min(1, viewportWidth / Math.Max(1, contentWidth))) : 1;
            // A ScrollContentPresenter stretches its content during arrange.
            // Reporting the preceding viewport as desired size makes Auto bars
            // compete with stale sizes after a resize or a change on the other axis.
            double naturalWidth = contentWidth * displayScale;
            double naturalHeight = contentHeight * displayScale;
            if (!FillViewportOnArrange)
            {
                naturalWidth = Math.Max(finite ? viewportWidth : InitialColumns * CellStep, naturalWidth);
                naturalHeight = Math.Max(viewportHeight > 0 ? viewportHeight : 400, naturalHeight);
            }
            if (activeMode == "adaptive")
            {
                Size? adapted = MeasureAdaptive(Math.Max(1, viewportWidth), rows);
                if (adapted.HasValue) return adapted.Value;
            }
            if (activeMode == "adaptive" || activeMode == "collapse")
                return MeasureTemporary(Math.Max(1, viewportWidth));
            foreach (Entry entry in entries)
            {
                entry.Card.Visibility = Visibility.Visible;
                entry.Compact.Visibility = Visibility.Hidden;
                entry.Grip.Visibility = IsTemporaryLayout || CardCollapsed(entry) ? Visibility.Hidden : Visibility.Visible;
            }
            return new Size(naturalWidth, naturalHeight);
        }

        private Size? MeasureFullscreenLayout(FreeCanvasViewportSnapshot layout, Size availableSize)
        {
            if (layout == null || entries.Count == 0) return null;
            if (layout.Temporary)
            {
                if (layout.Order == null || layout.Order.Count == 0) return null;
                bool present = false;
                foreach (string key in layout.Order)
                    if (Find(key) != null) { present = true; break; }
                if (!present) return null;
                // Rebuilt boards still need normal grid geometry for an
                // explicit monitor-layout capture. Do not change presentation
                // modes here: that could reset temporary collapse expansion.
                MeasureEffectiveLayout();
                activeMode = layout.Mode == "collapse" ? "collapse" : "adaptive";
                displayScale = 1;
                Size expanded = MeasureTemporary(Math.Max(1, viewportWidth), layout.Order);
                if (temporaryOrder != null && temporaryOrder.Count != 0)
                {
                    // Search can hide cards temporarily. Only extend the
                    // captured order; never replace it with the visible subset.
                    var known = new HashSet<string>(layout.Order, StringComparer.OrdinalIgnoreCase);
                    foreach (string key in temporaryOrder)
                        if (known.Add(key)) layout.Order.Add(key);
                }
                return expanded;
            }
            double fullWidth = viewportWidth, fullHeight = viewportHeight;
            string fullMode = viewportMode;
            double baseWidth = layout.ViewportWidth > 0 && !Double.IsNaN(layout.ViewportWidth)
                ? layout.ViewportWidth : fullWidth;
            double baseHeight = layout.ViewportHeight > 0 && !Double.IsNaN(layout.ViewportHeight)
                ? layout.ViewportHeight : fullHeight;
            string baseMode = !String.IsNullOrEmpty(layout.ViewportMode) ? layout.ViewportMode : "adaptive";
            bool regularAtFullscreen = false;
            try
            {
                viewportWidth = baseWidth; viewportHeight = baseHeight; viewportMode = baseMode;
                MeasureRegularLayout(availableSize);
                if (temporaryStacked)
                {
                    List<string> order = temporaryOrder != null && temporaryOrder.Count != 0
                        ? new List<string>(temporaryOrder) : layout.Order;
                    viewportWidth = fullWidth; viewportHeight = fullHeight; viewportMode = fullMode;
                    foreach (Entry entry in entries) entry.Grip.Measure(new Size(18, 18));
                    activeMode = layout.Mode == "collapse" ? "collapse" : "adaptive";
                    // Keep the original fitted snapshot so the next measure can return
                    // to the normal adaptive composition after content shrinks again.
                    return MeasureTemporary(Math.Max(1, fullWidth), order);
                }
                if (activeMode == "adaptive" && displayScale >= 0.999)
                {
                    ResolveDisplayBounds(true, fullWidth, fullHeight);
                    double right = 0, bottom = 0;
                    foreach (Entry entry in entries)
                    {
                        if (entry.DisplayRect.Width > 0 || entry.DisplayRect.Height > 0)
                        {
                            right = Math.Max(right, entry.DisplayRect.Right);
                            bottom = Math.Max(bottom, entry.DisplayRect.Bottom);
                        }
                    }
                    double height = Math.Max(1, Math.Max(fullHeight, bottom));
                    double width = !Double.IsInfinity(fullWidth) && fullWidth >= right ? 0 : right;
                    return new Size(FillViewportOnArrange ? width : Math.Max(fullWidth, right), height);
                }
                regularAtFullscreen = true;
            }
            finally
            {
                viewportWidth = fullWidth; viewportHeight = fullHeight; viewportMode = fullMode;
            }
            return regularAtFullscreen ? MeasureRegularLayout(availableSize) : (Size?)null;
        }

        internal FreeCanvasViewportSnapshot CaptureFullscreenLayout()
        {
            if (entries.Count == 0) return null;
            if (activeMode == "adaptive" && !temporaryStacked && displayScale >= 0.999)
            {
                return new FreeCanvasViewportSnapshot
                {
                    Mode = activeMode, Temporary = false,
                    ViewportWidth = viewportWidth, ViewportHeight = viewportHeight,
                    ViewportMode = viewportMode
                };
            }
            if (IsTemporaryLayout && activeMode != "scale" && temporaryOrder != null && temporaryOrder.Count != 0)
            {
                return new FreeCanvasViewportSnapshot
                {
                    Mode = activeMode, Temporary = true, Order = new List<string>(temporaryOrder)
                };
            }
            return null;
        }

        internal void SetFullscreenLayout(FreeCanvasViewportSnapshot snapshot)
        {
            fullscreenLayout = snapshot;
            InvalidateMeasure();
        }

        internal void ClearFullscreenLayout()
        {
            if (fullscreenLayout == null) return;
            fullscreenLayout = null;
            InvalidateMeasure();
        }

        private Size? MeasureAdaptive(double width, int originalRows)
        {
            int columns = (int)Math.Min(FreeCanvasLayout.MaxCells, Math.Floor(width / CellStep));
            int rows = viewportHeight > 0
                ? (int)Math.Min(FreeCanvasLayout.MaxCells, Math.Floor(viewportHeight / CellStep))
                : Math.Min(FreeCanvasLayout.MaxCells, originalRows);
            if (columns <= 0 || rows <= 0) return null;

            // First reserve every group that already fits. Never displace it
            // just to make room for another card. Effective and Preferred are
            // the original layout; only DisplayRect is written on success.
            List<FreeCanvasRect> occupied = new List<FreeCanvasRect>();
            Dictionary<Entry, FreeCanvasRect> positions = new Dictionary<Entry, FreeCanvasRect>();
            List<Entry> displaced = new List<Entry>();
            foreach (Entry entry in entries)
            {
                FreeCanvasRect rect = entry.Effective;
                if (!FreeCanvasLayout.IsValid(rect) || rect.Width > columns || rect.Height > rows) return null;
                if (rect.X <= columns - rect.Width && rect.Y <= rows - rect.Height)
                { positions.Add(entry, rect); occupied.Add(rect); }
                else displaced.Add(entry);
            }
            // Larger displaced cards have fewer possible destinations.
            displaced.Sort(delegate(Entry left, Entry right) {
                FreeCanvasRect a = left.Effective, b = right.Effective;
                int area = (b.Width * b.Height).CompareTo(a.Width * a.Height);
                if (area != 0) return area;
                int y = a.Y.CompareTo(b.Y);
                if (y != 0) return y;
                int x = a.X.CompareTo(b.X);
                return x != 0 ? x : StringComparer.OrdinalIgnoreCase.Compare(left.Key, right.Key);
            });
            foreach (Entry entry in displaced)
            {
                FreeCanvasRect rect = FreeCanvasLayout.FindNearestFree(entry.Effective, columns, rows, occupied);
                if (rect == null) return null;
                positions.Add(entry, rect); occupied.Add(rect);
            }
            double bottom = 0;
            foreach (Entry entry in entries)
            {
                entry.Card.Visibility = Visibility.Visible;
                entry.Compact.Visibility = Visibility.Hidden;
                entry.Grip.Visibility = Visibility.Hidden;
                entry.CompactRect = new Rect(0, 0, 0, 0);
                entry.DisplayGeometry = positions[entry].Copy();
            }
            ResolveDisplayBounds(true, width, viewportHeight);
            foreach (Entry entry in entries)
            {
                bottom = Math.Max(bottom, entry.DisplayRect.Bottom);
            }
            return FillViewportOnArrange ? new Size(0, bottom) :
                new Size(width, Math.Max(1, Math.Max(viewportHeight, bottom)));
        }

        private Size MeasureTemporary(double width, List<string> savedOrder = null)
        {
            temporaryStacked = true;
            List<Entry> ordered = new List<Entry>();
            if (savedOrder != null)
            {
                foreach (string key in savedOrder)
                {
                    Entry saved = Find(key);
                    if (saved != null && !ordered.Contains(saved)) ordered.Add(saved);
                }
                foreach (Entry entry in entries)
                    if (!ordered.Contains(entry)) ordered.Add(entry);
            }
            else
            {
                // Sort by the original visual order, not by creation order.
                ordered.AddRange(entries);
                ordered.Sort(delegate(Entry a, Entry b) {
                    if (a.Effective == null) return b.Effective == null ? 0 : 1;
                    if (b.Effective == null) return -1;
                    int y = a.Effective.Y.CompareTo(b.Effective.Y);
                    return y != 0 ? y : a.Effective.X.CompareTo(b.Effective.X);
                });
            }
            temporaryOrder = ordered.ConvertAll(delegate(Entry entry) { return entry.Key; });
            double top = 0, cardWidth = Math.Max(1, width - Gap);
            foreach (Entry entry in ordered)
            {
                bool collapse = activeMode == "collapse";
                entry.Grip.Visibility = Visibility.Hidden;
                entry.Compact.Visibility = collapse ? Visibility.Visible : Visibility.Hidden;
                entry.Card.Visibility = !collapse || entry.TemporarilyExpanded ? Visibility.Visible : Visibility.Hidden;
                entry.CompactRect = new Rect(0, 0, 0, 0);
                entry.DisplayRect = new Rect(0, 0, 0, 0);
                if (collapse)
                {
                    entry.Compact.Content = (string)entry.Compact.Tag + (entry.TemporarilyExpanded ? "  ▾" : "  ▸");
                    entry.Compact.Measure(new Size(cardWidth, Double.PositiveInfinity));
                    double height = Math.Max(34, entry.Compact.DesiredSize.Height);
                    entry.CompactRect = new Rect(0, top, cardWidth, height);
                    top += height + Gap;
                }
                if (entry.Card.Visibility == Visibility.Visible)
                {
                    entry.Card.Measure(new Size(cardWidth, Double.PositiveInfinity));
                    double height = Math.Max(1, entry.Card.DesiredSize.Height);
                    entry.DisplayRect = new Rect(0, top, cardWidth, height);
                    top += height + Gap;
                }
            }
            return new Size(FillViewportOnArrange ? 0 : width, Math.Max(1, top - Gap));
        }

        internal bool ToggleTemporaryGroup(string key)
        {
            Entry entry = Find(key);
            if (activeMode != "collapse" || entry == null) return false;
            entry.TemporarilyExpanded = !entry.TemporarilyExpanded;
            InvalidateMeasure();
            return true;
        }

        private Rect PixelRect(FreeCanvasRect rect)
        {
            return rect == null ? new Rect(0, 0, 0, 0) :
                new Rect(rect.X * CellStep, rect.Y * CellStep - rect.HeaderLift, rect.Width * CellStep - Gap, rect.Height * CellStep - Gap);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            HeaderRects.Clear();
            bool stacked = activeMode == "adaptive" || activeMode == "collapse";
            foreach (Entry entry in entries)
            {
                Rect rect = entry.DisplayRect;
                if (!stacked && rect.Y < 0) HeaderRects.Add(rect);
                // Scale only the visual tree; the saved geometry stays in unscaled cells.
                entry.Card.RenderTransform = displayScale < 0.999
                    ? (Transform)new ScaleTransform(displayScale, displayScale) : Transform.Identity;
                entry.Card.Arrange(stacked ? entry.DisplayRect : new Rect(rect.X * displayScale,
                    rect.Y * displayScale, rect.Width, rect.Height));
                entry.Compact.Arrange(stacked ? entry.CompactRect : new Rect(0, 0, 0, 0));
                entry.Grip.Arrange(IsTemporaryLayout || entry.Effective == null || CardCollapsed(entry) ? new Rect(0, 0, 0, 0) :
                    new Rect(rect.Right - 18, rect.Bottom - 18, 18, 18));
            }
            Rect target = IsTemporaryLayout ? new Rect(0, 0, 0, 0) : PixelRect(previewRect);
            if (target.Y < 0) HeaderRects.Add(target);
            preview.Measure(target.Size);
            preview.Arrange(target);
            return finalSize;
        }

        private Entry Find(string key)
        { return entries.Find(delegate(Entry item) { return String.Equals(item.Key, key, StringComparison.OrdinalIgnoreCase); }); }

        private bool CanPlace(Entry entry, FreeCanvasRect rect)
        {
            List<FreeCanvasRect> occupied = new List<FreeCanvasRect>();
            foreach (Entry other in entries)
                if (other != entry && other.Effective != null) occupied.Add(BodyFootprint(other.Effective));
            return FreeCanvasLayout.IsValid(rect) && (rect.HeaderLift == 0 || FitsHeader(rect)) &&
                FreeCanvasLayout.CanPlace(BodyFootprint(rect), occupied);
        }

        internal void BeginGroupDrag(string key, Point point)
        {
            Entry entry = Find(key);
            if (IsTemporaryLayout || entry == null || entry.Effective == null) return;
            dragKey = key;
            dragOffset = point - entry.DisplayRect.TopLeft;
            ShowGrid(true);
        }

        internal void EndGroupDrag()
        { dragKey = null; dragOffset = new Vector(); ShowGrid(false); }

        internal FreeCanvasRect MoveCandidate(string key, Point point)
        {
            Entry entry = Find(key);
            if (IsTemporaryLayout || entry == null || entry.Effective == null || point.X < 0 ||
                (point.Y < 0 && (headerLane.IsEmpty || point.Y < headerLane.Top)) ||
                point.X > ActualWidth || point.Y > ActualHeight) return null;
            if (VerticalOffset > 0 && point.Y < VerticalOffset) return null;
            if (String.Equals(key, dragKey, StringComparison.OrdinalIgnoreCase)) point -= dragOffset;
            FreeCanvasRect rect = new FreeCanvasRect(FreeCanvasLayout.Snap(point.X, CellStep),
                FreeCanvasLayout.Snap(point.Y, CellStep), entry.Effective.Width, entry.Effective.Height)
            { ManualHeight = entry.Effective.ManualHeight };
            if (!headerLane.IsEmpty && point.Y < headerLane.Bottom)
            {
                if (VerticalOffset > 0) return null;
                int maxLift = (int)Math.Floor(-headerLane.Top);
                rect.HeaderLift = Math.Min(maxLift, FreeCanvasLayout.Snap(-point.Y, CellStep) * CellStep);
                if (-rect.HeaderLift >= headerLane.Bottom)
                    rect.HeaderLift = Math.Min(maxLift, ((int)(-headerLane.Bottom / CellStep) + 1) * CellStep);
            }
            // In non-scroll strategies an edit must not create horizontal overflow and
            // unexpectedly switch every group into a temporary layout.
            if (viewportMode != "scroll" && !Double.IsInfinity(viewportWidth) &&
                (rect.X + rect.Width) * CellStep > viewportWidth + 0.5) return null;
            return CanPlace(entry, rect) ? rect : null;
        }

        internal FreeCanvasRect ResizeFromPointer(string key, FreeCanvasRect initial, Point start, Point current)
        {
            if (!FreeCanvasLayout.IsValid(initial)) return null;
            Vector delta = current - start;
            return ResizeCandidate(key, initial.Width * CellStep + delta.X, initial.Height * CellStep + delta.Y);
        }

        internal FreeCanvasRect ResizeCandidate(string key, double widthDip, double heightDip)
        {
            Entry entry = Find(key);
            if (IsTemporaryLayout || entry == null || entry.Effective == null || CardCollapsed(entry)) return null;
            int width = Math.Max(MinimumColumns, FreeCanvasLayout.Snap(widthDip, CellStep));
            int manual = Math.Max(2, FreeCanvasLayout.Snap(heightDip, CellStep));
            // Measure the content at the proposed width, then restore the
            // current measure immediately; rejected previews cannot reflow cards.
            int height = HeightFor(entry, width, manual);
            HeightFor(entry, entry.Effective.Width, entry.Effective.ManualHeight);
            FreeCanvasRect rect = new FreeCanvasRect(entry.Effective.X, entry.Effective.Y, width, height)
            { ManualHeight = manual, HeaderLift = entry.Effective.HeaderLift };
            if (viewportMode != "scroll" && !Double.IsInfinity(viewportWidth) &&
                (rect.X + rect.Width) * CellStep > viewportWidth + 0.5) return null;
            return CanPlace(entry, rect) ? rect : null;
        }

        internal Dictionary<string, FreeCanvasRect> Capture()
        {
            Dictionary<string, FreeCanvasRect> result = new Dictionary<string, FreeCanvasRect>(StringComparer.OrdinalIgnoreCase);
            foreach (Entry entry in entries)
                if (entry.Effective != null) result[entry.Key] = entry.Effective.Copy();
            return result;
        }

        // Snapshot visible adapted positions for an explicitly requested monitor
        // layout. If the view had to stack/scale/collapse, pack within the
        // current width; vertical scrolling remains available for editing.
        internal Dictionary<string, FreeCanvasRect> CaptureEditableLayout()
        {
            int columns = Double.IsInfinity(viewportWidth) ? InitialColumns :
                Math.Max(MinimumColumns, (int)Math.Min(FreeCanvasLayout.MaxCells, Math.Floor(viewportWidth / CellStep)));
            var result = new Dictionary<string, FreeCanvasRect>(StringComparer.OrdinalIgnoreCase);
            var occupied = new List<FreeCanvasRect>();
            var displaced = new List<Entry>();
            foreach (Entry entry in entries)
            {
                FreeCanvasRect rect = entry.DisplayGeometry ?? entry.Effective;
                if (rect == null) return null;
                FreeCanvasRect footprint = BodyFootprint(rect);
                if (rect.X + rect.Width <= columns && FreeCanvasLayout.CanPlace(footprint, occupied))
                { occupied.Add(footprint); result[entry.Key] = PreferenceForEdit(entry.Key, rect); }
                else displaced.Add(entry);
            }
            foreach (Entry entry in displaced)
            {
                FreeCanvasRect original = entry.Effective;
                int width = Math.Min(columns, original.Width);
                int manual = original.ManualHeight;
                int height = HeightFor(entry, width, manual);
                var target = new FreeCanvasRect(original.X, original.Y, width, height) { ManualHeight = manual };
                FreeCanvasRect rect = FreeCanvasLayout.FindNearestFree(target, columns, FreeCanvasLayout.MaxCells, occupied)
                    ?? FreeCanvasLayout.FindFirstFree(width, height, columns, occupied);
                if (rect == null) return null;
                rect.ManualHeight = manual;
                occupied.Add(rect);
                result[entry.Key] = PreferenceForEdit(entry.Key, rect);
            }
            foreach (FreeCanvasRect rect in result.Values) if (!FreeCanvasLayout.IsValid(rect)) return null;
            return result;
        }

        internal void SetPreferred(string key, FreeCanvasRect rect)
        {
            Entry entry = Find(key);
            if (entry != null) entry.Preferred = FreeCanvasLayout.IsValid(rect) ? rect.Copy() : null;
            InvalidateMeasure();
        }

        internal void ShowPreview(FreeCanvasRect rect)
        {
            previewRect = rect;
            preview.Visibility = rect == null ? Visibility.Collapsed : Visibility.Visible;
            InvalidateArrange();
        }

        internal void ShowGrid(bool visible)
        {
            if (!visible) ShowPreview(null);
            if (showGrid == visible) return;
            showGrid = visible;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            if (!showGrid) return;
            Pen pen = new Pen(new SolidColorBrush(Color.FromArgb(45, 160, 180, 210)), 1);
            for (int x = CellStep; x < ActualWidth; x += CellStep)
                dc.DrawLine(pen, new Point(x, 0), new Point(x, ActualHeight));
            for (int y = CellStep; y < ActualHeight; y += CellStep)
                dc.DrawLine(pen, new Point(0, y), new Point(ActualWidth, y));
        }
    }

    [DataContract]
    public sealed class AppConfig
    {
        internal AppConfig Copy()
        {
            AppConfig copy = (AppConfig)MemberwiseClone();
            copy.BackgroundRotation = BackgroundRotationSettings.Normalize(BackgroundRotation);
            copy.Groups = new List<string>(Groups);
            copy.MainHeaderGroups = MainHeaderGroups == null ? null : new List<string>(MainHeaderGroups);
            copy.MainHeaderWidths = MainHeaderWidths == null ? null :
                new Dictionary<string, double>(MainHeaderWidths, StringComparer.OrdinalIgnoreCase);
            copy.GroupAlignmentOverrides = GroupAlignmentOverrides == null ? null :
                new Dictionary<string, string>(GroupAlignmentOverrides, StringComparer.OrdinalIgnoreCase);
            copy.GroupZoneOverrides = GroupZoneOverrides == null ? null :
                new Dictionary<string, string>(GroupZoneOverrides, StringComparer.OrdinalIgnoreCase);
            if (CanvasPositions != null)
            {
                copy.CanvasPositions = new Dictionary<string, FreeCanvasRect>(StringComparer.OrdinalIgnoreCase);
                foreach (KeyValuePair<string, FreeCanvasRect> item in CanvasPositions)
                    if (FreeCanvasLayout.IsValid(item.Value)) copy.CanvasPositions[item.Key] = item.Value.Copy();
            }
            copy.CanvasMonitorPositions = FreeCanvasLayout.CopyMonitorPositions(CanvasMonitorPositions, null);
            copy.CanvasSharedMonitors = CanvasSharedMonitors == null ? null : new List<string>(CanvasSharedMonitors);
            copy.WidgetGroups = WidgetGroups == null ? null : WidgetGroups.ConvertAll(delegate(PluginWidgetGroupConfig g) { return g == null ? null : g.Copy(); });
            copy.WidgetIndicators = WidgetIndicators == null ? null : WidgetIndicators.ConvertAll(delegate(PluginWidgetPlacementConfig p) { return p == null ? null : p.Copy(); });
            copy.SnoozeQuickMinutes = SnoozeQuickMinutes == null ? null : (int[])SnoozeQuickMinutes.Clone();
            copy.ReminderQuickTimes = ReminderQuickTimes == null ? null : Array.ConvertAll(ReminderQuickTimes,
                item => item == null ? null : new ReminderQuickTime { Kind = item.Kind, Minutes = item.Minutes });
            copy.BottomPanelFavorites = BottomPanelFavorites == null ? null : new List<string>(BottomPanelFavorites);
            copy.BottomIndicatorOrder = BottomIndicatorOrder == null ? null : new List<string>(BottomIndicatorOrder);
            copy.BottomPanelCategories = BottomPanelCategories == null ? null : new List<string>(BottomPanelCategories);
            copy.TabataPresets = TabataPresets == null ? null : new List<TabataPreset>(TabataPresets);
            copy.TimerTabOrder = TimerTabOrder == null ? null : new List<string>(TimerTabOrder);
            copy.Items = Items.ConvertAll(delegate(AppItem item) { return item == null ? null : item.Copy(); });
            return copy;
        }

        internal void ApplySavedItemCopies()
        {
            for (int i = 0; i < Items.Count; i++)
                if (Items[i] != null) Items[i] = Items[i].ApplySavedCopy();
        }

        [DataMember(Name = "version")]
        public int Version = 5;

        [DataMember(Name = "alwaysOnTop")]
        public bool AlwaysOnTop;

        [DataMember(Name = "compact", EmitDefaultValue = false)]
        public bool Compact;

        // Optional layout choice; legacy compact Boolean remains readable.
        [DataMember(Name = "tileDisplayMode", EmitDefaultValue = false)]
        public string TileDisplayMode;

        // Optional 75–125% tile scale; 100% preserves existing layouts.
        [DataMember(Name = "tileScalePercent", EmitDefaultValue = false)]
        public int? TileScalePercent = FluentUi.DefaultTileScalePercent;

        [DataMember(Name = "groupingEnabled", EmitDefaultValue = false)]
        public bool GroupingEnabled;

        // Optional group layout; missing fields retain the original full-width,
        // vertically stacked appearance of existing apps.json profiles.
        [DataMember(Name = "groupWidthMode", EmitDefaultValue = false)]
        public string GroupWidthMode;

        [DataMember(Name = "groupLayoutMode", EmitDefaultValue = false)]
        public string GroupLayoutMode;

        [DataMember(Name = "canvasPositions", EmitDefaultValue = false)]
        public Dictionary<string, FreeCanvasRect> CanvasPositions;
        [DataMember(Name = "mainHeaderGroups", EmitDefaultValue = false)] public List<string> MainHeaderGroups;
        [DataMember(Name = "mainHeaderWidths", EmitDefaultValue = false)] public Dictionary<string, double> MainHeaderWidths;

        [DataMember(Name = "canvasMonitorPositions", EmitDefaultValue = false)]
        public Dictionary<string, Dictionary<string, FreeCanvasRect>> CanvasMonitorPositions;
        [DataMember(Name = "canvasSharedMonitors", EmitDefaultValue = false)]
        public List<string> CanvasSharedMonitors;

        internal IEnumerable<Dictionary<string, FreeCanvasRect>> AllCanvasLayouts()
        {
            if (CanvasPositions != null) yield return CanvasPositions;
            if (CanvasMonitorPositions != null)
                foreach (var positions in CanvasMonitorPositions.Values)
                    if (positions != null) yield return positions;
        }

        [DataMember(Name = "canvasGridStep", EmitDefaultValue = false)]
        public int? CanvasGridStep;

        [DataMember(Name = "canvasViewportMode", EmitDefaultValue = false)]
        public string CanvasViewportMode;

        [DataMember(Name = "canvasInitialized", EmitDefaultValue = false)]
        public bool CanvasInitialized;

        [DataMember(Name = "groupAlignment", EmitDefaultValue = false)]
        public string GroupAlignment;

        // Only non-default overrides are stored, keyed by the group's name.
        [DataMember(Name = "groupAlignmentOverrides", EmitDefaultValue = false)]
        public Dictionary<string, string> GroupAlignmentOverrides;

        // Free layout uses a 3x3 zone board; missing fields mean top-left.
        [DataMember(Name = "groupDefaultZone", EmitDefaultValue = false)]
        public string GroupDefaultZone;

        [DataMember(Name = "groupZoneOverrides", EmitDefaultValue = false)]
        public Dictionary<string, string> GroupZoneOverrides;

        [DataMember(Name = "groups")]
        public List<string> Groups = new List<string>();

        [DataMember(Name = "widgetGroups", EmitDefaultValue = false)]
        public List<PluginWidgetGroupConfig> WidgetGroups;

        [DataMember(Name = "widgetIndicators", EmitDefaultValue = false)]
        public List<PluginWidgetPlacementConfig> WidgetIndicators;

        [DataMember(Name = "showNetwork")]
        public bool ShowNetwork = true;

        // Retain the legacy targets for rollback; migrated profiles no longer run built-in probes.
        [DataMember(Name = "networkPluginMigrated", EmitDefaultValue = false)]
        public bool NetworkPluginMigrated;

        // Two fixed slots, never extra background requests. Null means original
        // ICMP+HTTPS targets 1.1.1.1 and ya.ru, compatible with older apps.json.
        [DataMember(Name = "networkCheck1Mode", EmitDefaultValue = false)]
        public string NetworkCheck1Mode;
        [DataMember(Name = "networkCheck1Target", EmitDefaultValue = false)]
        public string NetworkCheck1Target;
        [DataMember(Name = "networkCheck2Mode", EmitDefaultValue = false)]
        public string NetworkCheck2Mode;
        [DataMember(Name = "networkCheck2Target", EmitDefaultValue = false)]
        public string NetworkCheck2Target;

        // Optional in legacy apps.json. Null maps to the original detailed panel.
        [DataMember(Name = "bottomPanelMode", EmitDefaultValue = false)]
        public string BottomPanelMode;

        // IDs in display order; disabled modules are not rendered.
        [DataMember(Name = "bottomPanelFavorites", EmitDefaultValue = false)]
        public List<string> BottomPanelFavorites;

        // Independent of panel mode and of plugin versions. Null preserves legacy order.
        [DataMember(Name = "bottomIndicatorOrder", EmitDefaultValue = false)]
        public List<string> BottomIndicatorOrder;

        // Only used by categories mode. Null preserves all three in old configs.
        [DataMember(Name = "bottomPanelCategories", EmitDefaultValue = false)]
        public List<string> BottomPanelCategories;

        // Shared backdrop setting; missing legacy values mean fully opaque.
        // Controls, icons and text are never faded.
        [DataMember(Name = "bottomPanelOpacity", EmitDefaultValue = false)]
        public int? BottomPanelOpacity = 100;

        // Optional UI preference; older apps.json files load without conversion.
        [DataMember(Name = "settingsLastSection", EmitDefaultValue = false)]
        public string SettingsLastSection;

        // Legacy profiles without this field retain their Russian interface.
        [DataMember(Name = "interfaceLanguage", EmitDefaultValue = false)]
        public string InterfaceLanguage;

        // Main window content background only; independent of the dark control theme.
        [DataMember(Name = "mainBackgroundPreset", EmitDefaultValue = false)]
        public string MainBackgroundPreset = "blue-arcs";
        [DataMember(Name = "keepWallpaperResolution", EmitDefaultValue = false)]
        public bool KeepWallpaperResolution;

        [DataMember(Name = "backgroundRotation", EmitDefaultValue = false)]
        internal BackgroundRotationSettings BackgroundRotation;


        // Nullable to keep 2.12.0/earlier JSON compatible; default matches existing cards.
        [DataMember(Name = "groupOpacity", EmitDefaultValue = false)]
        public int? GroupOpacity = FluentUi.DefaultGroupOpacity;

        // Opt-in. Placement and panel visibility are independent preferences.
        [DataMember(Name = "musicEnabled", EmitDefaultValue = false)]
        public bool MusicEnabled;

        [DataMember(Name = "showWeather")]
        public bool ShowWeather = true;

        [DataMember(Name = "weatherCity", EmitDefaultValue = false)]
        public string WeatherCity = "";

        // Free, keyless providers: metno and openmeteo.
        [DataMember(Name = "weatherProvider", EmitDefaultValue = false)]
        public string WeatherProvider = "metno";

        [DataMember(Name = "weatherHighlights", EmitDefaultValue = false)]
        public bool? WeatherHighlights;

        // Legacy preference: old releases used this flag for minimizing.
        // When closeToTray is absent, keep that user's previous preference.
        [DataMember(Name = "minimizeToTray")]
        public bool MinimizeToTray = true;

        [DataMember(Name = "closeToTray", EmitDefaultValue = false)]
        public bool? CloseToTray;

        public bool CloseToTrayEnabled { get { return CloseToTray ?? MinimizeToTray; } }

        // Missing in older apps.json: stable releases only.
        [DataMember(Name = "checkBetaUpdates", EmitDefaultValue = false)]
        public bool CheckBetaUpdates;

        // Missing fields preserve the new default: daily background checks,
        // no preview plugins unless explicitly enabled.
        [DataMember(Name = "autoCheckCoreUpdates", EmitDefaultValue = false)]
        public bool? AutoCheckCoreUpdates = true;
        [DataMember(Name = "autoCheckPluginUpdates", EmitDefaultValue = false)]
        public bool? AutoCheckPluginUpdates = true;
        [DataMember(Name = "autoCheckUpdatesAtStartup", EmitDefaultValue = false)]
        public bool? AutoCheckUpdatesAtStartup = true;
        [DataMember(Name = "autoNotifyUpdates", EmitDefaultValue = false)]
        public bool? AutoNotifyUpdates = true;
        [DataMember(Name = "autoNotifyNewPlugins", EmitDefaultValue = false)]
        public bool? AutoNotifyNewPlugins;
        [DataMember(Name = "autoUpdateIntervalHours", EmitDefaultValue = false)]
        public int AutoUpdateIntervalHours = 24;
        [DataMember(Name = "autoCheckPluginPreviews", EmitDefaultValue = false)]
        public bool AutoCheckPluginPreviews;

        // User archives are opt-in; a selected external folder alone does not enable them.
        [DataMember(Name = "backupDirectory", EmitDefaultValue = false)]
        public string BackupDirectory;

        [DataMember(Name = "automaticBackupsEnabled", EmitDefaultValue = false)]
        public bool? AutomaticBackupsEnabled = false;

        [DataMember(Name = "backupBeforeUpdateEnabled", EmitDefaultValue = false)]
        public bool? BackupBeforeUpdateEnabled = true;

        // Only 1 or 7 days, 3/7/14 archives and 512/1024/2048/4096 MiB are supported.
        [DataMember(Name = "automaticBackupDays", EmitDefaultValue = false)]
        public int AutomaticBackupDays = 1;

        [DataMember(Name = "automaticBackupKeep", EmitDefaultValue = false)]
        public int AutomaticBackupKeep = 7;

        [DataMember(Name = "automaticBackupQuotaMb", EmitDefaultValue = false)]
        public int AutomaticBackupQuotaMb = 1024;

        [DataMember(Name = "backupExecutable", EmitDefaultValue = false)]
        public bool? BackupExecutable = true;

        [DataMember(Name = "backupPluginPackages", EmitDefaultValue = false)]
        public bool? BackupPluginPackages = true;

        [DataMember(Name = "backupReminders", EmitDefaultValue = false)]
        public bool? BackupReminders;
        [DataMember(Name = "backupCollections", EmitDefaultValue = false)]
        public bool? BackupCollections;
        [DataMember(Name = "backupCovers", EmitDefaultValue = false)]
        public bool? BackupCovers;
        [DataMember(Name = "backupBackgrounds", EmitDefaultValue = false)]
        public bool? BackupBackgrounds;
        [DataMember(Name = "backupWidgetLayout", EmitDefaultValue = false)]
        public bool? BackupWidgetLayout;
        [DataMember(Name = "backupPluginData", EmitDefaultValue = false)]
        public bool? BackupPluginData;

        // Portable archives use an explicit marker so empty widget layouts can
        // be distinguished from backups made by releases without plugins.
        [DataMember(Name = "pluginSettingsIncluded", EmitDefaultValue = false)]
        public bool PluginSettingsIncluded;
        [DataMember(Name = "archiveComponents", EmitDefaultValue = false)]
        public int? ArchiveComponents;

        // Nullable fields retain legacy defaults when absent from older apps.json.
        [DataMember(Name = "soundsEnabled", EmitDefaultValue = false)]
        public bool? SoundsEnabled = true;

        // Local delivery preference. Missing in old profiles means notifications
        // are enabled. Nullable so an explicit unmute is persisted as false.
        [DataMember(Name = "notificationsMuted", EmitDefaultValue = false)]
        public bool? NotificationsMuted;

        [DataMember(Name = "pomodoroSoundEnabled", EmitDefaultValue = false)]
        public bool? PomodoroSoundEnabled = true;

        [DataMember(Name = "remindersSoundEnabled", EmitDefaultValue = false)]
        public bool? RemindersSoundEnabled = false;

        // Null or an unrecognized profile preserves the legacy Windows sound.
        [DataMember(Name = "pomodoroSoundProfile", EmitDefaultValue = false)]
        public string PomodoroSoundProfile;
        [DataMember(Name = "reminderSoundProfile", EmitDefaultValue = false)]
        public string ReminderSoundProfile;
        [DataMember(Name = "countdownSoundProfile", EmitDefaultValue = false)]
        public string CountdownSoundProfile;
        [DataMember(Name = "notificationSoundVolume", EmitDefaultValue = false)]
        public int? NotificationSoundVolume;

        [DataMember(Name = "snoozeQuickMinutes", EmitDefaultValue = false)]
        public int[] SnoozeQuickMinutes = new int[] { 10, 30, 60 };

        // A missing preference uses the built-in choices. An empty array hides the block.
        [DataMember(Name = "reminderQuickTimes", EmitDefaultValue = false)]
        public ReminderQuickTime[] ReminderQuickTimes;

        [DataMember(Name = "snoozeLastMinutes", EmitDefaultValue = false)]
        public int SnoozeLastMinutes = 10;

        [DataMember(Name = "showPomodoro", EmitDefaultValue = false)]
        public bool ShowPomodoro = true;

        // Nullable flags retain enabled defaults when loading apps.json from 2.8.0.
        [DataMember(Name = "showCountdownTimer", EmitDefaultValue = false)]
        public bool? ShowCountdownTimer = true;

        // Optional module; null maps to enabled when upgrading older apps.json.
        [DataMember(Name = "showCollections", EmitDefaultValue = false)]
        public bool? ShowCollections = true;

        // Opt in, including old JSON profiles with no such field. Workout records stay outside apps.json.
        [DataMember(Name = "showWorkoutJournal", EmitDefaultValue = false)]
        public bool ShowWorkoutJournal;
        [DataMember(Name = "showShoppingLists", EmitDefaultValue = false)]
        public bool ShowShoppingLists;

        [DataMember(Name = "countdownSoundEnabled", EmitDefaultValue = false)]
        public bool? CountdownSoundEnabled = true;

        [DataMember(Name = "countdownDurationSeconds", EmitDefaultValue = false)]
        public int CountdownDurationSeconds = 300;

        [DataMember(Name = "pomodoroWorkMinutes", EmitDefaultValue = false)]
        public int PomodoroWorkMinutes = 25;

        [DataMember(Name = "pomodoroShortMinutes", EmitDefaultValue = false)]
        public int PomodoroShortMinutes = 5;

        [DataMember(Name = "pomodoroLongMinutes", EmitDefaultValue = false)]
        public int PomodoroLongMinutes = 15;

        [DataMember(Name = "tabataIntervals", EmitDefaultValue = false)]
        internal TabataIntervals TabataSettings;

        [DataMember(Name = "tabataPresets", EmitDefaultValue = false)]
        internal List<TabataPreset> TabataPresets;

        [DataMember(Name = "tabataPreset", EmitDefaultValue = false)]
        internal string SelectedTabataPreset;

        [DataMember(Name = "timerTabOrder", EmitDefaultValue = false)]
        internal List<string> TimerTabOrder;

        [DataMember(Name = "rdpKeepAwake", EmitDefaultValue = false)]
        public bool RdpKeepAwake;

        // Missing/invalid scope is deliberately RDP-only for old profiles.
        [DataMember(Name = "antiIdleScope", EmitDefaultValue = false)]
        public string AntiIdleScope;
        [DataMember(Name = "antiIdleKey", EmitDefaultValue = false)]
        public int AntiIdleKey;
        [DataMember(Name = "antiIdleSeconds", EmitDefaultValue = false)]
        public int AntiIdleSeconds;

        // Logical WPF window coordinates in DIPs, not physical pixels.
        // Separately tracked from tile positions; omitted in older configs.
        [DataMember(Name = "windowPlacementSaved", EmitDefaultValue = false)]
        public bool WindowPlacementSaved;

        [DataMember(Name = "windowLeft", EmitDefaultValue = false)]
        public double WindowLeft;

        [DataMember(Name = "windowTop", EmitDefaultValue = false)]
        public double WindowTop;

        [DataMember(Name = "windowWidth", EmitDefaultValue = false)]
        public double WindowWidth;

        [DataMember(Name = "windowHeight", EmitDefaultValue = false)]
        public double WindowHeight;

        [DataMember(Name = "windowMaximized", EmitDefaultValue = false)]
        public bool WindowMaximized;

        [DataMember(Name = "items")]
        public List<AppItem> Items = new List<AppItem>();
    }

    [DataContract]
    internal sealed class PluginSettingsDocument
    {
        [DataMember(Name = "version", IsRequired = true)]
        public int Version = 1;
        [DataMember(Name = "canvasPositions", EmitDefaultValue = false)] public Dictionary<string, FreeCanvasRect> CanvasPositions;
        [DataMember(Name = "canvasMonitorPositions", EmitDefaultValue = false)] public Dictionary<string, Dictionary<string, FreeCanvasRect>> CanvasMonitorPositions;
        [DataMember(Name = "canvasSharedMonitors", EmitDefaultValue = false)] public List<string> CanvasSharedMonitors;
        [DataMember(Name = "canvasGridStep", EmitDefaultValue = false)] public int? CanvasGridStep;
        [DataMember(Name = "canvasViewportMode", EmitDefaultValue = false)] public string CanvasViewportMode;
        [DataMember(Name = "canvasInitialized", EmitDefaultValue = false)] public bool CanvasInitialized;
        [DataMember(Name = "widgetGroups", EmitDefaultValue = false)]
        public List<PluginWidgetGroupConfig> WidgetGroups;
        [DataMember(Name = "widgetIndicators", EmitDefaultValue = false)]
        public List<PluginWidgetPlacementConfig> WidgetIndicators;
        [DataMember(Name = "backupExecutable", EmitDefaultValue = false)]
        public bool? BackupExecutable;
        [DataMember(Name = "backupPluginPackages", EmitDefaultValue = false)]
        public bool? BackupPluginPackages;
        [DataMember(Name = "backupReminders", EmitDefaultValue = false)]
        public bool? BackupReminders;
        [DataMember(Name = "backupCollections", EmitDefaultValue = false)]
        public bool? BackupCollections;
        [DataMember(Name = "backupCovers", EmitDefaultValue = false)]
        public bool? BackupCovers;
        [DataMember(Name = "backupBackgrounds", EmitDefaultValue = false)]
        public bool? BackupBackgrounds;
        [DataMember(Name = "backupWidgetLayout", EmitDefaultValue = false)]
        public bool? BackupWidgetLayout;
        [DataMember(Name = "backupPluginData", EmitDefaultValue = false)]
        public bool? BackupPluginData;

        internal static PluginSettingsDocument Capture(AppConfig c)
        {
            return new PluginSettingsDocument {
                CanvasPositions = c.CanvasPositions, CanvasGridStep = c.CanvasGridStep, CanvasViewportMode = c.CanvasViewportMode,
                CanvasInitialized = c.CanvasInitialized,
                CanvasMonitorPositions = FreeCanvasLayout.CopyMonitorPositions(c.CanvasMonitorPositions, null),
                CanvasSharedMonitors = c.CanvasSharedMonitors == null ? null : new List<string>(c.CanvasSharedMonitors),
                WidgetGroups = c.WidgetGroups, WidgetIndicators = c.WidgetIndicators,
                BackupExecutable = c.BackupExecutable, BackupPluginPackages = c.BackupPluginPackages,
                BackupReminders = c.BackupReminders, BackupCollections = c.BackupCollections,
                BackupCovers = c.BackupCovers, BackupBackgrounds = c.BackupBackgrounds,
                BackupWidgetLayout = c.BackupWidgetLayout, BackupPluginData = c.BackupPluginData
            };
        }

        internal void Apply(AppConfig c)
        {
            if (Version != 1) throw new InvalidDataException(UiLanguage.T("Неподдерживаемая версия настроек плагинов.", "Unsupported plugin settings version."));
            PluginWidgetGroupConfig.Validate(WidgetGroups, WidgetIndicators);
            c.CanvasPositions = FreeCanvasLayout.MergePositions(CanvasPositions, FreeCanvasLayout.NormalizeStep(CanvasGridStep),
                CanvasPositions, FreeCanvasLayout.NormalizeStep(CanvasGridStep), FreeCanvasLayout.NormalizeStep(CanvasGridStep));
            c.CanvasMonitorPositions = FreeCanvasLayout.CopyMonitorPositions(CanvasMonitorPositions, null);
            c.CanvasSharedMonitors = CanvasSharedMonitors == null ? null : new List<string>(CanvasSharedMonitors);
            c.CanvasGridStep = CanvasGridStep; c.CanvasViewportMode = CanvasViewportMode;
            c.CanvasInitialized = CanvasInitialized;
            c.WidgetGroups = WidgetGroups; c.WidgetIndicators = WidgetIndicators;
            c.BackupExecutable = BackupExecutable; c.BackupPluginPackages = BackupPluginPackages;
            c.BackupReminders = BackupReminders; c.BackupCollections = BackupCollections;
            c.BackupCovers = BackupCovers; c.BackupBackgrounds = BackupBackgrounds;
            c.BackupWidgetLayout = BackupWidgetLayout; c.BackupPluginData = BackupPluginData;
        }

        internal static void Clear(AppConfig c)
        {
            new PluginSettingsDocument().Apply(c);
            c.PluginSettingsIncluded = false;
            c.ArchiveComponents = null;
        }
    }

    // Selects the mutable data root before any other AppShelf type is touched.
    // The default profile is byte-for-byte the historical %APPDATA%\AppShelf.
    internal static class AppProfile
    {
        internal const string DataDirectoryArgument = "--data-dir";
        private static string dataDirectory;
        private static string profileHash;

        private static readonly string DefaultDataDirectory = ConfigStore.DefaultDataDirectory;

        internal static bool IsCustomDataDirectory { get { return dataDirectory != null; } }
        internal static string DataDirectory { get { return dataDirectory ?? DefaultDataDirectory; } }
        internal static string ProfileHash { get { return profileHash; } }

        internal static string ReadDataDirectory(string[] arguments)
        {
            if (arguments == null) return null;
            for (int i = 0; i < arguments.Length; i++)
            {
                string value = arguments[i];
                if (String.IsNullOrEmpty(value)) continue;
                if (String.Equals(value, DataDirectoryArgument, StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 >= arguments.Length || String.IsNullOrWhiteSpace(arguments[i + 1]))
                        throw new ArgumentException("--data-dir requires an absolute directory path.");
                    return arguments[i + 1];
                }
                if (value.StartsWith(DataDirectoryArgument + "=", StringComparison.OrdinalIgnoreCase))
                {
                    string inline = value.Substring(DataDirectoryArgument.Length + 1);
                    if (String.IsNullOrWhiteSpace(inline))
                        throw new ArgumentException("--data-dir requires an absolute directory path.");
                    return inline;
                }
            }
            return null;
        }

        internal static string[] RemoveDataDirectoryArgument(string[] arguments)
        {
            if (arguments == null) return new string[0];
            List<string> result = new List<string>(arguments.Length);
            for (int i = 0; i < arguments.Length; i++)
            {
                string value = arguments[i];
                if (String.Equals(value, DataDirectoryArgument, StringComparison.OrdinalIgnoreCase))
                {
                    i++;
                    continue;
                }
                if (value != null && value.StartsWith(DataDirectoryArgument + "=", StringComparison.OrdinalIgnoreCase))
                    continue;
                result.Add(value);
            }
            return result.ToArray();
        }

        internal static void Configure(string path)
        {
            if (String.IsNullOrWhiteSpace(path)) throw new ArgumentException("Empty data directory.");
            string full = NormalizeDataDirectory(path);
            if (String.Equals(full, ConfigStore.DefaultDataDirectory, StringComparison.OrdinalIgnoreCase))
            {
                dataDirectory = null;
                profileHash = null;
                return;
            }
            dataDirectory = full;
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(new UTF8Encoding(false, true).GetBytes(full.ToUpperInvariant()));
                var text = new StringBuilder(16);
                for (int i = 0; i < 8; i++) text.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                profileHash = text.ToString();
            }
        }

        // The mutex identity must not depend on a trailing separator or a
        // junction/symlink alias. Reject reparse components and hash the same
        // normalized path that ConfigStore will use.
        private static string NormalizeDataDirectory(string path)
        {
            if (!System.IO.Path.IsPathRooted(path))
                throw new ArgumentException("--data-dir requires an absolute directory path.");
            string full = System.IO.Path.GetFullPath(path);
            string root = System.IO.Path.GetPathRoot(full);
            while (full.Length > root.Length &&
                (full[full.Length - 1] == System.IO.Path.DirectorySeparatorChar ||
                 full[full.Length - 1] == System.IO.Path.AltDirectorySeparatorChar))
                full = full.Substring(0, full.Length - 1);
            if (String.Equals(full, root, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("The data directory cannot be a drive root.");
            if (ContainsReparsePoint(full))
                throw new ArgumentException("The data directory must not contain junctions or symbolic links.");
            return full;
        }

        private static bool ContainsReparsePoint(string path)
        {
            try
            {
                string current = System.IO.Path.GetFullPath(path);
                while (!String.IsNullOrEmpty(current))
                {
                    if (System.IO.Directory.Exists(current) &&
                        (System.IO.File.GetAttributes(current) & System.IO.FileAttributes.ReparsePoint) != 0)
                        return true;
                    System.IO.DirectoryInfo parent = System.IO.Directory.GetParent(current);
                    if (parent == null) break;
                    current = parent.FullName;
                }
            }
            catch { return true; }
            return false;
        }

        internal static string MutexName(string sid)
        {
            return "Global\\AppShelf.Profile." + sid +
                (IsCustomDataDirectory ? ".Test." + profileHash : "");
        }

        internal static bool IsInsideDataDirectory(string path)
        {
            if (String.IsNullOrWhiteSpace(path)) return false;
            try
            {
                string root = System.IO.Path.GetFullPath(DataDirectory).TrimEnd('\\') + "\\";
                string candidate = System.IO.Path.GetFullPath(path);
                return candidate.StartsWith(root, StringComparison.OrdinalIgnoreCase) ||
                    String.Equals(candidate.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }
    }

    public static class ConfigStore
    {
        // Keep the historical expression: the isolated test harness replaces it
        // to redirect tests without changing normal application behavior.
        internal static readonly string DefaultDataDirectory = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AppShelf");
        private static readonly string DefaultLocalDataDirectory = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppShelf");
        private static string dataDirectory = DefaultDataDirectory;
        private static string localDataDirectory = DefaultLocalDataDirectory;

        internal static void UseDataDirectory(string path)
        {
            if (String.IsNullOrWhiteSpace(path)) throw new ArgumentException("Empty data directory.");
            string full = System.IO.Path.GetFullPath(path);
            string root = System.IO.Path.GetPathRoot(full);
            while (full.Length > root.Length &&
                (full[full.Length - 1] == System.IO.Path.DirectorySeparatorChar ||
                 full[full.Length - 1] == System.IO.Path.AltDirectorySeparatorChar))
                full = full.Substring(0, full.Length - 1);
            dataDirectory = full;
            localDataDirectory = String.Equals(full, DefaultDataDirectory, StringComparison.OrdinalIgnoreCase)
                ? DefaultLocalDataDirectory : System.IO.Path.Combine(full, "Local");
        }

        internal static bool IsCustomDataDirectory
        {
            get { return !String.Equals(dataDirectory, DefaultDataDirectory, StringComparison.OrdinalIgnoreCase); }
        }

        public static string DirectoryPath { get { return dataDirectory; } }
        public static string LocalDataDirectory { get { return localDataDirectory; } }
        public static string FilePath { get { return System.IO.Path.Combine(DirectoryPath, "apps.json"); } }
        internal const string PluginSettingsName = "plugins-settings.json";
        internal static string PluginSettingsPath { get { return System.IO.Path.Combine(DirectoryPath, PluginSettingsName); } }
        public static string LogPath { get { return System.IO.Path.Combine(DirectoryPath, "error.log"); } }
        public static string ShortcutsDirectory { get { return System.IO.Path.Combine(DirectoryPath, "Shortcuts"); } }

        public static bool IsShortcut(string path)
        {
            if (String.IsNullOrWhiteSpace(path)) return false;
            string ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
            return ext == ".lnk" || ext == ".url";
        }

        public static bool IsOwnedShortcut(string path)
        {
            if (String.IsNullOrWhiteSpace(path)) return false;
            try
            {
                string expected = System.IO.Path.GetFullPath(ShortcutsDirectory).TrimEnd('\\') + "\\";
                return System.IO.Path.GetFullPath(path).StartsWith(expected, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        public static string CopyShortcut(string source)
        {
            Directory.CreateDirectory(ShortcutsDirectory);
            string name = Guid.NewGuid().ToString("N") + System.IO.Path.GetExtension(source).ToLowerInvariant();
            string target = System.IO.Path.Combine(ShortcutsDirectory, name);
            File.Copy(source, target, false);
            return target;
        }

        // Legacy versions stored references to .lnk/.url on the Desktop.
        // Make private copies once so users can safely delete those Desktop shortcuts.
        public static int MigrateShortcuts(AppConfig config, List<string> createdShortcuts)
        {
            int count = 0;
            foreach (AppItem item in config.Items)
            {
                if (item == null || !IsShortcut(item.Path) || IsOwnedShortcut(item.Path) || !File.Exists(item.Path))
                    continue;
                string original = item.Path;
                item.Path = CopyShortcut(original);
                createdShortcuts.Add(item.Path);
                item.SourcePath = original;
                count++;
            }
            return count;
        }

        private static DataContractJsonSerializer NewSerializer()
        {
            return new DataContractJsonSerializer(typeof(AppConfig));
        }

        private static AppConfig Read(string path)
        {
            using (FileStream input = File.OpenRead(path))
            {
                AppConfig data = (AppConfig)NewSerializer().ReadObject(input);
                if (data == null) throw new InvalidDataException(UiLanguage.T("Пустой файл настроек.", "Empty settings file."));
                if (data.Items == null) data.Items = new List<AppItem>();
                if (data.Groups == null) data.Groups = new List<string>();
                // Older profiles defaulted to true/null without a selected directory.
                // Preserve an existing configured policy, but do not opt in untouched profiles.
                data.AutomaticBackupsEnabled = !String.IsNullOrWhiteSpace(data.BackupDirectory) &&
                    data.AutomaticBackupsEnabled != false;
                if (AppProfile.IsCustomDataDirectory)
                {
                    // A test profile must not write backups into the installed profile.
                    if (String.IsNullOrWhiteSpace(data.BackupDirectory))
                        data.BackupDirectory = Path.Combine(ConfigStore.DirectoryPath, "Backups");
                    else if (!AppProfile.IsInsideDataDirectory(data.BackupDirectory))
                        data.BackupDirectory = null;
                    data.AutomaticBackupsEnabled = !String.IsNullOrWhiteSpace(data.BackupDirectory) &&
                        data.AutomaticBackupsEnabled != false;
                }
                PluginWidgetGroupConfig.Validate(data.WidgetGroups, data.WidgetIndicators);
                if (data.Version < 3)
                {
                    // Features introduced in 1.2 should be enabled for existing users.
                    data.ShowNetwork = true;
                    data.ShowWeather = true;
                    data.MinimizeToTray = true;
                    data.Version = 3;
                }
                if (data.Version < 4)
                {
                    data.ShowPomodoro = true;
                    data.Version = 4;
                }
                if (data.Version < 5) data.Version = 5;
                data.InterfaceLanguage = UiLanguage.Normalize(data.InterfaceLanguage);
                data.MainBackgroundPreset = FluentUi.NormalizeMainBackground(data.MainBackgroundPreset);
                data.BackgroundRotation = BackgroundRotationSettings.Normalize(data.BackgroundRotation);
                data.GroupOpacity = FluentUi.NormalizeGroupOpacity(data.GroupOpacity);
                data.BottomPanelOpacity = MainWindow.NormalizeBottomPanelOpacity(data.BottomPanelOpacity);
                data.BottomIndicatorOrder = MainWindow.NormalizeBottomIndicatorOrder(data.BottomIndicatorOrder);
                data.TileScalePercent = FluentUi.NormalizeTileScale(data.TileScalePercent);
                // Ignore damaged, non-finite or unreasonable geometry values.
                if (data.WindowPlacementSaved &&
                    (!IsValidGeometry(data.WindowLeft, data.WindowTop,
                        data.WindowWidth, data.WindowHeight)))
                    data.WindowPlacementSaved = false;
                // Also migrates the removed "yandex" provider without changing the JSON schema.
                if (data.WeatherProvider != "openmeteo" && data.WeatherProvider != "metno")
                    data.WeatherProvider = "metno";
                // Preserve old settings on load without rewriting the source file.
                if (data.TileDisplayMode != "compact" && data.TileDisplayMode != "normal" &&
                    data.TileDisplayMode != "labeled")
                    data.TileDisplayMode = data.Compact ? "compact" : "labeled";
                if (!data.SoundsEnabled.HasValue) data.SoundsEnabled = true;
                if (!data.PomodoroSoundEnabled.HasValue) data.PomodoroSoundEnabled = true;
                if (!data.RemindersSoundEnabled.HasValue) data.RemindersSoundEnabled = false;
                if (!data.ShowCountdownTimer.HasValue) data.ShowCountdownTimer = true;
                if (!data.ShowCollections.HasValue) data.ShowCollections = true;
                if (!data.CountdownSoundEnabled.HasValue) data.CountdownSoundEnabled = true;
                if (data.CountdownDurationSeconds < 1 || data.CountdownDurationSeconds > 86399)
                    data.CountdownDurationSeconds = 300;
                if (data.PomodoroWorkMinutes < 1 || data.PomodoroWorkMinutes > 240)
                    data.PomodoroWorkMinutes = 25;
                if (data.PomodoroShortMinutes < 1 || data.PomodoroShortMinutes > 120)
                    data.PomodoroShortMinutes = 5;
                if (data.PomodoroLongMinutes < 1 || data.PomodoroLongMinutes > 120)
                    data.PomodoroLongMinutes = 15;
                if (data.TabataSettings != null && !data.TabataSettings.IsValid) data.TabataSettings = null;
                if (data.TabataPresets != null)
                {
                    HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    data.TabataPresets.RemoveAll(preset => preset == null || !TabataPreset.IsUserName(preset.Name) ||
                        preset.Intervals == null || !preset.Intervals.IsValid || !names.Add(preset.Name));
                }
                if (data.SelectedTabataPreset != TabataPreset.StandardKey &&
                    (data.TabataPresets == null || !data.TabataPresets.Exists(preset => preset.Name == data.SelectedTabataPreset)))
                    data.SelectedTabataPreset = null;
                if (data.TimerTabOrder != null) data.TimerTabOrder = TimerTabOrder.Normalize(data.TimerTabOrder);
                return data;
            }
        }

        private static bool IsFinite(double number)
        {
            return !Double.IsNaN(number) && !Double.IsInfinity(number);
        }

        public static bool IsValidGeometry(double left, double top, double width, double height)
        {
            // Allow negative coordinates for monitors to the left/above the primary.
            return IsFinite(left) && IsFinite(top) && IsFinite(width) && IsFinite(height) &&
                Math.Abs(left) < 100000 && Math.Abs(top) < 100000 &&
                width >= 300 && width <= 20000 && height >= 250 && height <= 20000;
        }

        private static byte[] EncodePluginSettings(AppConfig config)
        {
            PluginWidgetGroupConfig.Validate(config.WidgetGroups, config.WidgetIndicators);
            using (MemoryStream stream = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(PluginSettingsDocument)).WriteObject(stream, PluginSettingsDocument.Capture(config));
                return stream.ToArray();
            }
        }

        private static void WritePluginSettings(byte[] bytes)
        {
            Directory.CreateDirectory(DirectoryPath);
            string temp = PluginSettingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (FileStream output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                { output.Write(bytes, 0, bytes.Length); output.Flush(true); }
                if (File.Exists(PluginSettingsPath)) File.Replace(temp, PluginSettingsPath, PluginSettingsPath + ".bak", true);
                else File.Move(temp, PluginSettingsPath);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        public static AppConfig Load(out string warning, out bool safeToSave)
        {
            AppConfig config = LoadShared(out warning, out safeToSave);
            if (!safeToSave) return config;
            try
            {
                if (File.Exists(PluginSettingsPath))
                {
                    using (FileStream input = File.OpenRead(PluginSettingsPath))
                    {
                        if (input.Length > 16L * 1024 * 1024) throw new InvalidDataException(UiLanguage.T("Слишком большой файл настроек плагинов.", "Plugin settings file is too large."));
                        PluginSettingsDocument extension = (PluginSettingsDocument)new DataContractJsonSerializer(typeof(PluginSettingsDocument)).ReadObject(input);
                        if (extension == null) throw new InvalidDataException(UiLanguage.T("Пустой файл настроек плагинов.", "Empty plugin settings file."));
                        extension.Apply(config);
                    }
                }
                else if (File.Exists(PluginSettingsPath + ".bak"))
                    throw new InvalidDataException(UiLanguage.T("Основной файл настроек плагинов отсутствует. Сохраните резервную копию и восстановите файл.", "Main plugin settings file is missing. Save a backup and restore the file."));
                else if (File.Exists(FilePath) && (config.WidgetGroups != null || config.WidgetIndicators != null ||
                    config.BackupExecutable.HasValue || config.BackupPluginPackages.HasValue))
                {
                    // Migrate early development builds without rewriting their original apps.json.
                    WritePluginSettings(EncodePluginSettings(config));
                }
            }
            catch (Exception ex)
            {
                Log(ex); safeToSave = false;
                warning = UiLanguage.T("Не удалось прочитать или перенести настройки плагинов. Сохранение отключено.\n", "Could not read or migrate plugin settings. Saving is disabled.\n") +
                    PluginSettingsPath + "\n" + ex.Message;
            }
            return config;
        }

        private static AppConfig LoadShared(out string warning, out bool safeToSave)
        {
            warning = null;
            safeToSave = true;
            string backupPath = FilePath + ".bak";
            if (!File.Exists(FilePath))
            {
                if (!File.Exists(backupPath)) return new AppConfig();
                safeToSave = false;
                try
                {
                    AppConfig backup = Read(backupPath);
                    warning = UiLanguage.T("Основной apps.json отсутствует. Загружена резервная копия; сохранение отключено.\n\n", "Main apps.json is missing. Backup loaded; saving disabled.\n\n") +
                        UiLanguage.T("Скопируй (не перемещай) файл ", "Copy (do not move) the file ") + backupPath + UiLanguage.T(" в ", " to ") + FilePath +
                        UiLanguage.T(" и перезапусти AppShelf. Резервная копия не изменена.", " and restart AppShelf. The backup has not been modified.");
                    return backup;
                }
                catch (Exception backupEx)
                {
                    Log(backupEx);
                    warning = UiLanguage.T("Основной apps.json отсутствует, резервная копия не читается:\n", "Main apps.json is missing and the backup is unreadable:\n") + backupPath +
                        "\n\n" + backupEx.Message + UiLanguage.T("\n\nСохранение отключено. Пустой список не является восстановленными данными.", "\n\nSaving is disabled. An empty list does not represent recovered data.");
                    return new AppConfig();
                }
            }
            try
            {
                return Read(FilePath);
            }
            catch (Exception ex)
            {
                Log(ex);
                if (File.Exists(backupPath))
                {
                    try
                    {
                        AppConfig backup = Read(backupPath);
                        // Do not replace a damaged primary file automatically.
                        safeToSave = false;
                        warning = UiLanguage.T("Основной файл настроек повреждён. Загружена резервная копия. ", "The main settings file is corrupt. Backup loaded. ") +
                                  UiLanguage.T("Во избежание потери данных сохранение отключено.\n\n", "Saving is disabled to prevent data loss.\n\n") +
                                  UiLanguage.T("Файлы: ", "Files: ") + FilePath + UiLanguage.T(" и ", " and ") + backupPath +
                                  UiLanguage.T("\n\nДля восстановления закрой AppShelf, переименуй повреждённый apps.json, ", "\n\nTo restore, close AppShelf and rename the corrupt apps.json, ") +
                                  UiLanguage.T("затем скопируй (не перемещай) apps.json.bak в apps.json и перезапусти программу. ", "then copy (do not move) apps.json.bak to apps.json and restart the program. ") +
                                  UiLanguage.T("Сохрани резервную копию и повреждённый файл до проверки данных.", "Keep both the backup and the corrupt file until you have verified the data.");
                        return backup;
                    }
                    catch (Exception backupEx)
                    {
                        Log(backupEx);
                    }
                }
                safeToSave = false;
                warning = UiLanguage.T("Не удалось прочитать настройки. Файл не перезаписан:\n", "Could not read settings. The file has not been overwritten:\n") +
                          FilePath + "\n\n" + ex.Message + UiLanguage.T("\n\nРезервная копия отсутствует или также не читается: ", "\n\nBackup is missing or unreadable: ") +
                          backupPath + UiLanguage.T("\nСохранение отключено. Пустой список не является восстановленными данными.", "\nSaving is disabled. An empty list does not represent recovered data.");
                return new AppConfig();
            }
        }

        public static void Save(AppConfig config)
        {
            Save(config, true);
        }

        internal static List<string> RetiredShortcutCandidates()
        {
            HashSet<string> paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try { AddShortcutReferences(FilePath + ".bak", paths, false); }
            catch (Exception ex) { Log(ex); }
            return new List<string>(paths);
        }

        private static void AddShortcutReferences(string filename, HashSet<string> paths, bool includeSources)
        {
            if (!File.Exists(filename)) return;
            foreach (AppItem item in Read(filename).Items)
            {
                if (item == null) continue;
                if (IsOwnedShortcut(item.Path)) paths.Add(System.IO.Path.GetFullPath(item.Path));
                if (includeSources && IsOwnedShortcut(item.SourcePath)) paths.Add(System.IO.Path.GetFullPath(item.SourcePath));
            }
        }

        internal static void CleanupRetiredShortcuts(IEnumerable<string> candidates)
        {
            HashSet<string> retained = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                // Unknown/unreadable state must never authorize deletion.
                if (!File.Exists(FilePath)) return;
                AddShortcutReferences(FilePath, retained, true);
                AddShortcutReferences(FilePath + ".bak", retained, true);
            }
            catch (Exception ex) { Log(ex); return; }
            foreach (string path in candidates)
                if (IsOwnedShortcut(path) && IsShortcut(path) && !retained.Contains(System.IO.Path.GetFullPath(path)))
                {
                    try { File.Delete(path); }
                    catch (Exception ex) { Log(ex); }
                }
        }

        internal static void Save(AppConfig config, bool cleanupShortcuts)
        {
            PluginWidgetGroupConfig.Validate(config.WidgetGroups, config.WidgetIndicators);
            List<string> retired = cleanupShortcuts ? RetiredShortcutCandidates() : null;
            System.IO.Directory.CreateDirectory(DirectoryPath);
            config.Version = 5;
            string tempPath = FilePath + ".tmp";
            byte[] extension = EncodePluginSettings(config);
            byte[] oldExtension = File.Exists(PluginSettingsPath) ? File.ReadAllBytes(PluginSettingsPath) : null;
            bool changedExtension = oldExtension == null || !System.Linq.Enumerable.SequenceEqual(oldExtension, extension);
            bool extensionWritten = false;
            AppConfig shared = config.Copy();
            PluginSettingsDocument.Clear(shared);
            try
            {
                using (FileStream output = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    NewSerializer().WriteObject(output, shared);
                    output.Flush(true);
                }
                if (changedExtension)
                {
                    WritePluginSettings(extension);
                    extensionWritten = true;
                }
                if (File.Exists(FilePath))
                {
                    File.Replace(tempPath, FilePath, FilePath + ".bak", true);
                }
                else
                {
                    File.Move(tempPath, FilePath);
                }
            }
            catch
            {
                if (extensionWritten)
                {
                    try
                    {
                        if (oldExtension == null) File.Delete(PluginSettingsPath);
                        else WritePluginSettings(oldExtension);
                    }
                    catch (Exception error) { Log(error); }
                }
                throw;
            }
            finally
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); }
                catch { }
            }
            if (cleanupShortcuts && retired.Count != 0) CleanupRetiredShortcuts(retired);
        }

        public static void Log(Exception error)
        {
            try
            {
                System.IO.Directory.CreateDirectory(DirectoryPath);
                File.AppendAllText(LogPath, "\r\n[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " +
                    error.ToString() + "\r\n");
            }
            catch { }
        }
    }

    public static class ShellIcon
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHFILEINFO
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szDisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
            public string szTypeName;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SHGetFileInfo(string path, uint fileAttributes,
            ref SHFILEINFO info, uint cbFileInfo, uint flags);

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr handle);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "ExtractIconExW")]
        private static extern uint ExtractIconEx(string file, int index,
            out IntPtr large, out IntPtr small, uint count);

        // SHGetFileInfo always overlays a shortcut arrow on .lnk files even
        // without SHGFI_LINKOVERLAY. Read the icon source of the link instead.
        public static ImageSource GetWithoutShortcutOverlay(string shortcutPath)
        {
            if (!String.Equals(System.IO.Path.GetExtension(shortcutPath),
                ".lnk", StringComparison.OrdinalIgnoreCase))
                return Get(shortcutPath);
            object shell = null, shortcut = null;
            try
            {
                Type type = Type.GetTypeFromProgID("WScript.Shell");
                if (type == null) return Get(shortcutPath);
                shell = Activator.CreateInstance(type);
                shortcut = type.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod,
                    null, shell, new object[] { shortcutPath });
                Type linkType = shortcut.GetType();
                string location = Convert.ToString(linkType.InvokeMember("IconLocation",
                    BindingFlags.GetProperty, null, shortcut, null)) ?? "";
                ImageSource extracted = FromIconLocation(location);
                if (extracted != null) return extracted;
                string target = Convert.ToString(linkType.InvokeMember("TargetPath",
                    BindingFlags.GetProperty, null, shortcut, null)) ?? "";
                target = Environment.ExpandEnvironmentVariables(target.Trim().Trim('"'));
                if (File.Exists(target) || Directory.Exists(target))
                    return Get(target);
            }
            catch (Exception ex) { ConfigStore.Log(ex); }
            finally
            {
                if (shortcut != null && Marshal.IsComObject(shortcut))
                    Marshal.FinalReleaseComObject(shortcut);
                if (shell != null && Marshal.IsComObject(shell))
                    Marshal.FinalReleaseComObject(shell);
            }
            // Keep a recognizable icon when a virtual/system link cannot be resolved.
            return Get(shortcutPath);
        }

        private static ImageSource FromIconLocation(string location)
        {
            if (String.IsNullOrWhiteSpace(location)) return null;
            string file = location.Trim();
            int index = 0, comma = file.LastIndexOf(',');
            if (comma >= 0)
            {
                int value;
                if (Int32.TryParse(file.Substring(comma + 1).Trim(), out value))
                {
                    index = value;
                    file = file.Substring(0, comma);
                }
            }
            file = Environment.ExpandEnvironmentVariables(file.Trim().Trim('"'));
            if (!File.Exists(file)) return null;
            IntPtr large = IntPtr.Zero, small = IntPtr.Zero;
            try
            {
                if (ExtractIconEx(file, index, out large, out small, 1) == 0)
                    return null;
                IntPtr chosen = large != IntPtr.Zero ? large : small;
                if (chosen == IntPtr.Zero) return null;
                BitmapSource icon = Imaging.CreateBitmapSourceFromHIcon(chosen,
                    Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                icon.Freeze();
                return icon;
            }
            finally
            {
                if (large != IntPtr.Zero) DestroyIcon(large);
                if (small != IntPtr.Zero && small != large) DestroyIcon(small);
            }
        }

        public static ImageSource Get(string path)
        {
            SHFILEINFO info = new SHFILEINFO();
            // SHGFI_ICON | SHGFI_LARGEICON. Shell resolves the icon stored in .lnk files.
            IntPtr result = SHGetFileInfo(path, 0, ref info,
                (uint)Marshal.SizeOf(typeof(SHFILEINFO)), 0x00000100);
            if (result == IntPtr.Zero || info.hIcon == IntPtr.Zero) return null;
            try
            {
                BitmapSource image = Imaging.CreateBitmapSourceFromHIcon(info.hIcon,
                    Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                image.Freeze();
                return image;
            }
            finally
            {
                DestroyIcon(info.hIcon);
            }
        }
    }

    public sealed class ShortcutTarget
    {
        public string Path;
        public string Arguments;
        public string WorkingDirectory;
    }

    public static class Launcher
    {
        private static string Extension(string path)
        {
            return System.IO.Path.GetExtension(path).ToLowerInvariant();
        }

        private static string WorkingFolder(string file)
        {
            string dir = System.IO.Path.GetDirectoryName(file);
            return dir == null ? Environment.CurrentDirectory : dir;
        }

        private static ShortcutTarget ResolveShortcut(string file)
        {
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null)
                throw new NotSupportedException(UiLanguage.T("Windows Script Host недоступен; невозможно определить цель ярлыка.", "Windows Script Host is unavailable; cannot resolve the shortcut target."));

            object shell = null;
            object shortcut = null;
            try
            {
                shell = Activator.CreateInstance(shellType);
                shortcut = shellType.InvokeMember("CreateShortcut",
                    BindingFlags.InvokeMethod, null, shell, new object[] { file });
                Type shortcutType = shortcut.GetType();
                object path = shortcutType.InvokeMember("TargetPath", BindingFlags.GetProperty,
                    null, shortcut, null);
                object args = shortcutType.InvokeMember("Arguments", BindingFlags.GetProperty,
                    null, shortcut, null);
                object folder = shortcutType.InvokeMember("WorkingDirectory", BindingFlags.GetProperty,
                    null, shortcut, null);
                return new ShortcutTarget
                {
                    Path = Environment.ExpandEnvironmentVariables(Convert.ToString(path) ?? ""),
                    Arguments = Convert.ToString(args) ?? "",
                    WorkingDirectory = Environment.ExpandEnvironmentVariables(Convert.ToString(folder) ?? "")
                };
            }
            finally
            {
                if (shortcut != null && Marshal.IsComObject(shortcut)) Marshal.FinalReleaseComObject(shortcut);
                if (shell != null && Marshal.IsComObject(shell)) Marshal.FinalReleaseComObject(shell);
            }
        }

        internal static string ExecutableLocation(AppItem item)
        {
            if (item == null || String.Equals(item.Kind, "folder", StringComparison.OrdinalIgnoreCase) ||
                String.IsNullOrWhiteSpace(item.Path)) return null;
            try
            {
                string target = item.Path;
                if (Extension(target) == ".lnk")
                {
                    if (!File.Exists(target)) return null;
                    target = ResolveShortcut(target).Path;
                }
                if (String.IsNullOrWhiteSpace(target) || Extension(target) != ".exe" ||
                    target.IndexOf('"') >= 0 || !System.IO.Path.IsPathRooted(target)) return null;
                string full = System.IO.Path.GetFullPath(target);
                return String.Equals(full, target, StringComparison.OrdinalIgnoreCase) ? full : null;
            }
            catch (Exception ex)
            {
                if (ex is ArgumentException || ex is IOException || ex is UnauthorizedAccessException ||
                    ex is NotSupportedException || ex is COMException || ex is TargetInvocationException)
                    return null;
                throw;
            }
        }

        internal static void ShowExecutableLocation(AppItem item)
        {
            string target = ExecutableLocation(item);
            if (target == null || !File.Exists(target))
                throw new FileNotFoundException(UiLanguage.T("Исполняемый файл не найден.", "Executable not found."), target);

            // Select the file in Explorer; never launch the target or pass shortcut arguments.
            using (Process.Start(new ProcessStartInfo
            {
                FileName = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                Arguments = "/select,\"" + target + "\"",
                UseShellExecute = false
            })) { }
        }

        public static void Start(AppItem item, bool elevated)
        {
            string path = item.Path;
            if (!File.Exists(path) && !System.IO.Directory.Exists(path))
                throw new FileNotFoundException(UiLanguage.T("Ярлык или программа больше не существует: ", "Shortcut or program no longer exists: ") + path);

            ProcessStartInfo psi = new ProcessStartInfo();
            psi.UseShellExecute = true;
            psi.WorkingDirectory = System.IO.Directory.Exists(path) ? path : WorkingFolder(path);

            if (!elevated)
            {
                psi.FileName = path;
            }
            else
            {
                if (System.IO.Directory.Exists(path) || Extension(path) == ".url")
                    throw new NotSupportedException(UiLanguage.T("Для папок и интернет-ссылок запуск от администратора не поддерживается.", "Running as administrator is not supported for folders or web links."));

                ShortcutTarget resolved = new ShortcutTarget { Path = path, Arguments = "", WorkingDirectory = "" };
                if (Extension(path) == ".lnk") resolved = ResolveShortcut(path);

                if (String.IsNullOrWhiteSpace(resolved.Path))
                    throw new NotSupportedException(UiLanguage.T("Это системный или виртуальный ярлык. Windows не предоставляет путь к EXE для запуска с правами администратора.", "This is a system or virtual shortcut. Windows does not provide an EXE path for elevated launch."));

                string target = Environment.ExpandEnvironmentVariables(resolved.Path);
                string targetExt = Extension(target);
                string arguments = resolved.Arguments ?? "";
                string workDir = !String.IsNullOrWhiteSpace(resolved.WorkingDirectory)
                    ? resolved.WorkingDirectory : WorkingFolder(target);

                if (targetExt == ".bat" || targetExt == ".cmd")
                {
                    // cmd.exe runs elevated; scripts with paths containing double quotes are not supported.
                    if (target.IndexOf('"') >= 0) throw new NotSupportedException(UiLanguage.T("Недопустимые кавычки в пути скрипта.", "Invalid quotation marks in script path."));
                    string cmd = Environment.GetEnvironmentVariable("ComSpec");
                    if (String.IsNullOrEmpty(cmd)) cmd = System.IO.Path.Combine(Environment.SystemDirectory, "cmd.exe");
                    arguments = "/d /s /c \"\"" + target + "\" " + arguments + "\"";
                    target = cmd;
                }
                else if (targetExt == ".msc")
                {
                    arguments = "\"" + target + "\" " + arguments;
                    target = System.IO.Path.Combine(Environment.SystemDirectory, "mmc.exe");
                }
                else if (targetExt != ".exe" && targetExt != ".com")
                {
                    throw new NotSupportedException(
                        UiLanguage.T("Запуск от администратора поддерживается для EXE, COM, BAT, CMD, MSC ", "Running as administrator is supported for EXE, COM, BAT, CMD, MSC ") +
                        UiLanguage.T("и обычных ярлыков на эти файлы. Цель: ", "and regular shortcuts to these files. Target: ") + target);
                }

                psi.FileName = target;
                psi.Arguments = arguments;
                psi.WorkingDirectory = System.IO.Directory.Exists(workDir) ? workDir : WorkingFolder(path);
                psi.Verb = "runas"; // Standard Windows UAC prompt. No elevation bypass.
            }

            Process process = Process.Start(psi);
            if (process != null) process.Dispose();
        }
    }

    [DataContract]
    public sealed class GeoSearchResponse
    {
        [DataMember(Name = "results")]
        public List<GeoPlace> Results;
    }

    [DataContract]
    public sealed class GeoPlace
    {
        [DataMember(Name = "name")]
        public string Name;
        [DataMember(Name = "country")]
        public string Country;
        [DataMember(Name = "latitude")]
        public double? Latitude;
        [DataMember(Name = "longitude")]
        public double? Longitude;
        [DataMember(Name = "timezone")]
        public string TimeZone;
    }

    [DataContract]
    public sealed class ForecastResponse
    {
        [DataMember(Name = "current")]
        public CurrentWeather Current;
        [DataMember(Name = "daily")]
        public DailyWeather Daily;
    }

    [DataContract]
    public sealed class CurrentWeather
    {
        [DataMember(Name = "temperature_2m")]
        public double? Temperature;
        [DataMember(Name = "apparent_temperature")]
        public double? ApparentTemperature;
        [DataMember(Name = "weather_code")]
        public int? Code;
    }

    [DataContract]
    public sealed class DailyWeather
    {
        [DataMember(Name = "time")]
        public List<string> Dates;
        [DataMember(Name = "weather_code")]
        public List<int?> Codes;
        [DataMember(Name = "temperature_2m_max")]
        public List<double?> Max;
        [DataMember(Name = "temperature_2m_min")]
        public List<double?> Min;
        [DataMember(Name = "apparent_temperature_max")]
        public List<double?> ApparentMax;
        [DataMember(Name = "apparent_temperature_min")]
        public List<double?> ApparentMin;
        [DataMember(Name = "precipitation_probability_max")]
        public List<int?> PrecipitationProbability;
        [DataMember(Name = "wind_gusts_10m_max")]
        public List<double?> WindGustMax;
    }

    [DataContract]
    public sealed class WeatherDay
    {
        [DataMember(Name = "date")] public DateTime Date;
        [DataMember(Name = "condition")] public string Condition;
        [DataMember(Name = "min")] public double? Min;
        [DataMember(Name = "max")] public double? Max;
        [DataMember(Name = "apparentMin")] public double? ApparentMin;
        [DataMember(Name = "apparentMax")] public double? ApparentMax;
        [DataMember(Name = "precipitationProbability")] public int? PrecipitationProbability;
        [DataMember(Name = "windGustMax", EmitDefaultValue = false)] public double? WindGustMax;
    }

    [DataContract]
    public sealed class WeatherSnapshot
    {
        // Transient provenance. The disk cache already stores its own UTC timestamp.
        internal DateTime? CacheSavedUtc;
        [DataMember(Name = "city")] public string City;
        [DataMember(Name = "source")] public string Source;
        [DataMember(Name = "temperature")] public double Temperature;
        [DataMember(Name = "apparentTemperature")] public double? ApparentTemperature;
        [DataMember(Name = "dailyRangeNote")] public string DailyRangeNote;
        [DataMember(Name = "condition")] public string Condition;
        [DataMember(Name = "updatedAt")] public DateTime UpdatedAt;
        [DataMember(Name = "days")] public List<WeatherDay> Days = new List<WeatherDay>();

        public static string TemperatureText(double? value)
        {
            return value.HasValue ? value.Value.ToString("0", CultureInfo.CurrentCulture) + " °C" : UiLanguage.T("н/д", "n/a");
        }

        internal static string DisplayCondition(string condition)
        {
            if (UiLanguage.Current != UiLanguage.English) return condition;
            switch (condition)
            {
                case "н/д": return "n/a";
                case "ясно": return "clear";
                case "малооблачно": return "mostly clear";
                case "пасмурно": return "overcast";
                case "туман": return "fog";
                case "морось": return "drizzle";
                case "дождь": return "rain";
                case "снег": return "snow";
                case "гроза": return "thunderstorm";
                case "переменная погода": return "variable weather";
                case "мокрый снег": return "sleet";
                case "переменная облачность": return "partly cloudy";
                case "облачно": return "cloudy";
                default: return condition;
            }
        }

        internal static string DisplayRangeNote(string note)
        {
            if (note == "Диапазоны — по точкам прогноза за местный день города, не измеренные суточные экстремумы.")
                return UiLanguage.T(note, "Ranges use forecast points for the city's local day, not measured daily extremes.");
            return note;
        }

        public string Summary()
        {
            return City + ": " + CompactSummary();
        }

        public string CompactSummary()
        {
            return TemperatureText(Temperature) +
                UiLanguage.T(" · ощущается как ", " · feels like ") + TemperatureText(ApparentTemperature) +
                " · " + DisplayCondition(Condition);
        }
    }

    // Compatibility layer for the old .NET Framework compiler used by Build-AppShelf.cmd.
    // Do not weaken certificate validation or enable obsolete TLS protocols.
    public static class NetworkTls
    {
        private static bool _fallbackUsed;
        private static readonly object Sync = new object();

        public static void Configure()
        {
            if (Environment.Version.Major != 4) return; // .NET 8 uses OS defaults itself.
            // Old-targeted Framework EXEs otherwise can inherit TLS 1.0 era defaults.
            AppContext.SetSwitch("Switch.System.Net.DontEnableSystemDefaultTlsVersions", false);
            AppContext.SetSwitch("Switch.System.Net.DontEnableSchUseStrongCrypto", false);
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)0; // SystemDefault
        }

        public static bool RetryWithTls12()
        {
            if (Environment.Version.Major != 4) return false;
            lock (Sync)
            {
                if (_fallbackUsed) return false;
                _fallbackUsed = true;
                // Fallback for Windows/.NET Framework that cannot negotiate with SystemDefault.
                // TLS 1.2 is supported by Open-Meteo; no SSL3/TLS 1.0 and no certificate bypass.
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
                return true;
            }
        }
    }

    public static partial class WeatherClient
    {
        private const int WeatherTimeoutMilliseconds = 9000;
        private const int MaxWeatherJsonBytes = 2 * 1024 * 1024;

        // An exception may outlive its HTTP response. Capture the number while
        // we own the response; error presentation never needs its headers/body.
        private const string HttpStatusKey = "AppShelf.HttpStatusCode";

        internal static int? WeatherHttpStatus(WebException error)
        {
            int? captured = error.Data[HttpStatusKey] as int?;
            if (captured.HasValue) return captured;
            var live = error.Response as HttpWebResponse;
            if (live == null) return null;
            try { return (int)live.StatusCode; }
            catch (ObjectDisposedException) { return null; }
        }

        private static async Task<T> ReadJson<T>(string url, string stage, bool allowTlsRetry = true)
        {
            using (CancellationTokenSource timeout = new CancellationTokenSource(WeatherTimeoutMilliseconds))
            {
                CancellationToken token = timeout.Token;
                Task<T> work = Task.Run(delegate { return ReadJsonWorker<T>(url, stage, allowTlsRetry, token); });
                try
                {
                    if (await Task.WhenAny(work, Task.Delay(Timeout.Infinite, token)).ConfigureAwait(false) != work)
                    {
                        // Observe a late failure after Abort, without holding up the Dispatcher.
                        GC.KeepAlive(work.ContinueWith(delegate(Task<T> failed) { GC.KeepAlive(failed.Exception); },
                            CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                            TaskScheduler.Default));
                        throw new TimeoutException(stage + UiLanguage.T(": превышено время ожидания (9 с).", ": request timed out (9 s)."));
                    }
                    try { return await work.ConfigureAwait(false); }
                    catch (Exception ex)
                    {
                        if (token.IsCancellationRequested)
                            throw new TimeoutException(stage + UiLanguage.T(": превышено время ожидания (9 с).", ": request timed out (9 s)."), ex);
                        throw;
                    }
                }
                finally { timeout.Cancel(); }
            }
        }

        private static T ParseMetCachedJson<T>(byte[] body, string stage)
        {
            if (body == null || body.Length == 0 || body.Length > MaxWeatherJsonBytes)
                throw new InvalidDataException(stage + UiLanguage.T(": повреждён кеш HTTP-ответа.", ": HTTP response cache is corrupt."));
            using (MemoryStream cached = new MemoryStream(body, false))
                return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(cached);
        }

        private static T ReadJsonWorker<T>(string url, string stage, bool allowTlsRetry, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = "GET";
            Version version = typeof(WeatherClient).Assembly.GetName().Version;
            string appVersion = version == null ? "unknown" :
                version.Major + "." + version.Minor + "." + version.Build;
            // Public Issues URL provides a project contact without exposing a personal email.
            request.UserAgent = "AppShelf/" + appVersion +
                " (+https://github.com/mishakov1c/app_shelf/issues)";
            request.Accept = "application/json";
            bool metNorway = String.Equals(request.RequestUri.Host, "api.met.no",
                StringComparison.OrdinalIgnoreCase);
            MetHttpCacheEntry cachedMet = metNorway ? MetHttpResponseCache.Get(url) : null;
            if (cachedMet != null)
            {
                token.ThrowIfCancellationRequested();
                // Never send a request while Expires (or the three-hour minimum)
                // prevents repeating the same locationforecast query.
                DateTime now = DateTime.UtcNow;
                if (now.Ticks < cachedMet.ExpiresUtcTicks)
                {
                    DateTime saved = new DateTime(cachedMet.SavedUtcTicks, DateTimeKind.Utc);
                    if (!WeatherDiskCache.IsFresh(saved, now)) throw new WeatherCacheExpiredException();
                    T result = ParseMetCachedJson<T>(cachedMet.Body, stage);
                    var local = (object)result as MetResponse;
                    if (local != null) local.CacheSavedUtc = saved;
                    return result;
                }
                DateTimeOffset modified;
                if (!String.IsNullOrWhiteSpace(cachedMet.LastModified) &&
                    DateTimeOffset.TryParse(cachedMet.LastModified, CultureInfo.InvariantCulture,
                        DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeUniversal, out modified) &&
                    modified.UtcDateTime <= DateTime.UtcNow)
                    request.IfModifiedSince = modified.UtcDateTime;
            }
            if (metNorway)
            {
                // MET Norway requires redirect and gzip/deflate support. The framework
                // advertises both encodings and decodes the response before JSON parsing.
                request.AllowAutoRedirect = true;
                request.MaximumAutomaticRedirections = 5;
                request.AutomaticDecompression =
                    DecompressionMethods.GZip | DecompressionMethods.Deflate;
            }
            else
            {
                // Open-Meteo's deflate responses caused a .NET Framework decompression
                // error ("Длина блока не соответствует дополнению"). Preserve the
                // working uncompressed request for both its forecast and geocoding.
                request.AutomaticDecompression = DecompressionMethods.None;
                request.Headers[HttpRequestHeader.AcceptEncoding] = "identity";
            }
            request.Timeout = WeatherTimeoutMilliseconds;
            request.ReadWriteTimeout = WeatherTimeoutMilliseconds;
            bool retryTls = false;
            using (token.Register(request.Abort))
            {
                try
                {
                    using (WebResponse response = request.GetResponse())
                    using (Stream stream = response.GetResponseStream())
                    {
                        // Do not trust a final HTTP response after redirection.
                        if (metNorway && (response.ResponseUri == null ||
                            response.ResponseUri.Scheme != Uri.UriSchemeHttps))
                            throw new InvalidDataException(stage + UiLanguage.T(": ответ получен не по HTTPS.", ": response was not received over HTTPS."));
                        HttpWebResponse metResponse = metNorway ? response as HttpWebResponse : null;
                        if (metResponse != null && metResponse.StatusCode == HttpStatusCode.NotModified)
                        {
                            if (cachedMet == null)
                                throw new InvalidDataException(stage + UiLanguage.T(": 304 без сохранённого ответа.", ": 304 without a cached response."));
                            T unchanged = ParseMetCachedJson<T>(cachedMet.Body, stage);
                            token.ThrowIfCancellationRequested();
                            MetHttpResponseCache.Save(url, cachedMet.Body,
                                metResponse.Headers[HttpResponseHeader.LastModified],
                                metResponse.Headers[HttpResponseHeader.Expires], cachedMet);
                            return unchanged;
                        }
                        if (stream == null) throw new InvalidDataException(stage + UiLanguage.T(": пустой ответ сервера.", ": empty server response."));
                        if (response.ContentLength > MaxWeatherJsonBytes)
                            throw new InvalidDataException(stage + UiLanguage.T(": JSON превышает лимит 2 МиБ.", ": JSON exceeds the 2 MiB limit."));
                        using (MemoryStream json = new MemoryStream())
                        {
                            byte[] buffer = new byte[8192];
                            int count;
                            try
                            {
                                while ((count = stream.Read(buffer, 0, buffer.Length)) != 0)
                                {
                                    token.ThrowIfCancellationRequested();
                                    if (json.Length + count > MaxWeatherJsonBytes)
                                        throw new InvalidDataException(stage + UiLanguage.T(": JSON превышает лимит 2 МиБ.", ": JSON exceeds the 2 MiB limit."));
                                    json.Write(buffer, 0, count);
                                }
                            }
                            catch (IOException error)
                            {
                                SocketException socket = error.InnerException as SocketException;
                                if (socket == null ||
                                    (socket.SocketErrorCode != SocketError.ConnectionReset &&
                                     socket.SocketErrorCode != SocketError.ConnectionAborted &&
                                     socket.SocketErrorCode != SocketError.NetworkReset))
                                    throw;
                                throw new WebException(stage + UiLanguage.T(": соединение прервано при получении JSON.", ": connection interrupted while receiving JSON."),
                                    error, WebExceptionStatus.ReceiveFailure, null);
                            }
                            token.ThrowIfCancellationRequested();
                            // Content-Length is measured on the HTTP wire. For compressed
                            // MET responses it cannot be compared to decompressed JSON.
                            if (!metNorway && response.ContentLength >= 0 &&
                                json.Length < response.ContentLength)
                                throw new WebException(stage + UiLanguage.T(": соединение закрыто до получения полного JSON.", ": connection closed before receiving complete JSON."),
                                    WebExceptionStatus.ConnectionClosed);
                            json.Position = 0;
                            T result = (T)new DataContractJsonSerializer(typeof(T)).ReadObject(json);
                            token.ThrowIfCancellationRequested();
                            if (metNorway)
                                MetHttpResponseCache.Save(url, json.ToArray(),
                                    response.Headers[HttpResponseHeader.LastModified],
                                    response.Headers[HttpResponseHeader.Expires], null);
                            return result;
                        }
                    }
                }
                catch (WebException ex)
                {
                    int? status = WeatherHttpStatus(ex);
                    if (status.HasValue) ex.Data[HttpStatusKey] = status.Value;
                    using (WebResponse ownedErrorResponse = ex.Response)
                    {
                        if (ex.Status == WebExceptionStatus.Timeout)
                            throw new TimeoutException(stage + UiLanguage.T(": превышено время ожидания (9 с).", ": request timed out (9 s)."), ex);

                        // .NET Framework exposes a conditional 304 as ProtocolError.
                        if (metNorway && status == (int)HttpStatusCode.NotModified && cachedMet != null)
                        {
                            if (ownedErrorResponse.ResponseUri == null ||
                                ownedErrorResponse.ResponseUri.Scheme != Uri.UriSchemeHttps)
                                throw new InvalidDataException(stage + UiLanguage.T(": ответ 304 получен не по HTTPS.", ": 304 response was not received over HTTPS."));
                            T unchanged = ParseMetCachedJson<T>(cachedMet.Body, stage);
                            token.ThrowIfCancellationRequested();
                            MetHttpResponseCache.Save(url, cachedMet.Body,
                                ownedErrorResponse.Headers[HttpResponseHeader.LastModified],
                                ownedErrorResponse.Headers[HttpResponseHeader.Expires], cachedMet);
                            return unchanged;
                        }
                        retryTls = allowTlsRetry && ex.Status == WebExceptionStatus.SecureChannelFailure &&
                            NetworkTls.RetryWithTls12();
                        if (!retryTls)
                            throw new InvalidOperationException(stage + ": " + (status.HasValue
                                ? "HTTP " + status.Value.ToString(CultureInfo.InvariantCulture) : ex.Status.ToString()), ex);
                    }
                }
            }
            if (retryTls) return ReadJsonWorker<T>(url, stage, false, token);
            throw new InvalidOperationException(stage + UiLanguage.T(": неизвестная ошибка TLS.", ": unknown TLS error."));
        }

        public static bool IsKemerovo(string city)
        {
            string normalized = city.Trim().ToLowerInvariant().Replace('ё', 'е');
            return normalized == "кемерово" || normalized == "kemerovo" || normalized == "кемерово, россия" ||
                normalized == "kemerovo, russia";
        }

        public static async Task<WeatherSnapshot> GetForecast(string city, string provider)
        {
            string title;
            string timeZoneId = null;
            double latitude, longitude;
            if (IsKemerovo(city))
            {
                // Verified UNGEGN city coordinates; avoids a second API host for Kemerovo.
                title = "Кемерово";
                latitude = 55.333333;
                longitude = 86.083333;
            }
            else
            {
                string query = Uri.EscapeDataString(city.Trim());
                GeoSearchResponse result = await ReadJson<GeoSearchResponse>(
                    "https://geocoding-api.open-meteo.com/v1/search?name=" + query +
                    "&count=5&language=ru&format=json", UiLanguage.T("Поиск города", "City lookup"));
                if (result == null || result.Results == null || result.Results.Count == 0)
                    throw new InvalidOperationException(UiLanguage.T("Город не найден: ", "City not found: ") + city);
                GeoPlace place = result.Results[0];
                if (place == null || !place.Latitude.HasValue || !place.Longitude.HasValue ||
                    Double.IsNaN(place.Latitude.Value) || Double.IsNaN(place.Longitude.Value) ||
                    Math.Abs(place.Latitude.Value) > 90 || Math.Abs(place.Longitude.Value) > 180)
                    throw new InvalidDataException(UiLanguage.T("Поиск города: отсутствуют корректные координаты.", "City lookup: no valid coordinates."));
                title = place.Name;
                latitude = place.Latitude.Value;
                longitude = place.Longitude.Value;
                timeZoneId = place.TimeZone;
            }
            string lat = latitude.ToString("R", CultureInfo.InvariantCulture);
            string lon = longitude.ToString("R", CultureInfo.InvariantCulture);
            if (provider != "openmeteo")
                return await GetMetNorwayForecast(title, lat, lon, IsKemerovo(city), timeZoneId);
            // One HTTPS request provides current conditions plus exactly seven local calendar days.
            ForecastResponse forecast = await ReadJson<ForecastResponse>(
                "https://api.open-meteo.com/v1/forecast?latitude=" + lat + "&longitude=" + lon +
                "&current=temperature_2m,apparent_temperature,weather_code" +
                "&daily=weather_code,temperature_2m_max,temperature_2m_min," +
                "apparent_temperature_max,apparent_temperature_min,precipitation_probability_max,wind_gusts_10m_max" +
                "&wind_speed_unit=ms&timezone=auto&forecast_days=7", UiLanguage.T("Прогноз погоды", "Weather forecast"));
            if (forecast == null || forecast.Current == null || !forecast.Current.Temperature.HasValue || forecast.Daily == null)
                throw new InvalidDataException(UiLanguage.T("Прогноз погоды: сервер вернул неполные данные.", "Weather forecast: incomplete server response."));
            DailyWeather daily = forecast.Daily;
            if (daily.Dates == null)
                throw new InvalidDataException(UiLanguage.T("Прогноз погоды: отсутствуют ежедневные показатели.", "Weather forecast: daily values missing."));
            int count = daily.Dates.Count;
            if (count > 7) count = 7;
            if (count == 0)
                throw new InvalidDataException(UiLanguage.T("Прогноз погоды: неполный прогноз на неделю.", "Weather forecast: incomplete weekly forecast."));

            WeatherSnapshot snapshot = new WeatherSnapshot
            {
                City = title,
                Source = "Open-Meteo",
                Temperature = forecast.Current.Temperature.Value,
                ApparentTemperature = forecast.Current.ApparentTemperature,
                Condition = Describe(forecast.Current.Code),
                UpdatedAt = DateTime.Now
            };
            for (int i = 0; i < count; i++)
            {
                DateTime day;
                if (!DateTime.TryParseExact(daily.Dates[i], "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out day))
                    throw new InvalidDataException(UiLanguage.T("Прогноз погоды: неверная дата ", "Weather forecast: invalid date ") + daily.Dates[i]);
                snapshot.Days.Add(new WeatherDay
                {
                    Date = day,
                    Condition = Describe(DailyValue(daily.Codes, i)),
                    Min = DailyValue(daily.Min, i), Max = DailyValue(daily.Max, i),
                    ApparentMin = DailyValue(daily.ApparentMin, i), ApparentMax = DailyValue(daily.ApparentMax, i),
                    WindGustMax = DailyValue(daily.WindGustMax, i),
                    PrecipitationProbability = daily.PrecipitationProbability != null &&
                        daily.PrecipitationProbability.Count > i ? daily.PrecipitationProbability[i] : null
                });
            }
            return snapshot;
        }

        private static T? DailyValue<T>(List<T?> values, int index) where T : struct
        {
            return values != null && index < values.Count ? values[index] : null;
        }

        private static string Describe(int? code)
        {
            if (!code.HasValue) return "н/д";
            if (code == 0) return "ясно";
            if (code == 1 || code == 2) return "малооблачно";
            if (code == 3) return "пасмурно";
            if (code == 45 || code == 48) return "туман";
            if (code == 51 || code == 53 || code == 55 || code == 56 || code == 57) return "морось";
            if (code == 61 || code == 63 || code == 65 || code == 66 || code == 67 || code == 80 || code == 81 || code == 82) return "дождь";
            if (code == 71 || code == 73 || code == 75 || code == 77 || code == 85 || code == 86) return "снег";
            if (code >= 95) return "гроза";
            return "переменная погода";
        }
    }

    // Forecast-only heuristics, not official weather warnings. Compare like
    // extrema only on adjacent local dates; never substitute missing data.
    internal static class WeatherHighlights
    {
        private static bool Finite(double? value)
        { return value.HasValue && !Double.IsNaN(value.Value) && !Double.IsInfinity(value.Value); }

        private static bool Probability(int? value)
        { return value.HasValue && value.Value >= 0 && value.Value <= 100; }

        private static string Number(double value)
        { return value.ToString("0.#", CultureInfo.CurrentCulture); }

        internal static List<string> Describe(WeatherDay day, WeatherDay previous)
        {
            List<string> result = new List<string>();
            if (day == null) return result;
            bool adjacent = previous != null && (day.Date.Date - previous.Date.Date).TotalDays == 1;
            if (adjacent)
            {
                double? low = Finite(day.Min) && Finite(previous.Min) ? day.Min.Value - previous.Min.Value : (double?)null;
                double? high = Finite(day.Max) && Finite(previous.Max) ? day.Max.Value - previous.Max.Value : (double?)null;
                // Distinguish warming/cooling in the minimum and maximum, including
                // a day on which the two extrema move in opposite directions.
                double cooling = Math.Max(low.HasValue ? -low.Value : 0, high.HasValue ? -high.Value : 0);
                double warming = Math.Max(low ?? 0, high ?? 0);
                if (cooling >= 7) result.Add(UiLanguage.T("Похолодание до −", "Cooling up to −") + Number(cooling) + " °C");
                if (warming >= 7) result.Add(UiLanguage.T("Потепление до +", "Warming up to +") + Number(warming) + " °C");
            }
            if (Finite(day.ApparentMin) && day.ApparentMin.Value <= -30)
                result.Add(UiLanguage.T("Ощущается до ", "Feels as low as ") + Number(day.ApparentMin.Value) + " °C");
            if (Finite(day.ApparentMax) && day.ApparentMax.Value >= 30)
                result.Add(UiLanguage.T("Ощущается до +", "Feels as high as +") + Number(day.ApparentMax.Value) + " °C");
            if (Probability(day.PrecipitationProbability))
            {
                int probability = day.PrecipitationProbability.Value;
                if (probability >= 70) result.Add(UiLanguage.T("Вероятность осадков ", "Precipitation chance ") + probability + "%");
                if (adjacent && Probability(previous.PrecipitationProbability))
                {
                    int delta = probability - previous.PrecipitationProbability.Value;
                    if (Math.Abs(delta) >= 40)
                        result.Add(UiLanguage.T("Шанс осадков ", "Precipitation chance ") + (delta > 0 ? "+" : "−") +
                            Math.Abs(delta) + UiLanguage.T(" п.п.", " pp"));
                }
                // Chance of precipitation is not amount, surface temperature,
                // or evidence of ice. Only identify a possible risk.
                if (probability >= 70 && Finite(day.Min) && Finite(day.Max) &&
                    day.Min.Value < 0 && day.Max.Value > 0)
                    result.Add(UiLanguage.T("Возможна гололедица", "Possible icy conditions"));
            }
            if (Finite(day.WindGustMax) && day.WindGustMax.Value >= 15)
                result.Add(UiLanguage.T("Порывы до ", "Gusts up to ") + Number(day.WindGustMax.Value) + UiLanguage.T(" м/с", " m/s"));
            return result;
        }
    }

    // Lightweight, modeless 7-day forecast. It only displays cached data fetched by MainWindow.
    public sealed class WeatherForecastWindow : Window
    {
        private readonly StackPanel _details;
        private readonly TextBlock _location;
        private readonly TextBlock _source;
        private readonly TextBlock _credits;
        private static readonly Brush ForegroundBrush = FluentUi.Foreground;
        private static readonly Brush Muted = FluentUi.Secondary;
        private static readonly Brush Surface = FluentUi.Surface;
        private static readonly Brush Stripe = FluentUi.SurfaceRaised;

        private static TextBlock Label(string text, double size, Brush brush)
        {
            return new TextBlock { Text = text, FontSize = size, Foreground = brush,
                VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        }

        private static void AddCreditLink(TextBlock target, string label, string url)
        {
            Hyperlink link = new Hyperlink(new Run(label));
            link.Foreground = FluentUi.Accent;
            link.NavigateUri = new Uri(url);
            link.Click += delegate
            {
                try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
                catch (Exception ex) { ConfigStore.Log(ex); }
            };
            target.Inlines.Add(link);
        }

        public WeatherForecastWindow(Action refresh, Action changeCity)
        {
            Title = UiLanguage.T("AppShelf — погода на неделю", "AppShelf — Weekly weather");
            Width = 760;
            Height = 690;
            // Leave room for all five forecast columns and the vertical scrollbar.
            MinWidth = 700;
            MinHeight = 460;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            FluentUi.PrepareWindow(this);

            DockPanel layout = new DockPanel();
            Content = layout;
            StackPanel header = new StackPanel { Margin = new Thickness(22, 18, 22, 13) };
            Border headerCard = new Border { Background = FluentUi.HeaderGradient(),
                BorderBrush = FluentUi.BorderColor, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12), Padding = new Thickness(16) };
            headerCard.Child = header;
            DockPanel.SetDock(headerCard, Dock.Top);
            layout.Children.Add(headerCard);
            TextBlock title = Label(UiLanguage.T("Прогноз на 7 дней", "7-day forecast"), 23, ForegroundBrush);
            title.FontWeight = FontWeights.Bold;
            header.Children.Add(title);
            _location = Label("", 12, Muted);
            _location.Margin = new Thickness(0, 4, 0, 0);
            header.Children.Add(_location);

            StackPanel bottom = new StackPanel { Margin = new Thickness(22, 8, 20, 18) };
            DockPanel.SetDock(bottom, Dock.Bottom);
            layout.Children.Add(bottom);
            _source = Label(UiLanguage.T("Источник погоды", "Weather source"), 11, Muted);
            bottom.Children.Add(_source);
            _credits = Label("", 11, Muted);
            _credits.Margin = new Thickness(0, 5, 0, 0);
            bottom.Children.Add(_credits);
            WrapPanel controls = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 9, 0, 0) };
            bottom.Children.Add(controls);
            Button update = new Button { Content = UiLanguage.T("Обновить", "Refresh"), MinHeight = 30,
                Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 9, 0) };
            update.Click += delegate { refresh(); };
            controls.Children.Add(update);
            Button settings = new Button { Content = UiLanguage.T("Изменить город", "Change city"), MinHeight = 30,
                Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 9, 0) };
            settings.Click += delegate { changeCity(); };
            controls.Children.Add(settings);
            Button close = new Button { Content = UiLanguage.T("Закрыть", "Close"), MinHeight = 30,
                Padding = new Thickness(12, 5, 12, 5) };
            close.Click += delegate { Close(); };
            controls.Children.Add(close);

            ScrollViewer scroller = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Padding = new Thickness(16, 2, 16, 8) };
            FluentUi.StyleSettingsScroll(scroller);
            layout.Children.Add(scroller);
            _details = new StackPanel();
            scroller.Content = _details;
        }

        private static void AddCell(Grid row, int index, string value, Brush brush, bool bold)
        {
            TextBlock cell = Label(value, 12, brush);
            cell.Margin = new Thickness(5, 2, 5, 2);
            if (bold) cell.FontWeight = FontWeights.SemiBold;
            Grid.SetColumn(cell, index);
            row.Children.Add(cell);
        }

        public void UpdateForecast(WeatherSnapshot snapshot, string city, string error, bool pending, bool saved = false, bool highlights = true)
        {
            _details.Children.Clear();
            _credits.Inlines.Clear();
            _credits.Visibility = snapshot == null ? Visibility.Collapsed : Visibility.Visible;
            if (snapshot != null)
            {
                bool met = String.Equals(snapshot.Source, "MET Norway", StringComparison.OrdinalIgnoreCase);
                bool openMeteo = String.Equals(snapshot.Source, "Open-Meteo", StringComparison.OrdinalIgnoreCase);
                if (met || openMeteo)
                {
                    _credits.Inlines.Add(new Run(UiLanguage.T("Погодные данные: ", "Weather data: ")));
                    AddCreditLink(_credits, snapshot.Source,
                        met ? "https://api.met.no/" : "https://open-meteo.com/");
                    _credits.Inlines.Add(new Run(" · "));
                    AddCreditLink(_credits, "CC BY 4.0", "https://creativecommons.org/licenses/by/4.0/");
                    if (met)
                    {
                        _credits.Inlines.Add(new Run(" / "));
                        AddCreditLink(_credits, "NLOD 2.0", "https://api.met.no/doc/License");
                    }
                    _credits.Inlines.Add(new Run(UiLanguage.T(". AppShelf форматирует и агрегирует прогноз.", ". AppShelf formats and aggregates the forecast.")));
                }
            }
            _source.Text = snapshot == null ? UiLanguage.T("Источник: выбранный в настройках", "Source: selected in settings") :
                UiLanguage.T("Источник: ", "Source: ") + (snapshot.Source ?? UiLanguage.T("неизвестен", "unknown")) +
                UiLanguage.T(" · вероятность осадков отображается, только если доступна в ответе", " · precipitation probability is shown only if available") +
                (String.IsNullOrEmpty(snapshot.DailyRangeNote) ? "" : "\n" + WeatherSnapshot.DisplayRangeNote(snapshot.DailyRangeNote)) +
                (saved ? UiLanguage.T("\nСохранённые данные", "\nCached data") + (String.IsNullOrEmpty(error) ? "" : UiLanguage.T(" · ошибка обновления: ", " · refresh error: ") + error) : "");
            _location.Text = snapshot != null ? snapshot.City + (saved ? UiLanguage.T(" · сохранено ", " · saved ") : UiLanguage.T(" · обновлено ", " · updated ")) +
                snapshot.UpdatedAt.ToString(saved ? "dd.MM HH:mm" : "HH:mm") : city;
            if (snapshot == null)
            {
                TextBlock info = Label(pending ? UiLanguage.T("Получаем прогноз…", "Loading forecast…") :
                    (String.IsNullOrWhiteSpace(error) ? UiLanguage.T("Прогноз ещё не загружен.", "Forecast not loaded yet.") : UiLanguage.T("Ошибка: ", "Error: ") + error),
                    14, ForegroundBrush);
                info.Margin = new Thickness(8, 18, 8, 12);
                _details.Children.Add(info);
                return;
            }

            TextBlock current = Label((saved ? UiLanguage.T("На момент обновления: ", "At last update: ") : UiLanguage.T("Сейчас: ", "Now: ")) + WeatherSnapshot.TemperatureText(snapshot.Temperature) +
                UiLanguage.T(" · ощущается как ", " · feels like ") + WeatherSnapshot.TemperatureText(snapshot.ApparentTemperature) +
                " · " + WeatherSnapshot.DisplayCondition(snapshot.Condition), 14, ForegroundBrush);
            current.FontWeight = FontWeights.SemiBold;
            current.Margin = new Thickness(7, 9, 4, 15);
            _details.Children.Add(current);

            List<List<string>> marks = new List<List<string>>();
            int significant = 0;
            for (int i = 0; i < snapshot.Days.Count; i++)
            {
                List<string> items = highlights ? WeatherHighlights.Describe(snapshot.Days[i], i > 0 ? snapshot.Days[i-1] : null) : new List<string>();
                marks.Add(items);
                if (items.Count > 0) significant++;
            }
            if (significant > 0)
            {
                TextBlock summary = Label(UiLanguage.T("Значимые изменения · дней: ", "Notable conditions · days: ") + significant +
                    UiLanguage.T("\nПо прогнозу; не официальные предупреждения.", "\nForecast estimates; not official warnings."), 12, FluentUi.Amber);
                summary.Tag = "WeatherHighlightSummary";
                summary.Margin = new Thickness(7, 0, 4, 12);
                _details.Children.Add(summary);
            }

            for (int i = 0; i < snapshot.Days.Count; i++)
            {
                WeatherDay day = snapshot.Days[i];
                Border area = new Border { Background = i % 2 == 0 ? Surface : Stripe,
                    BorderBrush = FluentUi.BorderColor, BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(11), Margin = new Thickness(0, 0, 0, 8),
                    Padding = new Thickness(11, 13, 7, 13) };
                Grid row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(132) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(115) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                // A partial response can start tomorrow, or refer to a city on another calendar day.
                string dayLabel = day.Date.ToString("ddd, dd.MM", new CultureInfo(UiLanguage.Current));
                AddCell(row, 0, dayLabel, ForegroundBrush, true);
                AddCell(row, 1, WeatherSnapshot.DisplayCondition(day.Condition), ForegroundBrush, false);
                AddCell(row, 2, WeatherSnapshot.TemperatureText(day.Min) + "…" +
                    WeatherSnapshot.TemperatureText(day.Max), ForegroundBrush, true);
                AddCell(row, 3, UiLanguage.T("ощущ. ", "Feels ") + WeatherSnapshot.TemperatureText(day.ApparentMin) +
                    "…" + WeatherSnapshot.TemperatureText(day.ApparentMax), Muted, false);
                AddCell(row, 4, day.PrecipitationProbability.HasValue ?
                    UiLanguage.T("осадки ", "precip. ") + day.PrecipitationProbability.Value + "%" : UiLanguage.T("осадки —", "precip. —"), Muted, false);
                if (marks[i].Count > 0)
                {
                    row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    TextBlock note = Label(String.Join(" · ", marks[i]), 12, FluentUi.Amber);
                    note.Tag = "WeatherHighlight";
                    note.Margin = new Thickness(5, 8, 5, 0);
                    Grid.SetRow(note, 1); Grid.SetColumnSpan(note, 5);
                    row.Children.Add(note);
                    area.BorderBrush = FluentUi.Amber;
                    area.BorderThickness = new Thickness(2, 1, 1, 1);
                }
                area.Child = row;
                _details.Children.Add(area);
            }
        }
    }

    // PACKAGE11_ENGINE_BEGIN
    // Pure countdown state: explicit UTC input keeps time calculations testable
    // and prevents DispatcherTimer delays from accumulating drift.
    public sealed class CountdownTimerEngine
    {
        private DateTime _deadlineUtc;
        private TimeSpan _remaining;
        public int DurationSeconds { get; private set; }
        public bool Running { get; private set; }
        public bool Paused { get; private set; }
        public bool Completed { get; private set; }

        public CountdownTimerEngine(int durationSeconds)
        {
            Reset(durationSeconds);
        }

        public void Reset(int durationSeconds)
        {
            if (durationSeconds < 1 || durationSeconds > 86399)
                throw new ArgumentOutOfRangeException("durationSeconds");
            DurationSeconds = durationSeconds;
            _remaining = TimeSpan.FromSeconds(durationSeconds);
            Running = false;
            Paused = false;
            Completed = false;
        }

        public TimeSpan RemainingAt(DateTime utcNow)
        {
            if (!Running) return _remaining;
            TimeSpan left = _deadlineUtc - utcNow;
            return left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }

        public void Start(DateTime utcNow)
        {
            if (Running) return;
            if (Completed) Reset(DurationSeconds);
            _deadlineUtc = utcNow + _remaining;
            Running = true;
            Paused = false;
        }

        // True exactly once on the transition to completion.
        public bool Advance(DateTime utcNow)
        {
            if (!Running || utcNow < _deadlineUtc) return false;
            _remaining = TimeSpan.Zero;
            Running = false;
            Paused = false;
            Completed = true;
            return true;
        }

        public void Pause(DateTime utcNow)
        {
            if (!Running) return;
            _remaining = RemainingAt(utcNow);
            Running = false;
            Paused = true;
        }
    }
    // PACKAGE11_ENGINE_END

    [DataContract]
    internal sealed class TabataIntervals : IExtensibleDataObject
    {
        internal const int MaxSeconds = 3599;
        internal const int MaxRounds = 64;
        internal const int MaxCycles = 32;
        internal static readonly TabataIntervals Standard = new TabataIntervals(20, 10, 8, 1, 10, 60);

        [DataMember(Name = "work")] internal int Work { get; private set; }
        [DataMember(Name = "rest")] internal int Rest { get; private set; }
        [DataMember(Name = "rounds")] internal int Rounds { get; private set; }
        [DataMember(Name = "cycles")] internal int Cycles { get; private set; }
        [DataMember(Name = "prepare")] internal int Prepare { get; private set; }
        [DataMember(Name = "cycleRest")] internal int CycleRest { get; private set; }

        // Intervals are shared by the draft, a preset and a running workout.
        // Never expose the backing array, including through AppConfig.Copy().
        internal const int MaxRoundNameLength = 60;
        [DataMember(Name = "roundNames", EmitDefaultValue = false)]
        private string[] roundNames;
        public ExtensionDataObject ExtensionData { get; set; }

        internal TabataIntervals(int work, int rest, int rounds, int cycles, int prepare, int cycleRest)
            : this(work, rest, rounds, cycles, prepare, cycleRest, null) { }

        internal TabataIntervals(int work, int rest, int rounds, int cycles, int prepare, int cycleRest, string[] names)
        {
            Work = work;
            Rest = rest;
            Rounds = rounds;
            Cycles = cycles;
            Prepare = prepare;
            CycleRest = cycleRest;
            roundNames = NormalizeNames(names, false);
        }

        internal static bool ValidName(string name)
        {
            if (name == null || name.Length > MaxRoundNameLength) return false;
            for (int i = 0; i < name.Length; i++)
            {
                if (Char.IsControl(name[i])) return false;
                if (Char.IsSurrogate(name[i]))
                {
                    if (!Char.IsSurrogatePair(name, i)) return false;
                    i++;
                }
            }
            return true;
        }

        [OnDeserialized]
        private void RestoreRoundNames(StreamingContext context)
        {
            // Invalid optional labels must not discard the preset or shift later rounds.
            roundNames = NormalizeNames(roundNames, true);
        }

        private string[] NormalizeNames(string[] names, bool loading)
        {
            if (names == null || Rounds < 1 || Rounds > MaxRounds) return null;
            int length = Math.Min(Rounds, names.Length);
            string[] result = new string[length];
            int used = 0;
            bool invalid = names.Length > MaxRounds;
            for (int i = 0; i < length; i++)
            {
                string name = names[i] ?? "";
                if (!ValidName(name)) { name = ""; invalid = true; }
                result[i] = name.Trim();
                if (result[i].Length != 0) used = i + 1;
            }
            if (invalid)
            {
                if (!loading) throw new ArgumentException("Invalid Tabata roundNames.", "names");
                ConfigStore.Log(new InvalidDataException("Invalid Tabata roundNames; invalid entries ignored."));
            }
            if (used == 0) return null;
            Array.Resize(ref result, used);
            return result;
        }

        internal string RoundName(int round)
        {
            return roundNames != null && round >= 1 && round <= Rounds && round <= roundNames.Length
                ? roundNames[round - 1] : "";
        }

        internal bool IsValid
        {
            get
            {
                return Work >= 1 && Work <= MaxSeconds && Rest >= 1 && Rest <= MaxSeconds &&
                    Rounds >= 1 && Rounds <= MaxRounds && Cycles >= 1 && Cycles <= MaxCycles &&
                    Prepare >= 0 && Prepare <= MaxSeconds && CycleRest >= 1 && CycleRest <= MaxSeconds;
            }
        }
    }

    [DataContract]
    internal sealed class TabataPreset : IExtensibleDataObject
    {
        public ExtensionDataObject ExtensionData { get; set; }
        internal const string StandardKey = "@standard";
        internal const int MaxNameLength = 60;
        [DataMember(Name = "name")] internal string Name { get; private set; }
        [DataMember(Name = "intervals")] internal TabataIntervals Intervals { get; private set; }

        internal TabataPreset(string name, TabataIntervals intervals)
        {
            Name = name;
            Intervals = intervals;
        }

        internal static bool IsUserName(string name)
        {
            if (String.IsNullOrWhiteSpace(name) || name.Length > MaxNameLength || name != name.Trim() ||
                String.Equals(name, StandardKey, StringComparison.OrdinalIgnoreCase) ||
                String.Equals(name, "Табата", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(name, "Tabata", StringComparison.OrdinalIgnoreCase)) return false;
            foreach (char character in name)
                if (Char.IsControl(character)) return false;
            return true;
        }
    }

    internal enum TabataStage { Ready, Prepare, Work, Rest, CycleRest, Complete }
    internal enum TabataCue { None, Work, Rest, NewCycle, Complete }

    internal sealed class TabataTimerEngine
    {
        private DateTime _deadline;
        private DateTime _lastSample;
        private TimeSpan _remaining;
        internal TabataIntervals Intervals { get; private set; }
        internal TabataStage Stage { get; private set; }
        internal int Round { get; private set; }
        internal int Cycle { get; private set; }
        internal bool Running { get; private set; }
        internal bool Paused { get; private set; }
        internal bool DelayedSample { get; private set; }
        internal bool Active { get { return Running || Paused; } }
        internal string ExerciseName
        {
            get
            {
                if (Stage == TabataStage.Work) return Intervals.RoundName(Round);
                if (Stage == TabataStage.Rest) return Intervals.RoundName(Round + 1);
                if (Stage == TabataStage.CycleRest) return Intervals.RoundName(1);
                return "";
            }
        }

        internal int FinishedRounds
        {
            get
            {
                return Stage == TabataStage.Rest || Stage == TabataStage.CycleRest || Stage == TabataStage.Complete
                    ? Round : Round - 1;
            }
        }

        internal TabataTimerEngine() { Reset(TabataIntervals.Standard); }

        internal void Reset(TabataIntervals settings)
        {
            if (settings == null || !settings.IsValid) throw new ArgumentOutOfRangeException("settings");
            Intervals = settings;
            Stage = TabataStage.Ready;
            Round = Cycle = 1;
            Running = Paused = false;
            DelayedSample = false;
            _remaining = TimeSpan.FromSeconds(settings.Prepare > 0 ? settings.Prepare : settings.Work);
        }

        internal TabataCue Start(TabataIntervals settings, DateTime now)
        {
            if (Active) return TabataCue.None;
            Reset(settings);
            Stage = settings.Prepare > 0 ? TabataStage.Prepare : TabataStage.Work;
            ResumeAt(now);
            return Stage == TabataStage.Work ? TabataCue.Work : TabataCue.None;
        }

        internal TimeSpan RemainingAt(DateTime now)
        {
            return Running ? TimeSpan.FromTicks(Math.Max(0, (_deadline - now).Ticks)) : _remaining;
        }

        internal TabataCue Pause(DateTime now)
        {
            TabataCue cue = Advance(now);
            if (Running)
            {
                _remaining = RemainingAt(now);
                Running = false;
                Paused = true;
            }
            return cue == TabataCue.Complete ? cue : TabataCue.None;
        }

        internal void Resume(DateTime now)
        {
            if (Paused) ResumeAt(now);
        }

        private void ResumeAt(DateTime now)
        {
            _deadline = now + _remaining;
            _lastSample = now;
            Running = true;
            Paused = false;
        }

        // Clock continues during Windows sleep. Catch up silently after a
        // sampling gap, but return completion once even if its deadline passed asleep.
        internal TabataCue Advance(DateTime now)
        {
            if (!Running) return TabataCue.None;
            DelayedSample = now - _lastSample > TimeSpan.FromSeconds(1);
            _lastSample = now;
            TabataCue cue = TabataCue.None;
            while (Running && now >= _deadline)
                cue = NextStage();
            return DelayedSample && cue != TabataCue.Complete ? TabataCue.None : cue;
        }

        private TabataCue NextStage()
        {
            switch (Stage)
            {
                case TabataStage.Prepare:
                    return BeginWork(TabataCue.Work);
                case TabataStage.Rest:
                    Round++;
                    return BeginWork(TabataCue.Work);
                case TabataStage.CycleRest:
                    Cycle++;
                    Round = 1;
                    return BeginWork(TabataCue.NewCycle);
            }
            if (Round < Intervals.Rounds)
            {
                Stage = TabataStage.Rest;
                _deadline = _deadline.AddSeconds(Intervals.Rest);
                return TabataCue.Rest;
            }
            if (Cycle < Intervals.Cycles)
            {
                Stage = TabataStage.CycleRest;
                _deadline = _deadline.AddSeconds(Intervals.CycleRest);
                return TabataCue.Rest;
            }
            Stage = TabataStage.Complete;
            Running = false;
            _remaining = TimeSpan.Zero;
            return TabataCue.Complete;
        }

        private TabataCue BeginWork(TabataCue cue)
        {
            Stage = TabataStage.Work;
            _deadline = _deadline.AddSeconds(Intervals.Work);
            return cue;
        }
    }

    internal static class TimerTabOrder
    {
        private static readonly string[] Default = { "countdown", "pomodoro", "tabata" };

        internal static List<string> Normalize(IEnumerable<string> order)
        {
            List<string> result = new List<string>();
            if (order != null)
                foreach (string key in order)
                    if (Array.IndexOf(Default, key) >= 0 && !result.Contains(key)) result.Add(key);
            foreach (string key in Default)
                if (!result.Contains(key)) result.Add(key);
            return result;
        }
    }

    internal sealed class TimerTabDrag
    {
        private readonly TabControl _tabs;
        private readonly Action<TabItem, TabItem, bool> _move;
        private readonly InsertionMarker _marker;
        private AdornerLayer _layer;
        private Point _origin;
        private TabItem _source, _target;
        private bool _dragging, _before;

        internal TimerTabDrag(TabControl tabs, Window owner, Action<TabItem, TabItem, bool> move)
        {
            _tabs = tabs;
            _move = move;
            _marker = new InsertionMarker(tabs);
            tabs.PreviewMouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e)
            {
                if (!Begin(e.GetPosition(tabs))) return;
                if (tabs.CaptureMouse()) e.Handled = true;
                else Cancel();
            };
            tabs.PreviewMouseMove += delegate(object sender, MouseEventArgs e)
            {
                if (_source != null && e.LeftButton == MouseButtonState.Pressed) Update(e.GetPosition(tabs));
            };
            tabs.PreviewMouseLeftButtonUp += delegate(object sender, MouseButtonEventArgs e)
            {
                if (_source == null) return;
                e.Handled = true;
                End(e.GetPosition(tabs));
            };
            tabs.LostMouseCapture += delegate { if (!tabs.IsMouseCaptured) Cancel(); };
            owner.Deactivated += delegate { Cancel(); };
            owner.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key != Key.Escape || _source == null) return;
                Cancel();
                e.Handled = true;
            };
        }

        private Rect HeaderBounds(TabItem tab)
        {
            if (!tab.IsVisible || tab.ActualWidth <= 0 || tab.ActualHeight <= 0) return Rect.Empty;
            return new Rect(tab.TranslatePoint(new Point(), _tabs), tab.RenderSize);
        }

        internal bool Begin(Point point)
        {
            foreach (TabItem tab in _tabs.Items)
            {
                if (!HeaderBounds(tab).Contains(point)) continue;
                _source = tab;
                _origin = point;
                return true;
            }
            return false;
        }

        internal void Update(Point point)
        {
            if (_source == null) return;
            if (!_dragging && Math.Abs(point.X - _origin.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(point.Y - _origin.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            _dragging = true;
            _target = null;
            Rect sourceBounds = HeaderBounds(_source);
            if (point.Y >= sourceBounds.Top && point.Y < sourceBounds.Bottom && point.X >= 0 && point.X < _tabs.ActualWidth)
            {
                foreach (TabItem tab in _tabs.Items)
                {
                    Rect bounds = HeaderBounds(tab);
                    if (bounds.IsEmpty) continue;
                    _target = tab;
                    _before = point.X < bounds.Left + bounds.Width / 2;
                    if (_before || point.X <= bounds.Right) break;
                }
            }
            if (_target == null) { ClearMarker(); return; }
            Rect targetBounds = HeaderBounds(_target);
            _marker.ShowAt(_before ? targetBounds.Left : targetBounds.Right, targetBounds.Top, targetBounds.Bottom);
            if (_layer == null)
            {
                _layer = AdornerLayer.GetAdornerLayer(_tabs);
                if (_layer != null) _layer.Add(_marker);
            }
        }

        internal void End(Point point)
        {
            if (_source == null) return;
            Update(point);
            TabItem source = _source, target = _target;
            bool before = _before, dragging = _dragging;
            Cancel();
            if (dragging)
            {
                if (target != null && source != target) _move(source, target, before);
            }
            else if (HeaderBounds(source).Contains(point))
            {
                _tabs.SelectedItem = source;
                source.Focus();
            }
        }

        internal void Cancel()
        {
            _source = _target = null;
            _dragging = false;
            ClearMarker();
            if (_tabs.IsMouseCaptured) _tabs.ReleaseMouseCapture();
        }

        private void ClearMarker()
        {
            if (_layer == null) return;
            _layer.Remove(_marker);
            _layer = null;
        }

        private sealed class InsertionMarker : Adorner
        {
            private Point _top, _bottom;

            internal InsertionMarker(UIElement element) : base(element) { IsHitTestVisible = false; }

            internal void ShowAt(double x, double top, double bottom)
            {
                _top = new Point(Math.Max(2, x), top + 3);
                _bottom = new Point(_top.X, bottom - 3);
                InvalidateVisual();
            }

            protected override void OnRender(DrawingContext context)
            {
                Pen border = new Pen(SystemColors.HighlightTextBrush, 5);
                Pen fill = new Pen(SystemColors.HighlightBrush, 3);
                context.DrawLine(border, _top, _bottom);
                context.DrawLine(fill, _top, _bottom);
            }
        }
    }

    // Adaptive footer capacity. Widths include margins and are measured in WPF DIPs.
    // Keep a contiguous prefix of the user's order; never pack later cards ahead of it.
    internal static class BottomPanelCapacity
    {
        internal static int VisibleCount(double available, IList<double> widths, Func<int, double> overflowWidth)
        {
            if (widths == null) throw new ArgumentNullException("widths");
            if (overflowWidth == null) throw new ArgumentNullException("overflowWidth");
            if (Double.IsNaN(available) || available < 0) available = 0;
            double total = 0;
            for (int i = 0; i < widths.Count; i++)
                total += ValidWidth(widths[i]);
            if (total <= available) return widths.Count;
            // Reserve the actual measured button width for each possible hidden count.
            // A change in digit count can change its size, so a fixed reservation is wrong.
            double prefix = 0;
            int best = 0;
            for (int n = 0; n < widths.Count; n++)
            {
                if (n != 0) prefix += ValidWidth(widths[n - 1]);
                if (prefix + ValidWidth(overflowWidth(widths.Count - n)) <= available)
                    best = n;
            }
            return best;
        }

        private static double ValidWidth(double value)
        {
            if (Double.IsNaN(value) || Double.IsInfinity(value) || value < 0)
                throw new ArgumentOutOfRangeException("value", "A measured width must be finite and nonnegative.");
            return value;
        }
    }

    // Single-row host compatible with the existing plugin workspace's WrapPanel
    // contract. Cards remain in their original collection; overflow never clones
    // a card or starts a plugin. Hidden cards keep their measured width.
    internal sealed class AdaptiveFooterStrip : WrapPanel
    {
        private readonly Button more;
        private readonly Func<int, string> caption;
        private readonly double rowHeight;
        private readonly HashSet<UIElement> hidden = new HashSet<UIElement>();
        private readonly List<UIElement> cards = new List<UIElement>();
        private readonly List<double> widths = new List<double>();
        private readonly List<double> buttonWidths = new List<double>();
        private int visibleCount;
        private readonly List<double> dividerPositions = new List<double>();
        private readonly Pen dividerPen = new Pen(new SolidColorBrush(Color.FromArgb(96, 79, 97, 121)), 1);
        internal int DividerCount { get { return dividerPositions.Count; } }
        internal event Action<IList<UIElement>> OverflowRequested;

        internal AdaptiveFooterStrip(Button overflowButton, Func<int, string> caption, double rowHeight)
        {
            if (overflowButton == null || caption == null) throw new ArgumentNullException("overflowButton");
            if (Double.IsNaN(rowHeight) || Double.IsInfinity(rowHeight) || rowHeight <= 0)
                throw new ArgumentOutOfRangeException("rowHeight");
            more = overflowButton; this.caption = caption; this.rowHeight = rowHeight;
            ClipToBounds = true;
            more.Visibility = Visibility.Hidden;
            Children.Add(more);
            more.Click += delegate
            {
                Action<IList<UIElement>> handler = OverflowRequested;
                if (handler != null && visibleCount < cards.Count)
                    handler(cards.GetRange(visibleCount, cards.Count - visibleCount).AsReadOnly());
            };
        }

        internal void ClearCards()
        {
            for (int i = Children.Count - 1; i >= 0; i--)
                if (Children[i] != more) Children.RemoveAt(i);
        }

        private double ButtonWidth(int hiddenCount) { return buttonWidths[hiddenCount]; }

        private void UpdateCaption(int count)
        {
            string value = caption(count);
            if (!Object.Equals(more.Content, value)) more.Content = value;
            if (System.Windows.Automation.AutomationProperties.GetName(more) != value)
                System.Windows.Automation.AutomationProperties.SetName(more, value);
        }

        protected override Size MeasureOverride(Size available)
        {
            cards.Clear(); widths.Clear(); buttonWidths.Clear(); buttonWidths.Add(0);
            double total = 0;
            foreach (UIElement child in InternalChildren)
            {
                if (child == more || child.Visibility == Visibility.Collapsed) continue;
                child.Measure(new Size(Double.PositiveInfinity, rowHeight));
                cards.Add(child); widths.Add(child.DesiredSize.Width); total += child.DesiredSize.Width;
            }
            // Measure the real button including style, margin and localized label.
            // Cache all possible counts so arrange can use the actual final width.
            for (int count = 1; count <= cards.Count; count++)
            {
                UpdateCaption(count);
                more.Measure(new Size(Double.PositiveInfinity, rowHeight));
                buttonWidths.Add(more.DesiredSize.Width);
            }
            visibleCount = BottomPanelCapacity.VisibleCount(available.Width, widths, ButtonWidth);
            int remaining = cards.Count - visibleCount;
            double needed = remaining == 0 ? total : ButtonWidth(remaining);
            if (remaining != 0)
                for (int i = 0; i < visibleCount; i++) needed += widths[i];
            UpdateCaption(remaining);
            more.Measure(new Size(Double.PositiveInfinity, rowHeight));
            return new Size(Math.Min(available.Width, needed),
                cards.Count == 0 ? 0 : Math.Min(rowHeight, available.Height));
        }

        protected override Size ArrangeOverride(Size final)
        {
            visibleCount = BottomPanelCapacity.VisibleCount(final.Width, widths, ButtonWidth);
            double x = 0;
            List<double> separators = new List<double>();
            for (int i = 0; i < cards.Count; i++)
            {
                UIElement child = cards[i];
                if (i < visibleCount)
                {
                    if (hidden.Remove(child)) child.Visibility = Visibility.Visible;
                    child.Arrange(new Rect(x, 0, widths[i], final.Height));
                    x += widths[i];
                    if (i + 1 < visibleCount)
                    {
                        FrameworkElement item = child as FrameworkElement;
                        double rightGap = item == null ? 0 : item.Margin.Right;
                        if (rightGap >= 2) separators.Add(x - rightGap / 2);
                    }
                }
                else
                {
                    if (child.Visibility == Visibility.Visible)
                    { hidden.Add(child); child.Visibility = Visibility.Hidden; }
                    child.Arrange(new Rect(0, 0, 0, 0));
                }
            }
            int remaining = cards.Count - visibleCount;
            UpdateCaption(remaining);
            Visibility visibility = remaining == 0 ? Visibility.Hidden : Visibility.Visible;
            if (more.Visibility != visibility) more.Visibility = visibility;
            more.Arrange(remaining == 0 ? new Rect(0, 0, 0, 0) :
                new Rect(x, 0, Math.Max(0, Math.Min(final.Width - x, ButtonWidth(remaining))), final.Height));
            bool dividersChanged = dividerPositions.Count != separators.Count;
            for (int i = 0; !dividersChanged && i < separators.Count; i++)
                dividersChanged = Math.Abs(dividerPositions[i] - separators[i]) > .01;
            if (dividersChanged)
            {
                dividerPositions.Clear();
                dividerPositions.AddRange(separators);
                InvalidateVisual();
            }
            return final;
        }

        protected override void OnRender(DrawingContext drawing)
        {
            base.OnRender(drawing);
            double center = RenderSize.Height / 2;
            double half = Math.Min(8, center);
            if (half <= 0) return;
            foreach (double x in dividerPositions)
                drawing.DrawLine(dividerPen, new Point(x, center - half), new Point(x, center + half));
        }

        protected override void OnVisualChildrenChanged(DependencyObject visualAdded, DependencyObject visualRemoved)
        {
            // A plugin host moved to another surface must not keep overflow hiding.
            UIElement removed = visualRemoved as UIElement;
            if (removed != null && hidden.Remove(removed)) removed.Visibility = Visibility.Visible;
            base.OnVisualChildrenChanged(visualAdded, visualRemoved);
        }
    }

    public sealed partial class MainWindow : Window
    {
        // Ordinary dialogs in all MainWindow partials use the dark WPF dialog.
        // Keeping this call shape preserves existing test-source interceptors.
        // Program.Main and global startup/rendering failures remain native.
        private static class MessageBox
        {
            internal static MessageBoxResult Show(Window owner, string message, string title,
                MessageBoxButton buttons, MessageBoxImage image)
            {
                return AppDialog.Show(owner, message, title, buttons, image);
            }
        }

        private static readonly Brush BackgroundBrush = FluentUi.Background;
        private static readonly Brush HeaderBrush = FluentUi.Surface;
        private static readonly Brush TopPanelBrush = FluentUi.HeaderGradient();
        private static readonly Brush TileBrush = FluentUi.SurfaceRaised;
        private static readonly Brush HoverBrush = FluentUi.SurfaceHover;
        private static readonly Brush StrokeBrush = FluentUi.BorderColor;
        private static readonly Brush WhiteBrush = FluentUi.Foreground;
        private static readonly Brush MutedBrush = FluentUi.Secondary;
        private static readonly Brush AccentBrush = FluentUi.Accent;
        internal static readonly Thickness BottomIndicatorMargin = new Thickness(0, 0, 8, 0);
        private const double BottomIndicatorHeight = 32;

        private AppConfig _config;
        private bool _canSave;
        private DispatcherTimer _windowPlacementSaveTimer;
        private bool _windowPlacementTrackingReady;
        private string _canvasMonitorKey;
        private bool _canvasMonitorRefreshQueued;
        private bool _lastNonMinimizedWasMaximized;
        private Grid _tileHost;
        private ScrollViewer _tilesScroller;
        private readonly List<GroupLayoutCard> _groupLayoutCards = new List<GroupLayoutCard>();
        private Grid _freeLayoutGrid;
        private FreeCanvasBoard _canvasBoard;
        private readonly Dictionary<string, StackPanel> _freeZoneHosts =
            new Dictionary<string, StackPanel>(StringComparer.Ordinal);
        private readonly List<Border> _freeZoneCells = new List<Border>();
        private readonly List<TextBlock> _freeZoneHints = new List<TextBlock>();
        private bool _updatingGroupWidths;
        private Grid _mainContentGrid;
        private DockPanel _mainBackgroundHost;
        private Drawing.Size _wallpaperScreenPixels;
        private Border _headerBorder;
        private Border _headerLeftPlate, _headerRightPlate;
        private Border _footerBorder;
        private TextBlock _empty;
        private TextBlock _status;
        private ToolTip _statusPopup;
        private bool _statusMessagePersistent;
        private DispatcherTimer _statusMessageTimer;
        private string _defaultStatusText = "";
        private bool _statusMessageVisible;
        private TextBlock _weather;
        private TextBlock _pomodoro;
        private TextBlock _rdpStatus;
        private Run _rdpStatusValue;
        private Border _monitorBorder;
        private StackPanel _bottomPanelLayout;
        private AdaptiveFooterStrip _bottomCompactItems;
        private DockPanel _bottomIndicatorRow;
        private Border _weatherChip;
        private Border _pomodoroChip;
        private Border _countdownChip;
        private TextBlock _countdownText;
        private TextBlock _timersText;
        private readonly TabataTimerEngine _tabataEngine = new TabataTimerEngine();
        private DispatcherTimer _tabataTimer;
        private TabItem _tabataTab;
        private ObservableCollection<TabItem> _orderedTimerTabs;
        private TimerTabDrag _timerTabDrag;
        private IntervalTimerFace _tabataFace, _pomodoroFace;
        private TextBlock _tabataStage, _tabataClock;
        private ProgressBar _tabataProgress;
        private Button _tabataToggle;
        private int _tabataSoundGeneration;
        private Forms.NotifyIcon _tabataBalloonIcon;
        private DispatcherTimer _tabataBalloonExpiry;
        private Border _rdpChip;
        private DispatcherTimer _pomodoroTimer;
        private DispatcherTimer _countdownTimer;
        private CountdownTimerEngine _countdownEngine;
        private Window _timersWindow;
        private TabControl _timerTabs;
        private TabItem _countdownTab;
        private TabItem _pomodoroTab;
        private TextBlock _countdownClock;
        private TextBlock _countdownStage;
        private Button _countdownToggle;
        private TextBox _countdownHours;
        private TextBox _countdownMinutes;
        private TextBox _countdownSeconds;
        private FrameworkElement _countdownDurationPicker;
        private WrapPanel _countdownPresets;
        private DispatcherTimer _rdpTimer;
        private readonly RdpKeepAwake.Gate _antiIdleGate =
            new RdpKeepAwake.Gate(unchecked((uint)Environment.TickCount));
        private bool _pomodoroRunning;
        private bool _pomodoroPaused;
        private int _pomodoroPhase; // 0 = work, 1 = short break, 2 = long break
        private int _completedPomodoros;
        private TimeSpan _pomodoroRemaining;
        // The current phase keeps its original scale if a new preset is saved mid-session.
        private TimeSpan _pomodoroPhaseTotal;
        private int _pomodoroBreakInterval = 1;
        private DateTime _pomodoroDeadlineUtc;
        private TextBlock _pomodoroClock;
        private TextBlock _pomodoroStage;
        private Button _pomodoroToggle;
        private MenuItem _groupMenuItem;
        private MenuItem _newGroupMenuItem;
        private MenuItem _collectionsMenuItem;
        private MenuItem _workoutMenuItem;
        private MenuItem _shoppingMenuItem;
        partial void ShowShoppingLists();
        partial void CloseShoppingLists();
        partial void UpdateShoppingSync(bool enabled);

        // Keep the optional workspace separate from the launcher and reminder lifecycle.
        // Narrow legacy test assemblies compile the launcher without optional workspace sources.
        partial void ShowWorkoutJournal();
        partial void CheckWorkoutDraft(Window owner, ref bool cancel);
        partial void CloseDisabledWorkoutJournal();
        private MenuItem _tileModeCompactMenuItem;
        private MenuItem _tileModeNormalMenuItem;
        private MenuItem _tileModeLabeledMenuItem;
        private MenuItem _pinMenuItem;
        private TextBox _search;
        private Border _panelSearchCard;
        private Button _panelSearchButton;
        private Button _panelAddButton, _panelMoreButton, _panelOverflowButton;
        private Brush _panelButtonBackdrop = TileBrush, _panelPluginBackdrop = HeaderBrush;
        private Brush _panelPluginButtonBackdrop = TileBrush;
        private DispatcherTimer _weatherTimer;
        private bool _weatherPending;
        private WeatherSnapshot _lastWeather;
        private bool _lastWeatherIsCached;
        private DateTime _lastWeatherSavedUtc;
        private DateTime _lastWeatherSuccessUtc;
        private DispatcherTimer _weatherCacheExpiryTimer;
        private string _lastWeatherCity;
        private string _lastWeatherError;
        private string _lastWeatherProvider;
        private Func<string, string, Task<WeatherSnapshot>> _weatherForecastFetcher = null;
        private readonly HashSet<string> _weatherLoggedReasons = new HashSet<string>(StringComparer.Ordinal);
        private DateTime _weatherLogWindowUtc;
        private string _weatherSettingsCity;
        private string _weatherSettingsProvider;
        private bool _weatherSettingsVisible;
        private long _weatherSettingsRevision;
        // Request timestamps only, not a weather cache. Failed/stale attempts count too.
        private readonly Dictionary<string, DateTime> _metWeatherRequests =
            new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private WeatherForecastWindow _forecastWindow;
        private bool _startupHidePending;
        private bool _explicitExitRequested;
        private bool _notificationNavigationClosed;
        private NativeNotificationSession _nativeNotificationSession;
        private bool _sessionEnding;
        private Forms.NotifyIcon _trayIcon;
        // Session-local until the persistence/temporary-mode UX is agreed.
        private bool _notificationsMuted;
        private int _notificationMuteGeneration;
        private Forms.ToolStripMenuItem _trayMuteMenu;
        private Button _footerMuteButton;
        private Drawing.Icon _trayDrawingIcon;
        private HwndSource _hwndSource;
        private bool _registeredHotkey;
        private const int HotKeyId = 0x4711;
        private const int WmHotkey = 0x0312;
        private readonly Dictionary<string, ImageSource> _iconCache =
            new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _faviconRequested =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Internal drags use a string path, not the AppItem object: OLE drag data must
        // remain serializable, and imported files must never be mistaken for tiles.
        private const string TileDragFormat = "AppShelf.InternalTilePath";
        private const string GroupDragFormat = "AppShelf.InternalGroupName";
        private AppItem _dragCandidate;
        private Point _dragStart;
        private bool _dragInProgress;
        private string _groupDragCandidate;
        private Point _groupDragStart;
        private bool _groupDragInProgress;
        private Border _highlightedDropZone;

        private sealed class GroupLayoutCard
        {
            public readonly Border Card;
            public readonly string Group;
            public readonly int TileCount;
            public readonly int Position;
            public readonly TextBlock Heading;
            public GroupLayoutCard(Border card, string group, int tileCount, int position,
                TextBlock heading)
            {
                Card = card;
                Group = group;
                TileCount = tileCount;
                Position = position;
                Heading = heading;
            }
        }

        private sealed class FreeGroupDropTarget
        {
            public readonly string Zone;
            public readonly Border Surface;
            public FreeGroupDropTarget(string zone, Border surface)
            {
                Zone = zone;
                Surface = surface;
            }
        }

        private sealed class GroupDropTarget
        {
            public readonly string Group;
            public readonly Border Zone;

            public GroupDropTarget(string group, Border zone)
            {
                Group = group;
                Zone = zone;
            }
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr windowHandle, int id, uint modifiers, uint virtualKey);
        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr windowHandle, int id);

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr handle, out NativeRect rectangle);

        private static Brush Solid(string color)
        {
            SolidColorBrush brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            brush.Freeze();
            return brush;
        }

        private static TextBlock Text(string value, double size, Brush color)
        {
            return new TextBlock { Text = value, FontSize = size, Foreground = color,
                VerticalAlignment = VerticalAlignment.Center };
        }

        private static Button ActionButton(string label, bool accent)
        {
            return new Button
            {
                Content = label, MinHeight = 33, Padding = new Thickness(11, 6, 11, 6),
                Margin = new Thickness(0, 0, 9, 6), Background = accent ? AccentBrush : TileBrush,
                Foreground = accent ? BackgroundBrush : WhiteBrush,
                BorderBrush = accent ? AccentBrush : StrokeBrush, BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand
            };
        }

        public MainWindow() : this(false) { }

        public MainWindow(bool startInTray) : this(startInTray, false) { }

        // Embedded/test windows do not schedule external requests. Program
        // explicitly enables the production monitor for its primary instance.
        internal MainWindow(bool startInTray, bool monitorUpdates)
        {
            try
            {
                // Use the same approved AppShelf emblem as the EXE and tray icon.
                Icon = FluentUi.BrandImageSource() ??
                    ShellIcon.Get(Process.GetCurrentProcess().MainModule.FileName);
            }
            catch (Exception ex) { ConfigStore.Log(ex); }
            Width = 850;
            Height = 580;
            MinWidth = 510;
            MinHeight = 390;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            FluentUi.PrepareWindow(this);
            Background = BackgroundBrush;
            FontFamily = new FontFamily("Segoe UI");
            Foreground = WhiteBrush;

            string warning;
            _config = ConfigStore.Load(out warning, out _canSave);
            // Restore before building either notification surface or starting any
            // producer (reminder recovery, timers, plugins, update monitors).
            _notificationsMuted = _config.NotificationsMuted == true;
            _displayPreferences = ShelfDisplayPreferences.Read();
            _startDisplayInTray = startInTray;
            _tabataEngine.Reset(_config.TabataSettings ?? TabataIntervals.Standard);
            UiLanguage.BeginSession(_config.InterfaceLanguage, CultureInfo.CurrentUICulture.Name);
            Title = UiLanguage.T("AppShelf — быстрый запуск", "AppShelf — quick launcher");
            ApplyMainTopmost();
            RestoreWindowPlacement();
            _pomodoroRemaining = TimeSpan.FromMinutes(_config.PomodoroWorkMinutes);
            _countdownEngine = new CountdownTimerEngine(
                _config.CountdownDurationSeconds >= 1 && _config.CountdownDurationSeconds <= 86399
                    ? _config.CountdownDurationSeconds : 300);
            if (_canSave)
            {
                List<string> createdShortcuts = new List<string>();
                try
                {
                    AppConfig migrated = _config.Copy();
                    int changed = ConfigStore.MigrateShortcuts(migrated, createdShortcuts);
                    if (changed != 0)
                    {
                        ConfigStore.Save(migrated);
                        migrated.ApplySavedItemCopies();
                        _config = migrated;
                    }
                }
                catch (Exception ex)
                {
                    ConfigStore.Log(ex);
                    warning = (warning ?? "") + UiLanguage.T("\nНе удалось перенести часть старых ярлыков: ", "\nCould not migrate some legacy shortcuts: ") + ex.Message;
                }
                finally { DeleteUnusedShortcutCopies(createdShortcuts); }
            }
            InitializeReminders();
            BuildLayout();
            CreateTray();
            RenderTiles();
            // Persist position/size after the user stops moving or resizing the main window.
            _windowPlacementSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
            _windowPlacementSaveTimer.Tick += delegate
            {
                _windowPlacementSaveTimer.Stop();
                SaveWindowPlacement();
            };
            LocationChanged += OnWindowGeometryChanged;
            SizeChanged += OnWindowGeometryChanged;
            // Wait for the first Loaded event so fast HTTP failures are always visible.
            Loaded += delegate
            {
                if (_config.GroupingEnabled && NormalizeGroupLayoutMode(_config.GroupLayoutMode) != "canvas")
                    RenderTiles();
                _windowPlacementTrackingReady = true;
                RefreshCanvasMonitor();
                RestoreDisplayAtStartup();
                StartBackgroundRotation();
                if (_weatherTimer == null) StartMonitors();
                if (_config.MusicEnabled) ApplyMusicModule();
                StartAutomaticBackupMonitor();
                StartPluginRuntime();
                if (monitorUpdates) StartAutomaticUpdateMonitor();
            };
            SourceInitialized += OnWindowSourceInitialized;
            StateChanged += OnWindowStateChanged;
            Closing += OnWindowClosing;
            Closed += delegate { CloseFloatingShelves(); };
            Closed += OnClosed;
            Closed += delegate { UpdateShoppingSync(false); };
            if (monitorUpdates) UpdateShoppingSync(_config.ShowShoppingLists);
            if (Application.Current != null)
                Application.Current.SessionEnding += OnApplicationSessionEnding;
            if (startInTray || _displayPreferences.Mode != ShelfDisplayPreferences.MainMode ||
                (HasDisplayTray && _displayPreferences.Hidden))
            {
                // Avoid briefly showing the main HWND or taskbar button when
                // restoring a floating or tray session, including Windows logon.
                // Wait for Loaded before hiding so background monitors still initialize.
                _startupHidePending = true;
                ShowActivated = false;
                ShowInTaskbar = false;
                WindowState = WindowState.Minimized;
            }
            if (!String.IsNullOrWhiteSpace(warning))
            {
                string message = warning;
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    MessageBox.Show(this, message, UiLanguage.T("AppShelf — настройки", "AppShelf — Settings"), MessageBoxButton.OK, MessageBoxImage.Warning);
                }));
            }
        }

        // Short activity messages return to the current app count and shortcuts
        // after five seconds. Important persistent warnings stay until another action.
        private void ShowStatusMessage(string message, bool persistent = false)
        {
            if (_status == null) return;
            if (_statusMessageTimer != null) _statusMessageTimer.Stop();
            _statusMessageVisible = true;
            _statusMessagePersistent = persistent;
            _status.Text = message;
            if (_statusPopup != null && IsVisible && WindowState != WindowState.Minimized)
                _statusPopup.IsOpen = true;
            if (_statusMessageTimer != null) _statusMessageTimer.Start();
        }

        private void ShowDefaultStatus(int visibleCount)
        {
            _defaultStatusText = visibleCount + UiLanguage.T(" из ", " of ") + _config.Items.Count +
                UiLanguage.T(" приложений   ·   Ctrl+O — добавить   ·   Ctrl+F — поиск   ·   ", " apps   ·   Ctrl+O — add   ·   Ctrl+F — search   ·   ") +
                UiLanguage.T("Перетащи плитку для перемещения   ·   Правая кнопка — действия", "Drag a tile to move it   ·   Right-click for actions");
            if (!_statusMessageVisible && _status != null)
                _status.Text = _defaultStatusText;
        }

        // Keep the original bottomPanelOpacity setting for existing profiles.
        internal static int NormalizeBottomPanelOpacity(int? opacity)
        {
            return opacity.HasValue && opacity.Value >= 0 && opacity.Value <= 100
                ? opacity.Value : 100;
        }

        // Change only the brushes so controls, text and icons retain full contrast.
        internal static Brush PanelBackdrop(Brush source, double opacity)
        {
            if (opacity == 100) return source;
            Brush backdrop = source.Clone();
            backdrop.Opacity = opacity / 100.0;
            backdrop.Freeze();
            return backdrop;
        }

        private void ApplyPanelOpacity(int? value)
        {
            int opacity = NormalizeBottomPanelOpacity(value);
            if (_headerLeftPlate != null && _headerRightPlate != null)
                _headerLeftPlate.Background = _headerRightPlate.Background = PanelBackdrop(TopPanelBrush, opacity);
            if (_footerBorder != null) _footerBorder.Background = PanelBackdrop(HeaderBrush, opacity);

            // Keep a contrast floor over bright or patterned wallpapers. The
            // slider never changes the opacity of text, icons or the input.
            _panelButtonBackdrop = PanelBackdrop(TileBrush, 80 + opacity * 0.20);
            _panelPluginBackdrop = PanelBackdrop(HeaderBrush, 84 + opacity * 0.16);
            _panelPluginButtonBackdrop = PanelBackdrop(TileBrush, 84 + opacity * 0.16);
            if (_panelSearchCard != null)
                _panelSearchCard.Background = PanelBackdrop(TileBrush, 72 + opacity * 0.28);
            if (_panelAddButton != null)
                _panelAddButton.Background = PanelBackdrop(AccentBrush, 84 + opacity * 0.16);
            if (_panelMoreButton != null) _panelMoreButton.Background = _panelButtonBackdrop;
            if (_footerMuteButton != null) _footerMuteButton.Background = _panelButtonBackdrop;
            if (_panelSearchButton != null) _panelSearchButton.Background = _panelButtonBackdrop;
            // Individual plates do not paint over the shared footer background.
            // Keep text legible at low contrast without overriding that background.
            if (_bottomIndicatorRow != null) FluentUi.ApplyMainFooterReadability(_bottomIndicatorRow, opacity < 65);
            if (_pluginWidgets != null)
            {
                _pluginWidgets.ApplyIndicatorBackground(_panelPluginBackdrop, _panelPluginButtonBackdrop);
                _pluginWidgets.ApplyWorkspaceOpacity(opacity);
            }
        }

        private void SetMainWallpaper(Brush brush)
        {
            if (_mainBackgroundHost != null && !ReferenceEquals(_mainBackgroundHost.Background, brush))
                _mainBackgroundHost.Background = brush;
        }

        private void ApplyMainBackground(string preset)
        {
            if (_mainBackgroundHost == null) return;
            SetMainWallpaper(BackgroundForDisplay(preset,
                Math.Max(1, _mainBackgroundHost.ActualWidth),
                Math.Max(1, _mainBackgroundHost.ActualHeight)));
        }

        private Brush BackgroundForDisplay(string preset, double width, double height)
        {
            if (!CustomBackgroundStore.IsCustomPreset(preset))
                return FluentUi.MainWindowBackground(preset, width, height);
            // The wallpaper is part of the initial layout, even before Show().
            // Use the sole monitor immediately. On a multi-monitor desktop keep
            // the initial preview small until the HWND identifies its display.
            if (_wallpaperScreenPixels.IsEmpty)
            {
                Forms.Screen[] screens = Forms.Screen.AllScreens;
                _wallpaperScreenPixels = screens.Length == 1 ? screens[0].Bounds.Size : new Drawing.Size(850, 520);
            }
            return FluentUi.MainWindowBackground(preset, _wallpaperScreenPixels.Width, _wallpaperScreenPixels.Height);
        }

        private void RefreshWallpaperMonitor()
        {
            if (_backgroundClosed || _backgroundSettings || WindowState == WindowState.Minimized) return;
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            Drawing.Rectangle screen, work;
            if (!ShelfDisplayNative.GetBounds(ShelfDisplayNative.MonitorFor(hwnd), out screen, out work))
                screen = Forms.Screen.FromHandle(hwnd).Bounds;
            // Native bounds already include DPI scaling. Keep the bitmap through
            // resize and F11, changing it only when physical resolution changes.
            if (screen.Width <= 0 || screen.Height <= 0 || screen.Size == _wallpaperScreenPixels) return;
            _wallpaperScreenPixels = screen.Size;
            if (_backgroundImage == null && CustomBackgroundStore.IsCustomPreset(_config.MainBackgroundPreset))
                ApplyMainBackground(_config.MainBackgroundPreset);
        }

        // UI 2.0: updated visual composition. Launch, persistence, DnD and monitors are unchanged.
        private void BuildLayout()
        {
            // One wallpaper spans the header, tiles and footer, even during preview.
            DockPanel backgroundArea = new DockPanel
            {
                Background = BackgroundForDisplay(
                    _config.MainBackgroundPreset, 850, 520)
            };
            _mainBackgroundHost = backgroundArea;
            backgroundArea.SizeChanged += delegate(object sender, SizeChangedEventArgs e)
            {
                if (_backgroundImage == null && !_backgroundSettings &&
                    FluentUi.NormalizeMainBackground(_config.MainBackgroundPreset) == "blue-arcs")
                    ApplyMainBackground(_config.MainBackgroundPreset);
            };
            Content = backgroundArea;

            // Keep the existing spacing without drawing an edge across the wallpaper.
            Border header = new Border
            {
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent, BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(14, 9, 14, 8)
            };
            _headerBorder = header;
            header.MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e)
            {
                // The transparent header receives only clicks on unoccupied wallpaper.
                if (e.OriginalSource != header || _fullscreenRestore != null || _fullscreenTransition ||
                    WindowState != WindowState.Normal || e.LeftButton != MouseButtonState.Pressed) return;
                e.Handled = true;
                try { DragMove(); } catch (InvalidOperationException) { }
            };
            DockPanel.SetDock(header, Dock.Top);
            backgroundArea.Children.Add(header);
            Grid commandRow = new Grid();
            commandRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            commandRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            commandRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            commandRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.Child = commandRow;

            // Paint behind the two command groups without changing the grid's
            // measured slots, search reservation or the height of docked groups.
            _headerLeftPlate = new Border { Name = "MainHeaderLeftPlate", IsHitTestVisible = false,
                Height = 45, VerticalAlignment = VerticalAlignment.Top, CornerRadius = new CornerRadius(12),
                Margin = new Thickness(-8, -5, 2, -5) };
            Grid.SetColumnSpan(_headerLeftPlate, 2);
            commandRow.Children.Add(_headerLeftPlate);
            _headerRightPlate = new Border { Name = "MainHeaderRightPlate", IsHitTestVisible = false,
                Height = 45, VerticalAlignment = VerticalAlignment.Top, CornerRadius = new CornerRadius(12),
                Margin = new Thickness(-6, -5, -6, -5) };
            Grid.SetColumn(_headerRightPlate, 3);
            commandRow.Children.Add(_headerRightPlate);

            StackPanel brand = new StackPanel
            {
                Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 0, 13, 0),
                ToolTip = UiLanguage.T("AppShelf · Ctrl+Alt+Space — показать или скрыть окно", "AppShelf · Ctrl+Alt+Space — show or hide window")
            };
            // Real branding asset, not the temporary square-grid text glyph.
            ImageSource brandMark = FluentUi.BrandImageSource() ?? Icon;
            if (brandMark != null)
            {
                brand.Children.Add(new Image
                {
                    Source = brandMark, Width = 32, Height = 32,
                    Stretch = Stretch.Uniform,
                    SnapsToDevicePixels = true,
                    Margin = new Thickness(0, 0, 8, 0)
                });
            }
            TextBlock title = Text("AppShelf", 19, WhiteBrush);
            title.FontWeight = FontWeights.Bold;
            brand.Children.Add(title);
            Grid.SetColumn(brand, 0);
            commandRow.Children.Add(brand);

            Button add = ActionButton(UiLanguage.T("+  Добавить", "+  Add"), true);
            _panelAddButton = add;
            add.Name = "AddItemButton";
            add.MinWidth = 104;
            add.MinHeight = 35;
            add.Margin = new Thickness(0, 0, 9, 0);
            add.Padding = new Thickness(10, 0, 10, 0);
            add.VerticalAlignment = VerticalAlignment.Top;
            add.HorizontalContentAlignment = HorizontalAlignment.Center;
            add.VerticalContentAlignment = VerticalAlignment.Center;
            // Use a geometrically centered plus instead of a font glyph followed by spaces.
            Grid plusIcon = new Grid { Width = 12, Height = 12, Margin = new Thickness(0, 0, 7, 0) };
            plusIcon.Children.Add(new Border
            {
                Width = 10, Height = 1.5, Background = BackgroundBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
            plusIcon.Children.Add(new Border
            {
                Width = 1.5, Height = 10, Background = BackgroundBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
            TextBlock addLabel = Text(UiLanguage.T("Добавить", "Add"), 12.5, BackgroundBrush);
            addLabel.FontWeight = FontWeights.SemiBold;
            StackPanel addContent = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            addContent.Children.Add(plusIcon);
            addContent.Children.Add(addLabel);
            add.Content = addContent;
            add.ToolTip = UiLanguage.T("Добавить приложение, сайт, папку, группу или виджет (Ctrl+O — выбрать файл)", "Add an app, website, folder, group or widget (Ctrl+O — choose a file)");
            ContextMenu addMenu = new ContextMenu();
            addMenu.Name = "MainAddMenu";
            MenuItem addProgram = new MenuItem { Header = UiLanguage.T("Приложение или ярлык…", "Application or shortcut…"), Icon = FluentUi.MenuGlyph("app-window") };
            addProgram.Click += delegate { AddFromDialog(); };
            addMenu.Items.Add(addProgram);
            MenuItem addWebsite = new MenuItem { Header = UiLanguage.T("Сайт по ссылке…", "Website URL…"), Icon = FluentUi.MenuGlyph("globe") };
            addWebsite.Click += delegate { ShowAddSiteDialog(null, ""); };
            addMenu.Items.Add(addWebsite);
            MenuItem addFolder = new MenuItem { Header = UiLanguage.T("Папку…", "Folder…"), Icon = FluentUi.MenuGlyph("folder") };
            addFolder.Click += delegate { AddFolderFromDialog(); };
            addMenu.Items.Add(addFolder);
            addMenu.Items.Add(new Separator());
            _newGroupMenuItem = new MenuItem
            {
                Name = "CreateGroupMenuItem", Header = UiLanguage.T("Создать группу", "Create group"), Icon = FluentUi.MenuGlyph("folder-plus"),
                IsEnabled = _config.GroupingEnabled
            };
            _newGroupMenuItem.Click += delegate { CreateGroup(); };
            addMenu.Items.Add(_newGroupMenuItem);
            addMenu.Items.Add(new Separator());
            MenuItem addBuiltIn = new MenuItem { Header = UiLanguage.T("Встроенный виджет", "Built-in widget"), Icon = FluentUi.MenuGlyph("layout-grid") };
            MenuItem addWeather = new MenuItem { Header = UiLanguage.T("Погода", "Weather"), Icon = FluentUi.MenuGlyph("cloud-sun") };
            addWeather.Click += delegate { _pluginWidgets.AddCore(CoreWidgetSource.Weather); };
            addBuiltIn.Items.Add(addWeather);
            List<MenuItem> musicChoices = new List<MenuItem>();
            foreach (string layout in CoreWidgetSource.MusicWidgets)
            {
                string id = layout;
                MenuItem choice = new MenuItem { Header = CoreWidgetSource.MusicName(id), Tag = id, Icon = FluentUi.MenuGlyph(id == CoreWidgetSource.MusicRow ? "music" : id == CoreWidgetSource.MusicCover ? "disc-3" : "music-2") };
                choice.Click += delegate { _pluginWidgets.AddCore(id); };
                musicChoices.Add(choice);
                addBuiltIn.Items.Add(choice);
            }
            AddTimerWidgetCommands(addMenu, addBuiltIn);
            MenuItem addReminders = new MenuItem { Header = UiLanguage.T("Напоминания", "Reminders"),
                Icon = FluentUi.MenuGlyph("list-checks"), Tag = CoreWidgetSource.Reminders };
            addReminders.Click += delegate { _pluginWidgets.AddCore(CoreWidgetSource.Reminders); };
            addBuiltIn.Items.Add(addReminders);
            addMenu.Items.Add(addBuiltIn);
            MenuItem addWidget = new MenuItem { Header = UiLanguage.T("Виджет плагина…", "Plugin widget…"), Icon = FluentUi.MenuGlyph("puzzle") };
            addWidget.Click += delegate { ShowAddPluginWidget(); };
            addMenu.Items.Add(addWidget);
            addMenu.Opened += delegate
            {
                _newGroupMenuItem.IsEnabled = _config.GroupingEnabled;
                addBuiltIn.IsEnabled = addWidget.IsEnabled = _canSave && WidgetsInFreeLayout();
                addWeather.IsEnabled = addBuiltIn.IsEnabled && _pluginWidgets.CanAddCore(CoreWidgetSource.Weather);
                addWeather.IsChecked = _pluginWidgets.Contains(CoreWidgetSource.Id, CoreWidgetSource.Weather);
                addReminders.IsEnabled = addBuiltIn.IsEnabled && _pluginWidgets.CanAddCore(CoreWidgetSource.Reminders);
                addReminders.IsChecked = _pluginWidgets.Contains(CoreWidgetSource.Id, CoreWidgetSource.Reminders);
                foreach (MenuItem choice in musicChoices)
                {
                    string id = (string)choice.Tag;
                    choice.IsEnabled = addBuiltIn.IsEnabled && _pluginWidgets.CanAddCore(id);
                    choice.IsChecked = _pluginWidgets.Contains(CoreWidgetSource.Id, id);
                }
            };
            add.Click += delegate
            {
                addMenu.PlacementTarget = add;
                addMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
                addMenu.IsOpen = true;
            };
            Grid.SetColumn(add, 1);
            commandRow.Children.Add(add);

            // Native TextBox drawing fixes Cyrillic/Latin glyph clipping.
            // The search card grows and shrinks with the window, but never wraps away
            // from the input and menu actions.
            Border searchCard = new Border
            {
                MaxWidth = 280, Height = 35, HorizontalAlignment = HorizontalAlignment.Right,
                Visibility = Visibility.Collapsed, Background = TileBrush,
                BorderBrush = StrokeBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Margin = new Thickness(0, 0, 10, 0)
            };
            _panelSearchCard = searchCard;
            Grid searchGrid = new Grid();
            searchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
            searchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            searchCard.Child = searchGrid;
            // Give the entire middle cell a stable layout, but reserve only its
            // rightmost 290 DIP for search, even with the editor collapsed.
            // Blank space left of that reservation is not an input surface.
            Grid middleHeader = _mainHeaderMiddle = new Grid { Name = "MainHeaderMiddle" };
            _mainHeaderGroupHost = new StackPanel
            {
                Name = "MainHeaderGroupHost", Orientation = Orientation.Horizontal, ClipToBounds = true,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top
            };
            middleHeader.Children.Add(_mainHeaderGroupHost);
            middleHeader.SizeChanged += delegate(object sender, SizeChangedEventArgs args)
            {
                if (args.WidthChanged) QueueMainHeaderGroupLayout();
            };
            Grid.SetColumn(middleHeader, 2);
            commandRow.Children.Add(middleHeader);
            Grid searchClip = new Grid
            {
                Name = "MainHeaderSearchReservation", MaxWidth = 290, Height = 35,
                HorizontalAlignment = HorizontalAlignment.Right, ClipToBounds = true
            };
            _mainHeaderSearchReservation = searchClip;
            searchClip.VerticalAlignment = VerticalAlignment.Top;
            searchClip.SizeChanged += delegate(object sender, SizeChangedEventArgs args)
            {
                if (args.WidthChanged) QueueMainHeaderGroupLayout();
            };
            searchClip.SetBinding(FrameworkElement.WidthProperty,
                new System.Windows.Data.Binding("ActualWidth") { Source = middleHeader });
            middleHeader.Children.Add(searchClip);
            searchCard.Width = 280;
            searchCard.SetBinding(FrameworkElement.MaxWidthProperty,
                new System.Windows.Data.Binding("ActualWidth") { Source = searchClip });
            searchClip.Children.Add(searchCard);
            searchCard.RenderTransform = new TranslateTransform();
            FrameworkElement searchIcon = FluentUi.MenuGlyph("search");
            searchIcon.HorizontalAlignment = HorizontalAlignment.Center;
            searchIcon.VerticalAlignment = VerticalAlignment.Center;
            searchIcon.IsHitTestVisible = false;
            Grid.SetColumn(searchIcon, 0);
            searchGrid.Children.Add(searchIcon);

            // Shape-based dots stay centered regardless of font glyph metrics.
            Button more = ActionButton("", false);
            _panelMoreButton = more;
            more.Width = 43;
            more.Height = 35;
            more.Margin = new Thickness(0);
            more.Padding = new Thickness(0);
            StackPanel moreDots = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            for (int i = 0; i < 3; i++)
            {
                moreDots.Children.Add(new Border
                {
                    Width = 4, Height = 4,
                    CornerRadius = new CornerRadius(2),
                    Background = more.Foreground,
                    Margin = new Thickness(1.5, 0, 1.5, 0)
                });
            }
            more.Content = moreDots;
            more.ToolTip = UiLanguage.T("Дополнительные действия и настройки", "More actions and settings");
            StackPanel rightCommands = new StackPanel
            { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
            _panelSearchButton = ActionButton("", false);
            _panelSearchButton.Name = "MainSearchButton";
            _panelSearchButton.Width = 43;
            _panelSearchButton.Height = 35;
            _panelSearchButton.Padding = new Thickness(0);
            _panelSearchButton.Margin = new Thickness(0, 0, 8, 0);
            _panelSearchButton.Click += delegate { SetMainSearchOpen(!_mainSearchOpen); };
            UpdateMainSearchButton(false);
            rightCommands.Children.Add(_panelSearchButton);
            _footerMuteButton = ActionButton("", false);
            _footerMuteButton.Tag = "NotificationMute";
            _footerMuteButton.Width = 34;
            _footerMuteButton.MinHeight = 35;
            _footerMuteButton.Height = 35;
            _footerMuteButton.Padding = new Thickness(5, 4, 5, 4);
            _footerMuteButton.Margin = new Thickness(0, 0, 8, 0);
            _footerMuteButton.VerticalAlignment = VerticalAlignment.Top;
            _footerMuteButton.Click += delegate { SetNotificationsMuted(!_notificationsMuted); };
            RefreshNotificationMuteControls();
            rightCommands.Children.Add(_footerMuteButton);
            rightCommands.Children.Add(more);
            Grid.SetColumn(rightCommands, 3);
            commandRow.Children.Add(rightCommands);

            ContextMenu tools = new ContextMenu();
            tools.Name = "MainToolsMenu";
            AddFloatingViewCommands(tools);
            tools.Items.Add(new Separator());
            MenuItem reminders = new MenuItem { Header = UiLanguage.T("Напоминания", "Reminders"), Icon = FluentUi.MenuGlyph("list-checks") };
            reminders.Click += delegate { ShowRemindersWindow(); };
            tools.Items.Add(reminders);
            _collectionsMenuItem = new MenuItem
            {
                Header = UiLanguage.T("Подборки", "Collections"), Icon = FluentUi.MenuGlyph("library"),
                Visibility = _config.ShowCollections == false ? Visibility.Collapsed : Visibility.Visible
            };
            _collectionsMenuItem.Click += delegate { ShowCollectionsWindow(); };
            tools.Items.Add(_collectionsMenuItem);
            _workoutMenuItem = new MenuItem
            {
                Header = UiLanguage.T("Дневник тренировок", "Workout Journal"),
                Icon = FluentUi.MenuGlyph("dumbbell"),
                Visibility = _config.ShowWorkoutJournal ? Visibility.Visible : Visibility.Collapsed
            };
            _workoutMenuItem.Click += delegate { ShowWorkoutJournal(); };
            tools.Items.Add(_workoutMenuItem);
            _shoppingMenuItem = new MenuItem {
                Header = UiLanguage.T("Списки", "Lists"), Icon = FluentUi.MenuGlyph("list"),
                Visibility = _config.ShowShoppingLists ? Visibility.Visible : Visibility.Collapsed
            };
            _shoppingMenuItem.Click += delegate { ShowShoppingLists(); };
            tools.Items.Add(_shoppingMenuItem);
            tools.Items.Add(new Separator());
            MenuItem pluginManager = new MenuItem { Header = UiLanguage.T("Менеджер плагинов", "Plugin manager"), Icon = FluentUi.MenuGlyph("puzzle") };
            pluginManager.Click += delegate { ShowPluginManager(this); };
            tools.Items.Add(pluginManager);
            tools.Items.Add(new Separator());

            MenuItem gallery = new MenuItem
            {
                Header = UiLanguage.T("Выбрать фон…", "Choose background…"), Icon = FluentUi.MenuGlyph("image")
            };
            gallery.Click += delegate { ShowBackgroundGallery(); };
            tools.Items.Add(gallery);
            BuildBackgroundRotationMenu(tools);
            tools.Items.Add(new Separator());

            MenuItem quick = new MenuItem { Header = UiLanguage.T("Быстрые настройки", "Quick settings"), Icon = FluentUi.MenuGlyph("sliders-horizontal") };
            _groupMenuItem = new MenuItem { Header = UiLanguage.T("Группировка приложений", "Group applications"),
                IsCheckable = true, IsChecked = _config.GroupingEnabled, Icon = FluentUi.MenuGlyph("layout-grid") };
            _groupMenuItem.Click += delegate { SetGrouping(_groupMenuItem.IsChecked); };
            quick.Items.Add(_groupMenuItem);
            MenuItem tileModes = new MenuItem { Header = UiLanguage.T("Режим плиток", "Tile mode"), Icon = FluentUi.MenuGlyph("grid-2x2") };
            _tileModeCompactMenuItem = new MenuItem { Header = UiLanguage.T("Компактный", "Compact"), IsCheckable = true, Icon = FluentUi.TileModeGlyph("compact") };
            _tileModeNormalMenuItem = new MenuItem { Header = UiLanguage.T("Обычный", "Normal"), IsCheckable = true, Icon = FluentUi.TileModeGlyph("normal") };
            _tileModeLabeledMenuItem = new MenuItem { Header = UiLanguage.T("Обычный с подписями", "Normal with labels"), IsCheckable = true, Icon = FluentUi.TileModeGlyph("labeled") };
            _tileModeCompactMenuItem.Click += delegate { SetTileDisplayMode("compact"); };
            _tileModeNormalMenuItem.Click += delegate { SetTileDisplayMode("normal"); };
            _tileModeLabeledMenuItem.Click += delegate { SetTileDisplayMode("labeled"); };
            tileModes.Items.Add(_tileModeCompactMenuItem);
            tileModes.Items.Add(_tileModeNormalMenuItem);
            tileModes.Items.Add(_tileModeLabeledMenuItem);
            quick.Items.Add(tileModes);
            UpdateTileModeMenu();
            MenuItem sharedMonitor = new MenuItem { Header = UiLanguage.T("Общая раскладка", "Shared layout"), IsCheckable = true,
                ToolTip = UiLanguage.T("Перемещения сохраняются для всех экранов с общей раскладкой. Своя раскладка сохранится.", "Edits apply to displays using the shared layout. The individual layout is retained.") };
            sharedMonitor.Click += delegate { UseSharedCanvasLayout(); };
            quick.Items.Add(sharedMonitor);
            MenuItem configureMonitor = new MenuItem { Header = UiLanguage.T("Своя для этого экрана", "Individual layout for this display"), IsCheckable = true,
                ToolTip = UiLanguage.T("Перемещения сохраняются только для этого экрана.", "Edits apply only to this display.") };
            configureMonitor.Click += delegate { ConfigureCanvasMonitor(); };
            quick.Items.Add(configureMonitor);
            string individualLayoutStatus = UiLanguage.T("Индивидуальная раскладка этого экрана активна", "Individual layout is active for this display");
            var statusText = new FrameworkElementFactory(typeof(TextBlock));
            statusText.SetValue(TextBlock.TextProperty, individualLayoutStatus);
            statusText.SetValue(FrameworkElement.MarginProperty, new Thickness(12, 5, 8, 5));
            statusText.SetValue(TextBlock.FontSizeProperty, 12d);
            statusText.SetResourceReference(TextBlock.ForegroundProperty, "UiMenuMuted");
            var layoutStatus = new Separator
            {
                Tag = "IndividualLayoutStatus",
                Visibility = Visibility.Collapsed,
                Focusable = false,
                IsHitTestVisible = false,
                Template = new ControlTemplate(typeof(Separator)) { VisualTree = statusText }
            };
            System.Windows.Automation.AutomationProperties.SetName(layoutStatus, individualLayoutStatus);
            quick.Items.Add(layoutStatus);
            MenuItem resetCanvas = new MenuItem { Header = UiLanguage.T("Сбросить расположение групп", "Reset group layout"), Icon = FluentUi.MenuGlyph("rotate-ccw") };
            resetCanvas.Click += delegate
            {
                if (!_canSave || _canvasBoard == null) return;
                string question = HasCanvasMonitorLayout(_config)
                    ? UiLanguage.T("Сбросить расположение и размеры групп только для этого экрана? Остальные раскладки, ярлыки и виджеты сохранятся.", "Reset group positions and sizes for this screen only? Other layouts, shortcuts and widgets will be retained.")
                    : UiLanguage.T("Сбросить общую раскладку групп? Индивидуальные раскладки экранов, ярлыки и виджеты сохранятся.", "Reset the shared group layout? Individual screen layouts, shortcuts and widgets will be retained.");
                if (AppDialog.Show(this, question,
                    UiLanguage.T("AppShelf — Свободное полотно", "AppShelf — Free canvas"), MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                    ArrangeCanvas("reset");
            };
            quick.Items.Add(resetCanvas);
            quick.SubmenuOpened += delegate {
                bool enabled = _canSave && _canvasBoard != null && (_search == null || String.IsNullOrWhiteSpace(_search.Text));
                bool individual = HasCanvasMonitorLayout(_config);
                resetCanvas.IsEnabled = enabled;
                sharedMonitor.IsChecked = !individual;
                sharedMonitor.IsEnabled = enabled && individual;
                configureMonitor.IsChecked = individual;
                configureMonitor.IsEnabled = enabled && _canvasMonitorKey != null && !individual;
                layoutStatus.Visibility = individual ? Visibility.Visible : Visibility.Collapsed;
            };
            _pinMenuItem = new MenuItem { Header = UiLanguage.T("Поверх остальных окон", "Always on top"),
                IsCheckable = true, IsChecked = _config.AlwaysOnTop, Icon = FluentUi.MenuGlyph("pin") };
            _pinMenuItem.Click += delegate
            {
                if (!_canSave) { ShowSaveDisabled(); _pinMenuItem.IsChecked = _config.AlwaysOnTop; return; }
                AppConfig pending = _config.Copy();
                pending.AlwaysOnTop = _pinMenuItem.IsChecked;
                if (SaveConfigChanges(pending)) ApplyMainTopmost();
                _pinMenuItem.IsChecked = _config.AlwaysOnTop;
            };
            quick.Items.Add(_pinMenuItem);
            quick.Items.Add(new Separator());
            MenuItem sound = new MenuItem { Header = UiLanguage.T("Звук включён", "Sound enabled"), IsCheckable = true };
            sound.Click += delegate { SetAppSounds(sound.IsChecked); sound.IsChecked = _config.SoundsEnabled != false; };
            quick.Items.Add(sound);
            quick.SubmenuOpened += delegate
            {
                _groupMenuItem.IsChecked = _config.GroupingEnabled;
                _pinMenuItem.IsChecked = _config.AlwaysOnTop;
                UpdateTileModeMenu();
                sound.IsChecked = _config.SoundsEnabled != false;
                sound.Icon = FluentUi.MenuGlyph(sound.IsChecked ? "volume-2" : "volume-x");
            };
            tools.Items.Add(quick);

            MenuItem utilities = new MenuItem { Header = UiLanguage.T("Инструменты", "Tools"), Icon = FluentUi.MenuGlyph("wrench") };
            MenuItem start = new MenuItem { Header = UiLanguage.T("Открыть папку «Пуск»", "Open Start menu folder"), Icon = FluentUi.MenuGlyph("folder-open") };
            start.Click += delegate { ShowStartMenuFolder(); };
            utilities.Items.Add(start);
            MenuItem backup = new MenuItem { Header = UiLanguage.T("Экспорт / импорт данных…", "Export / import data…"), Icon = FluentUi.MenuGlyph("archive") };
            backup.Click += delegate { ShowBackupMenuWindow(); };
            utilities.Items.Add(backup);
            MenuItem rdpTool = new MenuItem { Header = UiLanguage.T("Антипростой", "Keep awake"), IsCheckable = true, Icon = FluentUi.MenuGlyph("monitor-check") };
            rdpTool.Click += delegate { SetRdpKeepAwake(rdpTool.IsChecked); rdpTool.IsChecked = _config.RdpKeepAwake; };
            utilities.Items.Add(rdpTool);
            utilities.SubmenuOpened += delegate { rdpTool.IsChecked = _config.RdpKeepAwake; };
            tools.Items.Add(utilities);
            tools.Items.Add(new Separator());
            MenuItem settings = new MenuItem { Header = UiLanguage.T("Настройки…", "Settings…"), Icon = FluentUi.MenuGlyph("settings") };
            settings.Click += delegate { ShowSettings(); };
            tools.Items.Add(settings);
            MenuItem about = new MenuItem { Header = UiLanguage.T("О программе", "About"), Icon = FluentUi.MenuGlyph("info") };
            about.Click += delegate { ShowAboutWindow(); };
            MenuItem updateCenter = new MenuItem { Header = UiLanguage.T("Обновления…", "Updates…"), Icon = FluentUi.MenuGlyph("refresh-cw") };
            updateCenter.Click += delegate { ShowAutomaticUpdateWindow(this); };
            tools.Items.Add(updateCenter);
            tools.Items.Add(about);
            more.Click += delegate
            {
                tools.PlacementTarget = more;
                tools.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
                tools.IsOpen = true;
            };

            _search = new TextBox
            {
                // Override the implicit FluentUi.TextBoxStyle only for the search field.
                // This restores the framework's native editing/rendering template.
                Name = "MainSearchInput",
                Style = new Style(typeof(TextBox)),
                Height = 31,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Foreground = WhiteBrush,
                CaretBrush = AccentBrush,
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 13,
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(0, 0, 9, 0),
                ToolTip = UiLanguage.T("Введите название приложения для поиска", "Search by application name")
            };
            Grid.SetColumn(_search, 1);
            searchGrid.Children.Add(_search);
            _search.TextChanged += delegate { RenderTiles(); };
            _search.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key == Key.Enter)
                {
                    AppItem first = FirstMatch();
                    if (first != null) LaunchItem(first, first.RunAsAdmin);
                    e.Handled = true;
                }
            };

            Border footer = new Border
            {
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(21, 4, 18, 5)
            };
            _footerBorder = footer;
            ApplyPanelOpacity(_config.BottomPanelOpacity);
            DockPanel.SetDock(footer, Dock.Bottom);
            backgroundArea.Children.Add(footer);
            StackPanel footerStack = new StackPanel();
            footer.Child = footerStack;
            _monitorBorder = new Border();
            footerStack.Children.Add(_monitorBorder);
            _weather = Text(UiLanguage.T("Погода: укажи город", "Weather: set city"), 12, WhiteBrush);
            // The detailed weather chip must also keep full conditions visible.
            _weather.TextWrapping = TextWrapping.Wrap;
            _weather.MaxWidth = 310;
            _pomodoro = Text(UiLanguage.T("Помодоро: 25:00", "Pomodoro: 25:00"), 12, WhiteBrush);
            _countdownText = Text(UiLanguage.T("Таймер: 00:05:00", "Timer: 00:05:00"), 12, WhiteBrush);
            _timersText = Text(UiLanguage.T("Таймеры", "Timers"), 12, WhiteBrush);
            _rdpStatus = Text("", 12, WhiteBrush);
            _rdpStatusValue = new Run(UiLanguage.T("проверяем…", "checking…"));
            FormatAntiIdleIndicator(_rdpStatus, _rdpStatusValue);
            _weatherChip = FluentUi.Chip(_weather, FluentUi.Amber, true);
            _pomodoroChip = FluentUi.Chip(_pomodoro, FluentUi.Green, true);
            _countdownChip = FluentUi.Chip(_countdownText, FluentUi.Amber, true);
            _rdpChip = FluentUi.Chip(_rdpStatus, AccentBrush, true);
            CreateRemindersChip();
            _pomodoroChip.ToolTip = UiLanguage.T("Нажми, чтобы открыть Помодоро.", "Click to open Pomodoro.");
            _pomodoroChip.MouseLeftButtonUp += delegate { ToggleBottomModuleWindow("pomodoro"); };
            _countdownChip.ToolTip = UiLanguage.T("Нажми, чтобы открыть обычный таймер.", "Click to open the countdown timer.");
            _countdownChip.MouseLeftButtonUp += delegate { ToggleBottomModuleWindow("countdown"); };
            _rdpChip.ToolTip = UiLanguage.T("Антипростой. Нажми, чтобы открыть настройки.", "Keep awake. Click to open settings.");
            _rdpChip.MouseLeftButtonUp += delegate { ShowSettingsSection("windows"); };
            _weatherChip.SetBinding(FrameworkElement.ToolTipProperty, new System.Windows.Data.Binding("ToolTip")
            {
                Source = _weather, Mode = System.Windows.Data.BindingMode.OneWay,
                TargetNullValue = UiLanguage.T("Нажми для прогноза на 7 дней. Правая кнопка — параметры.", "Click for a 7-day forecast. Right-click for settings.")
            });
            _weatherChip.MouseLeftButtonUp += delegate { ToggleBottomModuleWindow("weather"); };
            SetBottomOrderKey(_weatherChip, "weather");
            SetBottomOrderKey(_pomodoroChip, "pomodoro");
            SetBottomOrderKey(_countdownChip, "countdown");
            SetBottomOrderKey(_rdpChip, "rdp");
            SetBottomOrderKey(_remindersChip, "reminders");
            AttachBottomIndicatorMenu(_weatherChip, "weather", false);
            AttachBottomIndicatorMenu(_pomodoroChip, "pomodoro", false);
            AttachBottomIndicatorMenu(_countdownChip, "countdown", false);
            AttachBottomIndicatorMenu(_rdpChip, "rdp", false);
            AttachBottomIndicatorMenu(_remindersChip, "reminders", false);
            InitializeBottomPanelLayouts();
            CreatePluginWidgetSurface();
            _pluginWidgets.ApplyIndicatorBackground(_panelPluginBackdrop, _panelPluginButtonBackdrop);
            _status = Text("", 11.5, WhiteBrush);
            _status.TextTrimming = TextTrimming.CharacterEllipsis;
            _status.TextWrapping = TextWrapping.Wrap;
            _status.MaxWidth = 440;
            // Transient feedback is hosted in a popup, never in the footer layout.
            Border statusBackdrop = new Border
            {
                Background = FluentUi.Brush("#FF101827"),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(7, 3, 7, 3),
                Child = _status
            };
            _statusPopup = new ToolTip {
                Content = statusBackdrop, PlacementTarget = footer,
                Placement = System.Windows.Controls.Primitives.PlacementMode.Top,
                Padding = new Thickness(0), StaysOpen = true, Tag = "StatusToolTip",
                Background = Brushes.Transparent, BorderBrush = Brushes.Transparent, BorderThickness = new Thickness(0)
            };
            _statusMessageTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _statusMessageTimer.Tick += delegate
            {
                _statusMessageTimer.Stop();
                _statusPopup.IsOpen = false;
                if (!_statusMessagePersistent)
                {
                    _statusMessageVisible = false;
                    if (_status != null) _status.Text = _defaultStatusText;
                }
            };
            UpdateMonitorVisibility();

            // A transparent hit-testable surface keeps tile DnD intact and exposes
            // the body wallpaper even beneath the footer when opacity is lowered.
            Grid contentGrid = new Grid { Background = Brushes.Transparent };
            _mainContentGrid = contentGrid;
            backgroundArea.Children.Add(contentGrid);
            ScrollViewer scroller = new ScrollViewer
            {
                Name = "AppShelfTilesScroller",
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(21, 17, 17, 4)
            };
            // Match Settings and About without affecting nested tile/group controls.
            FluentUi.StyleSettingsScroll(scroller);
            _tilesScroller = scroller;
            scroller.LayoutUpdated += delegate { UpdateCanvasHeader(); };
            scroller.SizeChanged += delegate { UpdateGroupWidths(); };
            scroller.ScrollChanged += delegate(object sender, ScrollChangedEventArgs e)
            {
                if (Math.Abs(e.ViewportWidthChange) > 0.5 || Math.Abs(e.ViewportHeightChange) > 0.5) UpdateGroupWidths();
            };
            _tileHost = new Grid { AllowDrop = true };
            scroller.AllowDrop = true;
            contentGrid.AllowDrop = true;
            scroller.Content = _tileHost;
            contentGrid.Children.Add(scroller);
            _empty = Text(UiLanguage.T("Здесь пока нет приложений.\n\nПеретащи ярлык из Проводника\nили нажми «Добавить приложение».", "No apps here yet.\n\nDrag a shortcut from File Explorer\nor click Add application."), 16, MutedBrush);
            _empty.TextAlignment = TextAlignment.Center;
            _empty.HorizontalAlignment = HorizontalAlignment.Center;
            _empty.VerticalAlignment = VerticalAlignment.Center;
            _empty.IsHitTestVisible = false;
            contentGrid.Children.Add(_empty);

            AllowDrop = true;
            PreviewDragEnter += OnDragOver;
            PreviewDragOver += OnDragOver;
            PreviewDragLeave += OnDragLeave;
            PreviewDrop += OnDropData;
            PreviewMouseLeftButtonUp += delegate
            {
                _dragCandidate = null;
                _groupDragCandidate = null;
            };
            PreviewKeyDown += OnKeyDown;
        }

        private void UpdateMainSearchButton(bool open)
        {
            string name = open ? UiLanguage.T("Закрыть поиск (Esc)", "Close search (Esc)") :
                UiLanguage.T("Поиск (Ctrl+F)", "Search (Ctrl+F)");
            _panelSearchButton.Content = FluentUi.MenuGlyph(open ? "close" : "search");
            _panelSearchButton.ToolTip = name;
            System.Windows.Automation.AutomationProperties.SetName(_panelSearchButton, name);
        }

        private Grid _mainHeaderMiddle;
        private Grid _mainHeaderSearchReservation;
        private StackPanel _mainHeaderGroupHost;
        private const double MainHeaderGroupGap = 8;
        private const double MinimumMainHeaderGroupWidth = 220;
        private const string MainHeaderGroupDragFormat = "AppShelf.InternalMainHeaderGroup";
        private string _mainHeaderDragSource;
        private readonly Dictionary<string, Border> _mainHeaderCards =
            new Dictionary<string, Border>(StringComparer.OrdinalIgnoreCase);
        private readonly List<double> _mainHeaderRequestedWidths = new List<double>();
        private readonly HashSet<string> _mainHeaderMountedGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private bool _mainHeaderLayoutQueued, _mainHeaderSuspended;
        private bool _mainSearchOpen;
        private int _mainSearchAnimationGeneration;
        private void SetMainSearchOpen(bool open)
        {
            if (_search == null || _panelSearchCard == null || _panelSearchButton == null) return;
            if (_mainSearchOpen == open)
            {
                if (open) _search.Focus();
                return;
            }
            _mainSearchOpen = open;
            int generation = ++_mainSearchAnimationGeneration;
            TranslateTransform slide = (TranslateTransform)_panelSearchCard.RenderTransform;
            double offset = slide.X;
            bool openingFromHidden = open && _panelSearchCard.Visibility != Visibility.Visible;
            if (open)
            {
                _panelSearchCard.Visibility = Visibility.Visible;
                _panelSearchCard.IsHitTestVisible = true;
                _panelSearchCard.UpdateLayout();
                _search.Focus();
                _search.SelectAll();
            }
            else
            {
                _panelSearchCard.IsHitTestVisible = false;
                _search.Clear();
                _panelSearchButton.Focus();
            }
            UpdateMainSearchButton(open);
            double travel = _panelSearchCard.ActualWidth + _panelSearchCard.Margin.Right;
            double target = open ? 0 : travel;
            slide.BeginAnimation(TranslateTransform.XProperty, null);
            slide.X = target;
            if (!SystemParameters.ClientAreaAnimation || travel <= 10)
            {
                if (!open) _panelSearchCard.Visibility = Visibility.Collapsed;
                return;
            }
            var animation = new System.Windows.Media.Animation.DoubleAnimation(openingFromHidden ? travel : offset,
                target, TimeSpan.FromMilliseconds(185))
            {
                EasingFunction = new System.Windows.Media.Animation.CubicEase
                { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut },
                FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop
            };
            if (!open) animation.Completed += delegate
            {
                if (generation == _mainSearchAnimationGeneration) _panelSearchCard.Visibility = Visibility.Collapsed;
            };
            slide.BeginAnimation(TranslateTransform.XProperty, animation);
        }

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F11 && Keyboard.Modifiers == ModifierKeys.None)
            {
                e.Handled = true;
                if (!e.IsRepeat) ToggleShelfFullscreen();
                return;
            }
            if (e.Key == Key.Escape && _mainSearchOpen)
            {
                SetMainSearchOpen(false);
                e.Handled = true;
                return;
            }
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.O)
            {
                AddFromDialog(); e.Handled = true;
            }
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.F)
            {
                SetMainSearchOpen(true); e.Handled = true;
            }
        }

        private void SetNotificationsMuted(bool muted)
        {
            Dispatcher.VerifyAccess();
            if (_notificationsMuted == muted) return;
            AppConfig pending = _config.Copy();
            pending.NotificationsMuted = muted;
            if (!SaveConfigChanges(pending))
            {
                RefreshNotificationMuteControls();
                return;
            }
            _notificationsMuted = muted;
            unchecked { _notificationMuteGeneration++; }
            if (muted)
            {
                NotificationAudio.CancelPendingCustomSound();
                // Pending alerts are not replayed as a burst on resume.
                _pluginNotices.Clear();
                if (_pluginNoticeTimer != null) _pluginNoticeTimer.Stop();
                // Do not close an alert window the user may already be editing.
                // Any pending batches will be filtered at the delivery boundary.
                if (_reminderAlertWindow == null) ShowDueReminderAlert();
                else
                {
                    // Keep the existing alert actionable but discard queued
                    // popup delivery for the rest of this session.
                    _dismissedReminderAlertIds.UnionWith(_pendingReminderIds);
                    _pendingReminderIds.Clear();
                    _pendingReminderNames.Clear();
                    UpdateReminderList();
                }
            }
            RefreshNotificationMuteControls();
        }

        // WPF owns the native taskbar overlay lifecycle, including a recreated
        // taskbar button. Keep the original application icon intact. The shell
        // may omit overlays in small-icon configurations; never fake an icon
        // by forcing a hidden window into the taskbar.
        private static readonly DrawingImage ReminderOverdueBadge = CreateReminderOverdueBadge();

        private static DrawingImage CreateReminderOverdueBadge()
        {
            DrawingGroup drawing = new DrawingGroup();
            using (DrawingContext context = drawing.Open())
            {
                // 16 DIP overlay, dark contrasting ring and an exclamation mark.
                context.DrawEllipse(new SolidColorBrush(Color.FromRgb(16, 21, 30)), null,
                    new Point(8, 8), 8, 8);
                context.DrawEllipse(FluentUi.Amber, null, new Point(8, 8), 6.5, 6.5);
                var ink = new SolidColorBrush(Color.FromRgb(55, 33, 12));
                context.DrawRectangle(ink, null, new Rect(7, 4, 2, 5));
                context.DrawEllipse(ink, null, new Point(8, 11), 1, 1);
            }
            DrawingImage image = new DrawingImage(drawing);
            image.Freeze();
            return image;
        }

        private void RefreshReminderOverdueBadge(int overdue)
        {
            if (TaskbarItemInfo == null && overdue > 0)
                TaskbarItemInfo = new System.Windows.Shell.TaskbarItemInfo();
            var overlay = overdue > 0 ? ReminderOverdueBadge : null;
            if (TaskbarItemInfo != null && !Object.ReferenceEquals(TaskbarItemInfo.Overlay, overlay))
                TaskbarItemInfo.Overlay = overlay;
        }

        private void RefreshNotificationMuteControls()
        {
            if (_trayMuteMenu != null) _trayMuteMenu.Checked = _notificationsMuted;
            if (_footerMuteButton == null) return;
            string label = _notificationsMuted
                ? UiLanguage.T("Не беспокоить: включено. Нажми, чтобы включить уведомления.", "Do not disturb: on. Click to enable notifications.")
                : UiLanguage.T("Не беспокоить: выключено. Нажми, чтобы отключить уведомления.", "Do not disturb: off. Click to mute notifications.");
            System.Windows.Shapes.Path icon = (System.Windows.Shapes.Path)FluentUi.MenuGlyph(_notificationsMuted ? "bell-off" : "bell");
            icon.Stroke = _notificationsMuted ? FluentUi.Amber : WhiteBrush;
            _footerMuteButton.Content = icon;
            _footerMuteButton.BorderBrush = _notificationsMuted ? FluentUi.Amber : StrokeBrush;
            _footerMuteButton.ToolTip = label;
            System.Windows.Automation.AutomationProperties.SetName(_footerMuteButton, label);
        }

        private void PlayNotificationSound(NotificationKind kind)
        {
            Dispatcher.VerifyAccess();
            if (_notificationsMuted) return;
            switch (kind)
            {
                case NotificationKind.Countdown: NotificationAudio.PlayCountdown(_config); break;
                case NotificationKind.Pomodoro: NotificationAudio.PlayPomodoro(_config); break;
                case NotificationKind.Reminder: NotificationAudio.PlayReminder(_config); break;
            }
        }

        // All application-owned Windows notification delivery crosses this
        // boundary. Callers remain on the UI dispatcher.
        private bool DeliverNotification(NotificationRequest request, bool requireReadyTray = true)
        {
            Dispatcher.VerifyAccess();
            // Suppression is a handled outcome: callers must not show their
            // fallback notification or replay this request on unmute.
            if (_notificationsMuted) return true;
            if (_nativeNotificationSession != null && _nativeNotificationSession.TryDeliver(request)) return true;
            return NotificationService.TryDeliver(request,
                delegate { return _trayIcon != null && (!requireReadyTray || (_trayIcon.Visible && _trayIcon.Icon != null)); },
                delegate(NotificationRequest notice) {
                    if (notice.Kind == NotificationKind.Tabata) ShowTabataBalloon(notice);
                    else _trayIcon.ShowBalloonTip(notice.TimeoutMilliseconds, notice.Title, notice.Message, Forms.ToolTipIcon.Info);
                });
        }

        // Legacy click callbacks have no request identity. A transient sender
        // dedicated to Tabata lets the shared tray icon retain its old behavior.
        private void ShowTabataBalloon(NotificationRequest notice)
        {
            CloseTabataBalloon();
            Forms.NotifyIcon icon = new Forms.NotifyIcon { Icon = _trayIcon.Icon, Text = notice.Title };
            _tabataBalloonIcon = icon;
            icon.BalloonTipClicked += delegate
            {
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (_tabataBalloonIcon != icon) return;
                    CloseTabataBalloon();
                    NavigateNotification(notice);
                }));
            };
            _tabataBalloonExpiry = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            _tabataBalloonExpiry.Tick += delegate { CloseTabataBalloon(); };
            _tabataBalloonExpiry.Start();
            icon.Visible = true;
            icon.ShowBalloonTip(notice.TimeoutMilliseconds, notice.Title, notice.Message, Forms.ToolTipIcon.Info);
        }

        private void CloseTabataBalloon()
        {
            if (_tabataBalloonExpiry != null)
            {
                _tabataBalloonExpiry.Stop();
                _tabataBalloonExpiry = null;
            }
            Forms.NotifyIcon icon = _tabataBalloonIcon;
            _tabataBalloonIcon = null;
            if (icon != null) icon.Dispose();
        }

        // Attach only after the COM/WinRT transport is ready. Embedded windows
        // and unsupported hosts keep the existing legacy delivery.
        internal NativeNotificationSession AttachNativeNotifications(Func<string, NotificationRequest, NativeNotificationDelivery> sender)
        {
            Dispatcher.VerifyAccess();
            if (_notificationNavigationClosed || _nativeNotificationSession != null)
                throw new InvalidOperationException("Native notification session already closed or attached.");
            _nativeNotificationSession = new NativeNotificationSession(new NotificationActivationTickets(), sender,
                delegate(NotificationRequest request)
                {
                    if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        try { NavigateNotification(request); }
                        catch (Exception error) { ConfigStore.Log(error); }
                    }));
                });
            return _nativeNotificationSession;
        }

        private void CreateTray()
        {
            try
            {
                _trayIcon = new Forms.NotifyIcon();
                try { _trayDrawingIcon = Drawing.Icon.ExtractAssociatedIcon(Process.GetCurrentProcess().MainModule.FileName); }
                catch { _trayDrawingIcon = (Drawing.Icon)Drawing.SystemIcons.Application.Clone(); }
                // ExtractAssociatedIcon may return null without throwing. Visible alone does not
                // mean Windows can show a NotifyIcon: it also needs a non-null image.
                if (_trayDrawingIcon == null) _trayDrawingIcon = (Drawing.Icon)Drawing.SystemIcons.Application.Clone();
                _trayIcon.Icon = _trayDrawingIcon;
                _trayIcon.Text = UiLanguage.T("AppShelf — быстрый запуск", "AppShelf — quick launcher");
                Forms.ContextMenuStrip menu = new Forms.ContextMenuStrip();
                Forms.ToolStripMenuItem show = new Forms.ToolStripMenuItem(UiLanguage.T("Открыть AppShelf", "Open AppShelf")) { Name = "AppShelfTrayOpen" };
                show.Click += delegate { ShowSelectedDisplay(); };
                menu.Items.Add(show);
                AddTrayDisplayCommands(menu);
                Forms.ToolStripMenuItem remindersMenu = new Forms.ToolStripMenuItem(UiLanguage.T("Напоминания", "Reminders"));
                remindersMenu.Click += delegate { Dispatcher.BeginInvoke(new Action(ShowRemindersWindow)); };
                menu.Items.Add(remindersMenu);
                Forms.ToolStripMenuItem updatesMenu = new Forms.ToolStripMenuItem(UiLanguage.T("Обновления…", "Updates…")) { Name = "AppShelfTrayUpdates" };
                updatesMenu.Click += delegate { Dispatcher.BeginInvoke(new Action(delegate {
                    ShowSelectedDisplay(); ShowAutomaticUpdateWindow(this);
                })); };
                menu.Items.Add(updatesMenu);
                _trayMuteMenu = new Forms.ToolStripMenuItem(UiLanguage.T("Не беспокоить", "Do not disturb"))
                    { Name = "AppShelfTrayMute", Checked = _notificationsMuted };
                _trayMuteMenu.Click += delegate { SetNotificationsMuted(!_notificationsMuted); };
                menu.Items.Add(_trayMuteMenu);
                Forms.ToolStripMenuItem exit = new Forms.ToolStripMenuItem(UiLanguage.T("Выход", "Exit")) { Name = "AppShelfTrayExit" };
                exit.Click += delegate
                {
                    // Closing from the tray is an explicit exit, never a hide.
                    _explicitExitRequested = true;
                    Close();
                };
                menu.Items.Add(exit);
                _trayIcon.ContextMenuStrip = menu;
                _trayIcon.DoubleClick += delegate { ShowSelectedDisplay(); };
                _trayIcon.BalloonTipClicked += OnNotificationBalloonClicked;
                _trayIcon.Visible = true;
            }
            catch (Exception ex) { ConfigStore.Log(ex); }
        }

        // The legacy NotifyIcon callback has EventArgs only. Do not
        // guess the request from the last sent balloon: Windows may deliver
        // the click for an earlier notification.
        private void OnNotificationBalloonClicked(object sender, EventArgs args)
        {
            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
            Dispatcher.BeginInvoke(new Action(delegate
            {
                if (!Object.ReferenceEquals(sender, _trayIcon) || _trayIcon == null ||
                    _explicitExitRequested || _sessionEnding) return;
                try
                {
                    // Clicking an existing notification is an explicit user
                    // action, not a new notification; mute does not block it.
                    NavigateNotification(null);
                }
                catch (Exception error) { ConfigStore.Log(error); }
            }));
        }

        // Only pass a non-null request from a transport that can prove which
        // notification was clicked. The legacy tray adapter passes null.
        private void NavigateNotification(NotificationRequest identifiedRequest)
        {
            Dispatcher.VerifyAccess();
            if (_notificationNavigationClosed || _explicitExitRequested || _sessionEnding) return;
            // Restore the selected mode, not necessarily the main window.
            ShowSelectedDisplay();
            // Never nest a modal dialog over a user operation such as
            // installation, editing or backup restoration.
            if (ComponentDispatcher.IsThreadModal) return;
            switch (NotificationNavigation.Resolve(identifiedRequest))
            {
                case NotificationDestination.CoreUpdates:
                case NotificationDestination.UpdateCenter:
                    ShowUpdateCenter(this, "core");
                    break;
                case NotificationDestination.PluginUpdates:
                    ShowUpdateCenter(this, "plugins");
                    break;
                case NotificationDestination.Catalog:
                    ShowPluginManagerSection(this, true, identifiedRequest.TargetIds);
                    break;
                case NotificationDestination.Reminders:
                    var targets = identifiedRequest.TargetIds;
                    if (targets.Length == 1)
                    {
                        OpenReminderAlertOccurrence(targets[0]);
                        break;
                    }
                    if (_reminderAlertWindow != null && _reminderAlertWindow.IsVisible &&
                        _openReminderAlertIds.Overlaps(identifiedRequest.TargetIds))
                    {
                        if (_reminderAlertWindow.WindowState == WindowState.Minimized)
                            _reminderAlertWindow.WindowState = WindowState.Normal;
                        _reminderAlertWindow.Activate();
                    }
                    else ShowRemindersWindow();
                    break;
                case NotificationDestination.Countdown:
                    ShowCountdownWindow();
                    break;
                case NotificationDestination.Pomodoro:
                    if (_config.ShowPomodoro) ShowPomodoroWindow();
                    break;
                case NotificationDestination.Tabata:
                    ShowTabataWindow();
                    break;
                case NotificationDestination.Plugin:
                    // The current plugin notice protocol supplies no trusted
                    // window command. Do not infer or invoke a plugin action.
                    ShowPluginManager(this);
                    break;
            }
        }

        private void ShowPanel() { SelectMainDisplay(); }

        private void RestoreWindowPlacement()
        {
            if (!_config.WindowPlacementSaved) return;
            if (!ConfigStore.IsValidGeometry(_config.WindowLeft, _config.WindowTop,
                _config.WindowWidth, _config.WindowHeight)) return;

            Width = Math.Max(MinWidth, _config.WindowWidth);
            Height = Math.Max(MinHeight, _config.WindowHeight);
            Left = _config.WindowLeft;
            Top = _config.WindowTop;
            WindowStartupLocation = WindowStartupLocation.Manual;
            _lastNonMinimizedWasMaximized = _config.WindowMaximized;
            if (_config.WindowMaximized) WindowState = WindowState.Maximized;
        }

        private void OnWindowSourceInitialized(object sender, EventArgs e)
        {
            // GetWindowRect and Screen.WorkingArea both use device pixels.
            // This avoids comparing WPF DIPs with Win32 pixels on high-DPI displays.
            try
            {
                if (_config.WindowPlacementSaved)
                {
                    IntPtr handle = new WindowInteropHelper(this).Handle;
                    NativeRect native;
                    if (GetWindowRect(handle, out native))
                    {
                        Drawing.Rectangle bounds = Drawing.Rectangle.FromLTRB(
                            native.Left, native.Top, native.Right, native.Bottom);
                        bool enoughVisible = false;
                        foreach (Forms.Screen screen in Forms.Screen.AllScreens)
                        {
                            Drawing.Rectangle intersection = Drawing.Rectangle.Intersect(
                                bounds, screen.WorkingArea);
                            if (intersection.Width >= 100 && intersection.Height >= 75)
                            {
                                enoughVisible = true;
                                break;
                            }
                        }
                        if (!enoughVisible)
                        {
                            // Saved monitor has been unplugged or its layout has changed.
                            // Keep the saved size when possible, but return to the primary screen.
                            Rect work = SystemParameters.WorkArea;
                            WindowState = WindowState.Normal;
                            Width = Math.Min(Math.Max(MinWidth, Width), Math.Max(MinWidth, work.Width - 30));
                            Height = Math.Min(Math.Max(MinHeight, Height), Math.Max(MinHeight, work.Height - 30));
                            Left = work.Left + Math.Max(0, (work.Width - Width) / 2);
                            Top = work.Top + Math.Max(0, (work.Height - Height) / 2);
                        }
                    }
                }
            }
            catch (Exception ex) { ConfigStore.Log(ex); }
            RegisterGlobalShortcut(sender, e);
            QueueCanvasMonitorRefresh();
        }

        private string CurrentCanvasMonitorKey()
        {
            if (!IsVisible || WindowState == WindowState.Minimized) return null;
            try
            {
                IntPtr handle = new WindowInteropHelper(this).Handle;
                if (handle == IntPtr.Zero) return null;
                Forms.Screen screen = Forms.Screen.FromHandle(handle);
                PresentationSource source = PresentationSource.FromVisual(this);
                if (source == null || source.CompositionTarget == null) return null;
                Matrix transform = source.CompositionTarget.TransformToDevice;
                return FreeCanvasLayout.MonitorKey(screen.DeviceName, screen.Bounds.Width, screen.Bounds.Height,
                    (int)Math.Round(transform.M11 * 96), (int)Math.Round(transform.M22 * 96));
            }
            catch (Exception ex) { ConfigStore.Log(ex); return null; }
        }

        private void QueueCanvasMonitorRefresh()
        {
            if (_canvasMonitorRefreshQueued || Dispatcher.HasShutdownStarted) return;
            _canvasMonitorRefreshQueued = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate {
                _canvasMonitorRefreshQueued = false;
                RefreshCanvasMonitor();
            }));
        }

        private void RefreshCanvasMonitor()
        {
            if (!_windowPlacementTrackingReady) return;
            RefreshWallpaperMonitor();
            ApplyCanvasMonitorKey(CurrentCanvasMonitorKey());
        }

        private void ApplyCanvasMonitorKey(string key)
        {
            if (key == null || String.Equals(key, _canvasMonitorKey, StringComparison.OrdinalIgnoreCase)) return;
            bool hadMonitorLayout = HasCanvasMonitorLayout(_config);
            _canvasMonitorKey = key;
            // A DPI or size change may keep using the shared arrangement. A
            // different saved monitor arrangement must never inherit this one.
            if (_fullscreenCanvasSnapshot != null && (hadMonitorLayout || HasCanvasMonitorLayout(_config)))
                ClearFullscreenCanvasSnapshot();
            if (_canvasBoard != null) RenderTiles();
        }

        private void OnWindowGeometryChanged(object sender, EventArgs e)
        {
            QueueCanvasMonitorRefresh();
            if (_fullscreenRestore != null || _fullscreenTransition)
            {
                QueueFullscreenMonitorRefresh();
                return;
            }
            if (!_windowPlacementTrackingReady || !_canSave || _windowPlacementSaveTimer == null)
                return;
            _windowPlacementSaveTimer.Stop();
            _windowPlacementSaveTimer.Start();
        }

        private void SaveWindowPlacement()
        {
            if (!_windowPlacementTrackingReady || !_canSave) return;
            try
            {
                // Never save borderless monitor dimensions as normal window geometry.
                // RestoreBounds retains last normal bounds even while minimized to tray.
                Rect bounds = _fullscreenRestore != null ? _fullscreenRestore.Normal :
                    WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
                if (!ConfigStore.IsValidGeometry(bounds.Left, bounds.Top,
                    bounds.Width, bounds.Height)) return;
                bool maximized = _fullscreenRestore != null ? _fullscreenRestore.Maximized :
                    WindowState == WindowState.Maximized ||
                    (WindowState == WindowState.Minimized && _lastNonMinimizedWasMaximized);
                AppConfig pending = _config.Copy();
                pending.WindowLeft = bounds.Left;
                pending.WindowTop = bounds.Top;
                pending.WindowWidth = bounds.Width;
                pending.WindowHeight = bounds.Height;
                pending.WindowMaximized = maximized;
                pending.WindowPlacementSaved = true;
                SaveConfigChanges(pending, false);
            }
            catch (Exception ex) { ConfigStore.Log(ex); }
        }

        private void OnApplicationSessionEnding(object sender, SessionEndingCancelEventArgs e)
        {
            // Windows logoff/shutdown must not be turned into "hide to tray".
            _sessionEnding = true;
        }

        private void OnWindowClosing(object sender, CancelEventArgs e)
        {
            if (_windowPlacementSaveTimer != null) _windowPlacementSaveTimer.Stop();
            SaveWindowPlacement();
            if (!_explicitExitRequested && !_sessionEnding &&
                _config != null && _config.CloseToTrayEnabled &&
                _trayIcon != null && _trayIcon.Visible && _trayIcon.Icon != null &&
                (Application.Current == null || !Application.Current.Dispatcher.HasShutdownStarted))
            {
                // Alt+F4 and the title-bar X both keep the application running.
                // If the tray icon is unavailable, Close is allowed to exit.
                e.Cancel = true;
                ExitShelfFullscreen();
                Hide();
                RefreshViewCommands();
            }
            if (!e.Cancel && !_sessionEnding && _config != null && _config.ShowWorkoutJournal)
            {
                bool cancel = false;
                CheckWorkoutDraft(this, ref cancel);
                e.Cancel = cancel;
            }
            if (!e.Cancel && _fullscreenRestore != null)
                ShelfDisplayNative.MarkFullscreen(new WindowInteropHelper(this).Handle, false);
        }

        private void OnWindowStateChanged(object sender, EventArgs e)
        {
            if (_fullscreenRestore != null || _fullscreenTransition)
            {
                QueueFullscreenMonitorRefresh();
                return;
            }
            if (WindowState != WindowState.Minimized)
                _lastNonMinimizedWasMaximized = WindowState == WindowState.Maximized;
            // Always use the ordinary Windows taskbar when the user minimizes.
            // Capture normal bounds, not the transient minimized state.
            if (WindowState == WindowState.Minimized && _windowPlacementSaveTimer != null)
            {
                _windowPlacementSaveTimer.Stop();
                SaveWindowPlacement();
            }
            else if (_windowPlacementTrackingReady) OnWindowGeometryChanged(sender, e);
        }

        private void RegisterGlobalShortcut(object sender, EventArgs e)
        {
            IntPtr handle = new WindowInteropHelper(this).Handle;
            _hwndSource = HwndSource.FromHwnd(handle);
            if (_hwndSource == null) return;
            _hwndSource.AddHook(GlobalHotKeyMessage);
            // A test profile must not take the global shortcut from the main instance.
            if (AppProfile.IsCustomDataDirectory) return;
            // MOD_CONTROL | MOD_ALT; VK_SPACE.
            _registeredHotkey = RegisterHotKey(handle, HotKeyId, 0x0002 | 0x0001, 0x20);
            if (!_registeredHotkey)
                ShowStatusMessage(UiLanguage.T("Ctrl+Alt+Space занято другой программой. Открывай AppShelf через трей.", "Ctrl+Alt+Space is used by another application. Open AppShelf from the tray."), true);
        }

        private IntPtr GlobalHotKeyMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == 0x0218) BackgroundPowerEvent(wParam.ToInt32()); // WM_POWERBROADCAST
            if (msg == 0x007E || msg == 0x02E0) // WM_DISPLAYCHANGE / WM_DPICHANGED
            {
                QueueCanvasMonitorRefresh();
                QueueFullscreenMonitorRefresh();
                Dispatcher.BeginInvoke(new Action(RefreshDisplaysAfterChange));
                // Leave DPI messages unhandled so WPF still scales its content.
            }
            else if (msg == 0x001A)
            {
                QueueFullscreenMonitorRefresh(); // WM_SETTINGCHANGE
                Dispatcher.BeginInvoke(new Action(RefreshDisplaysAfterChange));
            }
            if (msg == WmHotkey && wParam.ToInt32() == HotKeyId)
            {
                ToggleSelectedDisplay();
                handled = true;
            }
            return IntPtr.Zero;
        }

        private void OnClosed(object sender, EventArgs e)
        {
            _notificationNavigationClosed = true;
            StopBackgroundRotation();
            StopMusic();
            if (_nativeNotificationSession != null) { _nativeNotificationSession.Dispose(); _nativeNotificationSession = null; }
            NotificationAudio.CancelPendingCustomSound();
            StopAutomaticUpdateMonitor();
            StopPluginRuntime();
            if (Application.Current != null)
                Application.Current.SessionEnding -= OnApplicationSessionEnding;
            if (_windowPlacementSaveTimer != null) _windowPlacementSaveTimer.Stop();
            if (_automaticBackupTimer != null) _automaticBackupTimer.Stop();
            if (_statusMessageTimer != null) _statusMessageTimer.Stop();
            if (_statusPopup != null) _statusPopup.IsOpen = false;
            if (_weatherTimer != null) _weatherTimer.Stop();
            if (_weatherCacheExpiryTimer != null) _weatherCacheExpiryTimer.Stop();
            if (_pomodoroTimer != null) _pomodoroTimer.Stop();
            if (_countdownTimer != null) _countdownTimer.Stop();
            if (_tabataTimer != null) _tabataTimer.Stop();
            System.Threading.Interlocked.Increment(ref _tabataSoundGeneration);
            CloseTabataBalloon();
            if (_rdpTimer != null) _rdpTimer.Stop();
            StopReminders();
            if (_hwndSource != null)
            {
                if (_registeredHotkey) UnregisterHotKey(new WindowInteropHelper(this).Handle, HotKeyId);
                _hwndSource.RemoveHook(GlobalHotKeyMessage);
            }
            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                if (_trayIcon.ContextMenuStrip != null) _trayIcon.ContextMenuStrip.Dispose();
                _trayIcon.Dispose();
            }
            if (_trayDrawingIcon != null) _trayDrawingIcon.Dispose();
        }

        private void StartMonitors()
        {
            _weatherTimer = new DispatcherTimer { Interval = WeatherRefreshInterval() };
            _weatherTimer.Tick += delegate { RefreshWeather(); };
            _weatherTimer.Start();
            _pomodoroTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _pomodoroTimer.Tick += delegate { TickPomodoro(); };
            _pomodoroTimer.Start();
            UpdateCountdownAvailability();
            _rdpTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _rdpTimer.Tick += delegate { TickRdpKeepAwake(); };
            ResetAntiIdleTimer();
            StartReminderTimer();
            UpdatePomodoroUi();
            UpdateCountdownUi();
            UpdateRdpStatus();
            RefreshWeather();
        }

        private void UpdateMonitorVisibility()
        {
            _weatherChip.Visibility = _config.ShowWeather ? Visibility.Visible : Visibility.Collapsed;
            _pomodoroChip.Visibility = _config.ShowPomodoro ? Visibility.Visible : Visibility.Collapsed;
            _countdownChip.Visibility = _config.ShowCountdownTimer != false ? Visibility.Visible : Visibility.Collapsed;
            _rdpChip.Visibility = _config.RdpKeepAwake ? Visibility.Visible : Visibility.Collapsed;
            // Reminders remain available even if all optional status monitors are hidden.
            _monitorBorder.Visibility = Visibility.Visible;
            ApplyBottomPanelMode();
        }

        private static readonly string[] BottomPanelKeys = new string[]
        {
            "network1", "network2", "route", "weather", "timers", "rdp", "reminders", "music"
        };

        // The order editor is hosted in the footer itself. It uses a draft so
        // dragging never invokes an indicator or writes partial settings.
        private static readonly DependencyProperty BottomOrderKeyProperty =
            DependencyProperty.RegisterAttached("BottomOrderKey", typeof(string), typeof(MainWindow),
                new PropertyMetadata(null));
        private static readonly string[] DefaultBottomOrder = { "weather", "timers", "rdp", "reminders" };
        private const string BottomOrderDragFormat = "AppShelf.BottomOrder";
        private StackPanel _bottomOrderEditor;
        private WrapPanel _bottomOrderCards;
        private List<string> _bottomOrderDraft;
        private string _bottomOrderSelected;
        private bool _bottomOrderReset;
        private Button _bottomOrderLeft, _bottomOrderRight;

        internal static void SetBottomOrderKey(DependencyObject element, string key)
        { element.SetValue(BottomOrderKeyProperty, key); }

        internal static string GetBottomOrderKey(DependencyObject element)
        { return (string)element.GetValue(BottomOrderKeyProperty); }

        private static readonly DependencyProperty BottomIndicatorSummaryProperty =
            DependencyProperty.RegisterAttached("BottomIndicatorSummary", typeof(string), typeof(MainWindow),
                new PropertyMetadata(null));

        internal static void SetBottomIndicatorSummary(DependencyObject element, string summary)
        { element.SetValue(BottomIndicatorSummaryProperty, summary); }

        internal static TextBlock CreateBottomOverflowLabel(FrameworkElement card, string fallback)
        {
            TextBlock header = new TextBlock { Text = fallback, MaxWidth = 420, TextWrapping = TextWrapping.Wrap };
            if (card.GetValue(BottomIndicatorSummaryProperty) is string)
                header.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding {
                    Source = card, Path = new PropertyPath(BottomIndicatorSummaryProperty), Mode = System.Windows.Data.BindingMode.OneWay });
            else
            {
                Button button = card as Button;
                TextBlock label = button == null ? null : button.Content as TextBlock;
                if (label != null)
                    header.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Text") {
                        Source = label, Mode = System.Windows.Data.BindingMode.OneWay });
            }
            return header;
        }

        internal static string PluginBottomOrderKey(string pluginId, string widgetId)
        { return "plugin:" + pluginId + "/" + widgetId; }

        // Preserve the first former timer position and collapse duplicate legacy IDs.
        private static string NormalizeTimerIndicatorKey(string key)
        { return key == "pomodoro" || key == "countdown" ? "timers" : key; }

        internal static List<string> NormalizeBottomIndicatorOrder(List<string> keys)
        {
            if (keys == null) return null;
            List<string> result = new List<string>();
            foreach (string rawKey in keys)
            {
                string key = NormalizeTimerIndicatorKey(rawKey);
                if (result.Count >= 128) break;
                if (String.IsNullOrEmpty(key) || key.Length > 512 || result.Contains(key)) continue;
                if (Array.IndexOf(DefaultBottomOrder, key) >= 0 || key == "updates" || key == "music" ||
                    (key.StartsWith("plugin:", StringComparison.Ordinal) && key.IndexOf('/') > 7))
                    result.Add(key);
            }
            return result.Count == 0 ? null : result;
        }

        private List<string> KnownBottomOrder(bool compact)
        {
            List<string> keys = new List<string>();
            if (compact)
                foreach (string key in BottomPanelFavorites(_config))
                    if (!IsLegacyNetworkKey(key) && !keys.Contains(key)) keys.Add(key);
            foreach (string key in DefaultBottomOrder)
                if (!keys.Contains(key)) keys.Add(key);
            if ((_config.MusicEnabled || (_config.BottomIndicatorOrder != null && _config.BottomIndicatorOrder.Contains("music"))) &&
                !keys.Contains("music")) keys.Add("music");
            if (_config.WidgetIndicators != null)
                foreach (PluginWidgetPlacementConfig p in _config.WidgetIndicators)
                    if (p != null)
                    {
                        string key = PluginBottomOrderKey(p.PluginId, p.WidgetId);
                        if (!keys.Contains(key)) keys.Add(key);
                    }
            keys.Add("updates");
            return keys;
        }

        // Keep positions of temporarily hidden elements, append newly known IDs,
        // and discard obsolete placements when an order is explicitly saved.
        internal static List<string> MergeBottomOrder(IList<string> saved, IList<string> known)
        {
            List<string> result = new List<string>();
            if (saved != null)
                foreach (string rawKey in saved)
                {
                    string key = known.Contains("timers") ? NormalizeTimerIndicatorKey(rawKey) : rawKey;
                    if (known.Contains(key) && !result.Contains(key)) result.Add(key);
                }
            foreach (string key in known)
                if (!result.Contains(key)) result.Add(key);
            return result;
        }

        // Settings edits only the built-in rows. Swap their slots, leaving
        // plugin, update and temporarily unavailable indicators in place.
        internal static List<string> ReplaceBottomSlots(List<string> order, List<string> rows)
        {
            List<string> result = new List<string>(order);
            foreach (string key in rows)
                if (!result.Contains(key)) result.Add(key);
            int next = 0;
            for (int i = 0; i < result.Count; i++)
                if (rows.Contains(result[i])) result[i] = rows[next++];
            return result;
        }

        private void SortBottomIndicatorPanel(WrapPanel panel, bool compact)
        {
            if (panel == null || _config == null || panel.Children.Count < 2) return;
            List<string> order = MergeBottomOrder(_config.BottomIndicatorOrder, KnownBottomOrder(compact));
            // Do not use the expanded built-in order to change legacy compact favorites.
            List<UIElement> cards = new List<UIElement>();
            List<int> slots = new List<int>();
            for (int i = 0; i < panel.Children.Count; i++)
                if (GetBottomOrderKey(panel.Children[i]) != null)
                {
                    cards.Add(panel.Children[i]);
                    slots.Add(i);
                }
            // Stable sort by known position; unknown IDs retain their original order.
            for (int i = 1; i < cards.Count; i++)
            {
                UIElement card = cards[i];
                int rank = order.IndexOf(GetBottomOrderKey(card));
                if (rank < 0) rank = Int32.MaxValue;
                int j = i;
                while (j > 0)
                {
                    int previous = order.IndexOf(GetBottomOrderKey(cards[j-1]));
                    if (previous < 0) previous = Int32.MaxValue;
                    if (previous <= rank) break;
                    cards[j] = cards[j-1]; j--;
                }
                cards[j] = card;
            }
            // Avoid reparenting if the order has not changed, preserving focus.
            for (int i = 0; i < cards.Count; i++)
            {
                if (panel.Children[slots[i]] == cards[i]) continue;
                int current = panel.Children.IndexOf(cards[i]);
                UIElement displaced = panel.Children[slots[i]];
                panel.Children.RemoveAt(current);
                panel.Children.RemoveAt(slots[i]);
                panel.Children.Insert(slots[i], cards[i]);
                panel.Children.Insert(current, displaced);
            }
        }

        private string BottomOrderCaption(string key)
        {
            if (key == "updates") return UiLanguage.T("Обновления", "Updates");
            if (_config.WidgetIndicators != null)
                foreach (PluginWidgetPlacementConfig p in _config.WidgetIndicators)
                    if (p != null && PluginBottomOrderKey(p.PluginId, p.WidgetId) == key)
                        return String.IsNullOrWhiteSpace(p.Title) ? p.WidgetId : p.Title;
            return BottomIndicatorName(key);
        }

        private bool BottomOrderHidden(string key)
        {
            if (key == "updates") return AutomaticUpdateCount == 0;
            if (key.StartsWith("plugin:", StringComparison.Ordinal)) return false;
            return !BottomIndicatorEnabled(key) || !BottomPanelFavorites(_config).Contains(key);
        }

        private void BeginBottomOrderEdit()
        {
            if (!_canSave || _bottomOrderDraft != null || _monitorBorder == null) return;
            bool compact = true;
            _bottomOrderDraft = MergeBottomOrder(_config.BottomIndicatorOrder, KnownBottomOrder(compact));
            _bottomOrderSelected = _bottomOrderDraft.Count == 0 ? null : _bottomOrderDraft[0];
            _bottomOrderReset = false;
            _bottomOrderEditor = new StackPanel { Tag = "BottomOrderEditor" };
            _bottomOrderEditor.Children.Add(Text(UiLanguage.T("Порядок индикаторов · перетащите карточку или используйте стрелки",
                "Indicator order · drag a card or use the arrow buttons"), 12, WhiteBrush));
            _bottomOrderEditor.Children.Add(Text(UiLanguage.T("Скрытые показатели сохраняют место.",
                "Hidden indicators retain their positions."), 11, MutedBrush));
            _bottomOrderCards = new WrapPanel { Margin = new Thickness(0, 7, 0, 4) };
            _bottomOrderEditor.Children.Add(_bottomOrderCards);
            WrapPanel actions = new WrapPanel();
            _bottomOrderLeft = ActionButton("←", false);
            _bottomOrderRight = ActionButton("→", false);
            _bottomOrderLeft.ToolTip = UiLanguage.T("Переместить влево", "Move left");
            _bottomOrderRight.ToolTip = UiLanguage.T("Переместить вправо", "Move right");
            System.Windows.Automation.AutomationProperties.SetName(_bottomOrderLeft, (string)_bottomOrderLeft.ToolTip);
            System.Windows.Automation.AutomationProperties.SetName(_bottomOrderRight, (string)_bottomOrderRight.ToolTip);
            _bottomOrderLeft.Click += delegate { ShiftBottomOrder(-1); };
            _bottomOrderRight.Click += delegate { ShiftBottomOrder(1); };
            Button reset = ActionButton(UiLanguage.T("Сбросить", "Reset"), false);
            reset.Click += delegate
            {
                _bottomOrderReset = true;
                _bottomOrderDraft = KnownBottomOrder(compact);
                _bottomOrderSelected = _bottomOrderDraft[0];
                RenderBottomOrderDraft();
            };
            Button save = ActionButton(UiLanguage.T("Готово", "Done"), true);
            save.Tag = "BottomOrderSave";
            save.Click += delegate { SaveBottomOrderDraft(); };
            Button cancel = ActionButton(UiLanguage.T("Отмена", "Cancel"), false);
            cancel.Tag = "BottomOrderCancel";
            cancel.Click += delegate { EndBottomOrderEdit(); };
            foreach (Button button in new Button[] { _bottomOrderLeft, _bottomOrderRight, reset, save, cancel })
            { button.Margin = new Thickness(0, 0, 8, 4); actions.Children.Add(button); }
            _bottomOrderEditor.Children.Add(actions);
            _monitorBorder.Child = _bottomOrderEditor;
            RenderBottomOrderDraft();
        }

        private void RenderBottomOrderDraft()
        {
            if (_bottomOrderCards == null || _bottomOrderDraft == null) return;
            _bottomOrderCards.Children.Clear();
            foreach (string id in _bottomOrderDraft)
            {
                string key = id;
                bool hidden = BottomOrderHidden(key);
                Button card = ActionButton("⠿  " + BottomOrderCaption(key) +
                    (hidden ? UiLanguage.T(" (скрыт)", " (hidden)") : ""), false);
                card.Tag = key;
                card.AllowDrop = true;
                card.Cursor = Cursors.SizeAll;
                card.Margin = new Thickness(0, 0, 5, 5);
                card.ToolTip = UiLanguage.T("Перетащить для изменения порядка", "Drag to reorder");
                if (key == _bottomOrderSelected) card.BorderBrush = AccentBrush;
                if (hidden) card.Foreground = MutedBrush;
                Border target = new Border { Child = card, AllowDrop = true, Background = Brushes.Transparent,
                    BorderBrush = Brushes.Transparent, BorderThickness = new Thickness(3, 0, 0, 0) };
                Point start = new Point();
                bool armed = false;
                card.PreviewMouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e)
                { armed = true; start = e.GetPosition(card); };
                card.PreviewMouseLeftButtonUp += delegate { armed = false; };
                card.PreviewMouseMove += delegate(object sender, MouseEventArgs e)
                {
                    if (!armed || e.LeftButton != MouseButtonState.Pressed) { armed = false; return; }
                    Point point = e.GetPosition(card);
                    if (Math.Abs(point.X-start.X) < SystemParameters.MinimumHorizontalDragDistance &&
                        Math.Abs(point.Y-start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                    armed = false;
                    e.Handled = true;
                    if (card.IsMouseCaptured) card.ReleaseMouseCapture();
                    try
                    {
                        DragDrop.DoDragDrop(card, new DataObject(BottomOrderDragFormat, key), DragDropEffects.Move);
                    }
                    catch (Exception ex)
                    {
                        ShowError(UiLanguage.T("Не удалось переместить индикатор перетаскиванием.", "Could not move the indicator by dragging."), ex);
                    }
                    finally { ClearBottomOrderDragPreview(); }
                };
                card.Click += delegate { _bottomOrderSelected = key; UpdateBottomOrderSelection(); };
                card.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
                {
                    if (e.Key != Key.Left && e.Key != Key.Right) return;
                    e.Handled = true; _bottomOrderSelected = key;
                    ShiftBottomOrder(e.Key == Key.Left ? -1 : 1);
                    foreach (Border item in _bottomOrderCards.Children)
                    {
                        Button child = item.Child as Button;
                        if (child != null && Object.Equals(child.Tag, key)) { child.Focus(); break; }
                    }
                };
                _bottomOrderCards.Children.Add(target);
            }
            UpdateBottomOrderSelection();
        }

        private void ClearBottomOrderDragPreview()
        {
            if (_bottomOrderCards == null) return;
            foreach (Border item in _bottomOrderCards.Children)
                item.BorderBrush = Brushes.Transparent;
        }

        // The window owns the tunneling drag events. Dispatch footer drags here,
        // before tile/group/file handlers consume PreviewDragOver and PreviewDrop.
        private bool HandleBottomOrderDrag(DragEventArgs e, bool drop)
        {
            if (!e.Data.GetDataPresent(BottomOrderDragFormat, false)) return false;
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            ClearBottomOrderDragPreview();
            if (!_canSave || _bottomOrderDraft == null || _bottomOrderCards == null ||
                (e.AllowedEffects & DragDropEffects.Move) == 0) return true;

            string source = e.Data.GetData(BottomOrderDragFormat, false) as string;
            if (source == null || !_bottomOrderDraft.Contains(source)) return true;
            DependencyObject current = e.OriginalSource as DependencyObject;
            while (current != null && !Object.ReferenceEquals(current, this))
            {
                Border target = current as Border;
                if (target != null && Object.ReferenceEquals(target.Parent, _bottomOrderCards))
                {
                    Button card = target.Child as Button;
                    string key = card == null ? null : card.Tag as string;
                    if (key == null || key == source || !_bottomOrderDraft.Contains(key)) return true;
                    bool after = e.GetPosition(target).X >= target.ActualWidth / 2;
                    if (drop)
                    {
                        if (MoveBottomOrderDraft(source, key, after)) e.Effects = DragDropEffects.Move;
                    }
                    else
                    {
                        target.BorderThickness = after ? new Thickness(0, 0, 3, 0) : new Thickness(3, 0, 0, 0);
                        target.BorderBrush = AccentBrush;
                        e.Effects = DragDropEffects.Move;
                    }
                    return true;
                }
                current = FindVisualAncestor(current);
            }
            return true; // Footer payloads must never reach the generic drop handlers.
        }

        private void UpdateBottomOrderSelection()
        {
            if (_bottomOrderDraft == null || _bottomOrderCards == null) return;
            int index = _bottomOrderDraft.IndexOf(_bottomOrderSelected);
            _bottomOrderLeft.IsEnabled = index > 0;
            _bottomOrderRight.IsEnabled = index >= 0 && index < _bottomOrderDraft.Count-1;
            foreach (Border item in _bottomOrderCards.Children)
            {
                Button card = (Button)item.Child;
                card.BorderBrush = Object.Equals(card.Tag, _bottomOrderSelected) ? AccentBrush : StrokeBrush;
            }
        }

        private bool MoveBottomOrderDraft(string source, string target, bool after)
        {
            if (_bottomOrderDraft == null || source == null || target == null || source == target ||
                !_bottomOrderDraft.Contains(source) || !_bottomOrderDraft.Contains(target)) return false;
            _bottomOrderDraft.Remove(source);
            _bottomOrderDraft.Insert(_bottomOrderDraft.IndexOf(target) + (after ? 1 : 0), source);
            _bottomOrderSelected = source; _bottomOrderReset = false;
            RenderBottomOrderDraft(); return true;
        }

        private void ShiftBottomOrder(int delta)
        {
            if (_bottomOrderDraft == null) return;
            int index = _bottomOrderDraft.IndexOf(_bottomOrderSelected);
            int next = index + delta;
            if (index < 0 || next < 0 || next >= _bottomOrderDraft.Count) return;
            MoveBottomOrderDraft(_bottomOrderSelected, _bottomOrderDraft[next], delta > 0);
        }

        private bool SaveBottomOrderDraft()
        {
            if (_bottomOrderDraft == null || !_canSave) return false;
            AppConfig pending = _config.Copy();
            pending.BottomIndicatorOrder = _bottomOrderReset ? null :
                MergeBottomOrder(_bottomOrderDraft, KnownBottomOrder(true));
            if (!SaveConfigChanges(pending)) return false;
            EndBottomOrderEdit();
            return true;
        }

        private void EndBottomOrderEdit()
        {
            if (_bottomOrderDraft == null) return;
            _monitorBorder.Child = _bottomPanelLayout;
            _bottomOrderDraft = null; _bottomOrderEditor = null; _bottomOrderCards = null;
            _bottomOrderLeft = null; _bottomOrderRight = null;
            ApplyBottomPanelMode();
        }

        private string BottomIndicatorName(string key)
        {
            switch (key)
            {
                case "weather": return UiLanguage.T("Погода", "Weather");
                case "music": return UiLanguage.T("Музыка", "Music");
                case "timers": return UiLanguage.T("Таймеры", "Timers");
                case "pomodoro": return UiLanguage.T("Помодоро", "Pomodoro");
                case "countdown": return UiLanguage.T("Таймер", "Timer");
                case "rdp": return UiLanguage.T("Антипростой", "Keep awake");
                default: return UiLanguage.T("Напоминания", "Reminders");
            }
        }

        // Legacy favorite IDs remain serialized for migration and downgrade.
        private static bool IsLegacyNetworkKey(string key)
        { return key == "network1" || key == "network2" || key == "route"; }

        private static List<string> BottomPanelCategories(AppConfig config)
        {
            string[] defaults = new string[] { "network", "weather", "time" };
            if (config == null || config.BottomPanelCategories == null)
                return new List<string>(defaults);
            List<string> enabled = new List<string>();
            foreach (string category in defaults)
                if (config.BottomPanelCategories.Contains(category)) enabled.Add(category);
            // Older or damaged settings must never leave an unusable empty panel.
            return enabled.Count == 0 ? new List<string>(defaults) : enabled;
        }

        private static List<string> BottomPanelFavorites(AppConfig config)
        {
            List<string> result = new List<string>();
            // Migrate the active legacy mode rather than treating its inactive
            // favorites as visibility settings. Compact profiles retain their list.
            IList<string> choices;
            if (config == null || (config.BottomPanelMode != "compact" && config.BottomPanelMode != "categories"))
                choices = DefaultBottomOrder;
            else if (config.BottomPanelMode == "categories")
            {
                List<string> categories = BottomPanelCategories(config);
                List<string> selected = new List<string>();
                if (categories.Contains("weather")) selected.Add("weather");
                if (categories.Contains("time")) selected.AddRange(new string[] { "pomodoro", "countdown", "reminders" });
                if (categories.Contains("network")) selected.Add("rdp");
                choices = selected;
            }
            else
                choices = config.BottomPanelFavorites ?? (IList<string>)new string[] { "route", "weather", "countdown", "reminders" };
            foreach (string rawKey in choices)
            {
                string key = NormalizeTimerIndicatorKey(rawKey);
                if (Array.IndexOf(BottomPanelKeys, key) >= 0 && !result.Contains(key))
                    result.Add(key);
            }
            if (config != null && config.MusicEnabled && (config.BottomPanelMode != "compact" || config.BottomPanelFavorites == null) &&
                !result.Contains("music")) result.Add("music");
            return result;
        }

        private bool BottomIndicatorEnabled(string key)
        {
            switch (key)
            {
                case "network1": case "network2": case "route": return false;
                case "weather": return _config.ShowWeather;
                case "music": return MusicActive;
                case "pomodoro": return _config.ShowPomodoro;
                case "countdown": return _config.ShowCountdownTimer != false;
                case "rdp": return _config.RdpKeepAwake;
                default: return true;
            }
        }

        private TextBlock BottomIndicatorText(string key)
        {
            switch (key)
            {
                case "weather": return _weather;
                case "timers": return _timersText;
                case "pomodoro": return _pomodoro;
                case "countdown": return _countdownText;
                case "rdp": return _rdpStatus;
                default: return _remindersChipText;
            }
        }

        // Only direct clicks on a bottom-panel indicator toggle the module window.
        // Other entry points keep their existing activate-or-open behaviour.
        private void ToggleBottomModuleWindow(string key)
        {
            if (key == "timers" || key == "countdown" || key == "pomodoro")
            {
                if (_timersWindow != null && _timersWindow.IsVisible &&
                    (key == "timers" || _timerTabs.SelectedItem == (key == "pomodoro" ? _pomodoroTab : _countdownTab)))
                {
                    _timersWindow.Close();
                    return;
                }
                if (key == "timers")
                {
                    if ((!CountdownActive && !PomodoroActive && _tabataEngine.Active) ||
                        (_config.ShowCountdownTimer == false && !_config.ShowPomodoro))
                        key = "tabata";
                    else if (_config.ShowCountdownTimer == false || (PomodoroActive && !CountdownActive))
                        key = "pomodoro";
                    else key = "countdown";
                }
                if (key == "pomodoro") ShowPomodoroWindow();
                else if (key == "tabata") ShowTabataWindow();
                else ShowCountdownWindow();
                return;
            }
            Window opened = key == "weather" ? (Window)_forecastWindow :
                key == "reminders" ? _remindersWindow : null;
            if (opened != null && opened.IsVisible)
            {
                opened.Close();
                return;
            }
            if (IsLegacyNetworkKey(key)) return;
            if (key == "weather") ShowForecastWindow();
            else if (key == "rdp") ShowSettingsSection("windows");
            else ShowRemindersWindow();
        }

        private Button BottomIndicatorButton(string key, bool compact)
        {
            // A single adaptive row uses full bound text with ellipsis and a tooltip.
            bool reminder = key == "reminders";
            bool multiline = !compact && key == "weather";
            TextBlock label = new TextBlock
            {
                FontSize = compact ? 11 : 12,
                Foreground = WhiteBrush,
                TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
                TextTrimming = multiline || reminder ? TextTrimming.None : TextTrimming.CharacterEllipsis,
                MaxWidth = reminder ? Double.PositiveInfinity : compact ? (multiline || key == "timers" ? 210 : 145) : 310
            };
            if (key == "rdp")
            {
                Run value = new Run();
                value.SetBinding(Run.TextProperty, new System.Windows.Data.Binding("Text")
                { Source = _rdpStatusValue, Mode = System.Windows.Data.BindingMode.OneWay });
                FormatAntiIdleIndicator(label, value);
            }
            else
                label.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Text")
                {
                    Source = BottomIndicatorText(key),
                    Mode = System.Windows.Data.BindingMode.OneWay
                });
            Button button = ActionButton("", false);
            FluentUi.ApplyMainFooterButton(button);
            button.Content = label;
            if (key != "rdp")
                label.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding("Foreground")
                { Source = BottomIndicatorText(key), Mode = System.Windows.Data.BindingMode.OneWay });
            button.ToolTip = BottomIndicatorName(key) + UiLanguage.T(". Нажми для открытия инструмента.", ". Click to open the tool.");
            if (reminder) AttachReminderChipDetails(button);
            else if (key != "weather")
                button.SetBinding(FrameworkElement.ToolTipProperty, new System.Windows.Data.Binding("Text") { Source = label });
            if (key == "weather")
                button.SetBinding(FrameworkElement.ToolTipProperty, new System.Windows.Data.Binding("ToolTip")
                {
                    Source = _weather, Mode = System.Windows.Data.BindingMode.OneWay,
                    TargetNullValue = button.ToolTip
                });
            button.Margin = BottomIndicatorMargin;
            button.MinHeight = BottomIndicatorHeight;
            button.Click += delegate
            {
                if (key == "timers" && _tabataEngine.Active && (CountdownActive || PomodoroActive))
                {
                    button.ContextMenu.PlacementTarget = button;
                    button.ContextMenu.IsOpen = true;
                    return;
                }
                ToggleBottomModuleWindow(key);
            };
            SetBottomOrderKey(button, key);
            AttachBottomIndicatorMenu(button, key, compact);
            return button;
        }

        private void InitializeBottomPanelLayouts()
        {
            _monitorBorder.Child = null;
            _bottomPanelLayout = new StackPanel();
            _monitorBorder.Child = _bottomPanelLayout;

            Button overflow = ActionButton("", false);
            _panelOverflowButton = overflow;
            FluentUi.ApplyMainFooterButton(overflow);
            overflow.MinHeight = BottomIndicatorHeight;
            overflow.Tag = "AdaptiveFooterOverflow";
            overflow.Margin = new Thickness(0);
            AdaptiveFooterStrip adaptive = new AdaptiveFooterStrip(overflow,
                delegate(int count) { return UiLanguage.T("Ещё ", "More ") + count; }, BottomIndicatorHeight);
            adaptive.OverflowRequested += delegate(IList<UIElement> items)
            {
                ContextMenu overflowMenu = new ContextMenu();
                foreach (UIElement element in items)
                {
                    FrameworkElement card = element as FrameworkElement;
                    if (card == null || card.ContextMenu == null) continue;
                    string key = GetBottomOrderKey(card);
                    string caption = key == null ? UiLanguage.T("Индикатор", "Indicator") : BottomOrderCaption(key);
                    MenuItem entry = new MenuItem { Header = CreateBottomOverflowLabel(card, caption) };
                    entry.Click += delegate
                    {
                        Dispatcher.BeginInvoke(new Action(delegate
                        {
                            if (card.Parent != adaptive) return;
                            ContextMenu source = card.ContextMenu;
                            if (source == null) return;
                            RoutedEventHandler closed = null;
                            closed = delegate
                            {
                                source.Closed -= closed;
                                source.ClearValue(ContextMenu.PlacementTargetProperty);
                                source.ClearValue(ContextMenu.PlacementProperty);
                            };
                            source.Closed += closed;
                            source.PlacementTarget = overflow;
                            source.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
                            source.IsOpen = true;
                        }));
                    };
                    overflowMenu.Items.Add(entry);
                }
                overflowMenu.PlacementTarget = overflow;
                overflowMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
                overflowMenu.IsOpen = true;
            };
            _bottomCompactItems = adaptive;
            DockPanel footerRow = new DockPanel { LastChildFill = true };
            _bottomIndicatorRow = footerRow;
            FluentUi.ApplyMainFooterReadability(footerRow, NormalizeBottomPanelOpacity(_config.BottomPanelOpacity) < 65);
            footerRow.Children.Add(adaptive);
            _bottomPanelLayout.Children.Add(footerRow);

            ContextMenu menu = new ContextMenu();
            MenuItem configure = new MenuItem { Header = UiLanguage.T("Состав, порядок и настройки панели…", "Panel contents, order and settings…") };
            configure.Click += delegate { ShowSettingsSection("appearance-panel"); };
            menu.Items.Add(configure);
            MenuItem reorder = new MenuItem { Header = UiLanguage.T("Изменить порядок индикаторов…", "Reorder indicators…") };
            reorder.Click += delegate { BeginBottomOrderEdit(); };
            menu.Items.Add(reorder);
            MenuItem indicator = new MenuItem { Header = UiLanguage.T("Добавить индикатор плагина…", "Add plugin indicator…") };
            indicator.Click += delegate { ShowAddPluginIndicator(); };
            menu.Items.Add(indicator);
            menu.Opened += delegate { indicator.IsEnabled = _canSave; reorder.IsEnabled = _canSave && _bottomOrderDraft == null; };
            _footerBorder.ContextMenu = menu;
            _footerBorder.MouseRightButtonUp += delegate(object sender, MouseButtonEventArgs e)
            {
                // Indicator menus handle their own right-click first.
                if (e.Handled) return;
                e.Handled = true;
                menu.PlacementTarget = _footerBorder;
                menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
                menu.IsOpen = true;
            };
            menu.Closed += delegate
            {
                menu.ClearValue(ContextMenu.PlacementTargetProperty);
                menu.ClearValue(ContextMenu.PlacementProperty);
            };
        }

        private void ApplyBottomPanelMode()
        {
            if (_bottomPanelLayout == null || _config == null) return;
            // Preserve existing plugin instances and detach only obsolete built-ins.
            List<string> selected = BottomPanelFavorites(_config);
            UpdateTimersIndicator();
            List<UIElement> obsolete = new List<UIElement>();
            foreach (UIElement child in _bottomCompactItems.Children)
            {
                string key = GetBottomOrderKey(child);
                if (key == null)
                {
                    if (child is TextBlock) obsolete.Add(child);
                    continue;
                }
                if (key == "updates" || key.StartsWith("plugin:", StringComparison.Ordinal)) continue;
                if (!selected.Contains(key) || !BottomIndicatorEnabled(key)) obsolete.Add(child);
            }
            foreach (UIElement child in obsolete) _bottomCompactItems.Children.Remove(child);
            foreach (string key in selected)
            {
                if (!BottomIndicatorEnabled(key)) continue;
                bool exists = false;
                foreach (UIElement child in _bottomCompactItems.Children)
                    if (GetBottomOrderKey(child) == key) { exists = true; break; }
                if (!exists) _bottomCompactItems.Children.Add(key == "music"
                    ? (FrameworkElement)MusicIndicator() : BottomIndicatorButton(key, true));
            }
            if (_pluginWidgets != null) _pluginWidgets.AttachIndicatorPanel(_bottomCompactItems);
            DetachAutomaticUpdateIndicator();
            PlaceAutomaticUpdateIndicator();
            SortBottomIndicatorPanel(_bottomCompactItems, true);
            if (_bottomCompactItems.Children.Count == 1)
                _bottomCompactItems.Children.Add(Text(UiLanguage.T("Нет выбранных показателей", "No indicators selected"), 12, MutedBrush));
        }

        // Network availability is an expected state of a weather widget. Do
        // not treat it like a defect; malformed data and unexpected exceptions
        // still need their full stacks in error.log.
        private static bool IsExpectedWeatherNetworkFailure(Exception error, out bool tlsFailure)
        {
            tlsFailure = false;
            foreach (Exception current in WeatherCauses(error))
            {
                if (current is System.Security.Authentication.AuthenticationException)
                { tlsFailure = true; return true; }
                if (current is TimeoutException || current is OperationCanceledException || current is SocketException)
                    return true;
                var web = current as WebException;
                if (web == null) continue;
                tlsFailure = web.Status == WebExceptionStatus.SecureChannelFailure || web.Status == WebExceptionStatus.TrustFailure;
                return true;
            }
            return false;
        }

        // Follow AggregateException as well as standard InnerException chains.
        // Limit the walk so a malformed diagnostic cannot stall the UI.
        private static IEnumerable<Exception> WeatherCauses(Exception error)
        {
            var pending = new Queue<Exception>();
            if (error != null) pending.Enqueue(error);
            for (int visited = 0; pending.Count != 0 && visited < 32; visited++)
            {
                var current = pending.Dequeue();
                yield return current;
                var aggregate = current as AggregateException;
                if (aggregate != null)
                {
                    for (int index = 0; index < Math.Min(32, aggregate.InnerExceptions.Count); index++)
                        pending.Enqueue(aggregate.InnerExceptions[index]);
                }
                else if (current.InnerException != null) pending.Enqueue(current.InnerException);
            }
        }

        private static string WeatherErrorText(Exception error)
        {
            string ignored;
            return DescribeWeatherFailure(error, out ignored);
        }

        private static string DescribeWeatherFailure(Exception error, out string reason)
        {
            bool invalid = false;
            foreach (Exception current in WeatherCauses(error))
            {
                if (current is WeatherCacheExpiredException)
                { reason = "cache-expired"; return UiLanguage.T("сохранённые данные устарели", "cached data expired"); }
                if (current is TimeoutException)
                { reason = "timeout"; return UiLanguage.T("тайм-аут запроса", "request timed out"); }
                if (current is OperationCanceledException)
                { reason = "canceled"; return UiLanguage.T("запрос отменён", "request canceled"); }
                if (current is System.Security.Authentication.AuthenticationException)
                { reason = "tls"; return UiLanguage.T("ошибка TLS/HTTPS", "TLS/HTTPS error"); }
                var web = current as WebException;
                if (web != null)
                {
                    reason = "web:" + web.Status;
                    switch (web.Status)
                    {
                        case WebExceptionStatus.SecureChannelFailure:
                            return UiLanguage.T("ошибка TLS/HTTPS", "TLS/HTTPS error");
                        case WebExceptionStatus.TrustFailure:
                            return UiLanguage.T("неверный сертификат HTTPS", "invalid HTTPS certificate");
                        case WebExceptionStatus.NameResolutionFailure:
                        case WebExceptionStatus.ProxyNameResolutionFailure:
                            return UiLanguage.T("ошибка DNS", "DNS error");
                        case WebExceptionStatus.Timeout:
                            return UiLanguage.T("тайм-аут запроса", "request timed out");
                        case WebExceptionStatus.RequestCanceled:
                            return UiLanguage.T("запрос отменён", "request canceled");
                        case WebExceptionStatus.ProtocolError:
                            int? code = WeatherClient.WeatherHttpStatus(web);
                            if (!code.HasValue)
                                return UiLanguage.T("ошибка HTTP, код недоступен", "HTTP error, status unavailable");
                            reason = "http:" + code.Value.ToString(CultureInfo.InvariantCulture);
                            if (code == 429)
                                return UiLanguage.T("слишком много запросов (HTTP 429)", "rate limit (HTTP 429)");
                            return "HTTP " + code.Value.ToString(CultureInfo.InvariantCulture);
                        default:
                            return UiLanguage.T("нет соединения с сервисом", "cannot connect to service");
                    }
                }
                if (current is SocketException)
                { reason = "socket"; return UiLanguage.T("нет соединения с сервисом", "cannot connect to service"); }
                invalid |= current is InvalidDataException || current is System.Runtime.Serialization.SerializationException ||
                    current is FormatException || current is System.Xml.XmlException;
            }
            reason = invalid ? "invalid-response" : "unexpected";
            return invalid ? UiLanguage.T("некорректный ответ сервиса", "invalid service response") :
                UiLanguage.T("прогноз недоступен", "forecast unavailable");
        }

        private void LogWeatherFailure(Exception error, string provider, string reason)
        {
            DateTime now = DateTime.UtcNow;
            if (now - _weatherLogWindowUtc >= TimeSpan.FromHours(1) || now < _weatherLogWindowUtc)
            {
                _weatherLogWindowUtc = now;
                _weatherLoggedReasons.Clear();
            }
            // Small fixed budget and no server messages, URLs, bodies or user data.
            if (_weatherLoggedReasons.Count >= 12 || !_weatherLoggedReasons.Add(provider + "|" + reason)) return;
            string diagnostic = "Weather [" + provider + "] " + reason;
            if ((reason == "unexpected" || reason == "invalid-response") && error != null)
                diagnostic += " " + error.GetType().FullName + "\n" + (error.StackTrace ?? "");
            ConfigStore.Log(new InvalidOperationException(diagnostic));
        }

        private bool WeatherMatchesSettings(string city)
        {
            return _config.ShowWeather && _lastWeatherProvider == WeatherProviderKey(_config.WeatherProvider) &&
                String.Equals(_lastWeatherCity, city, StringComparison.OrdinalIgnoreCase);
        }

        private void UpdateForecastWindow()
        {
            UpdateFloatingShelves("weather");
            if (_pluginWidgets != null) _pluginWidgets.RefreshCoreWidget(CoreWidgetSource.Weather);
            if (_forecastWindow == null) return;
            string city = (_config.WeatherCity ?? "").Trim();
            bool matches = WeatherMatchesSettings(city);
            WeatherSnapshot relevant = matches ? _lastWeather : null;
            _forecastWindow.UpdateForecast(relevant, city,
                matches ? _lastWeatherError : null, _weatherPending && _config.ShowWeather,
                matches && _lastWeatherIsCached, _config.WeatherHighlights != false);
        }

        private void ShowForecastWindow()
        {
            if (String.IsNullOrWhiteSpace(_config.WeatherCity))
            {
                ShowSettingsSection("weather");
                return;
            }
            if (_forecastWindow != null)
            {
                if (_forecastWindow.WindowState == WindowState.Minimized)
                    _forecastWindow.WindowState = WindowState.Normal;
                _forecastWindow.Activate();
                return;
            }
            _forecastWindow = new WeatherForecastWindow(
                delegate { RefreshWeather(); }, delegate { ShowSettingsSection("weather"); });
            _forecastWindow.Owner = this;
            _forecastWindow.Closed += delegate { _forecastWindow = null; };
            UpdateForecastWindow();
            _forecastWindow.Show();
            if (_lastWeather == null && !_weatherPending) RefreshWeather();
        }

        private TimeSpan WeatherRefreshInterval()
        {
            // Outside the Nordic region MET Norway asks for no more than one request every 3 h.
            return _config.WeatherProvider == "metno" || String.IsNullOrEmpty(_config.WeatherProvider)
                ? TimeSpan.FromHours(3) : TimeSpan.FromMinutes(30);
        }

        private static string WeatherProviderKey(string provider)
        {
            return provider == "openmeteo" ? provider : "metno";
        }

        private void AttachBottomIndicatorMenu(FrameworkElement indicator, string key, bool compact)
        {
            ContextMenu menu = key == "weather" ? CreateWeatherContextMenu() : new ContextMenu();
            if (key == "timers")
            {
                MenuItem timer = MenuAction(UiLanguage.T("Обычный таймер", "Countdown"), delegate { ShowCountdownWindow(); });
                timer.Icon = LucideIcons.Icon("timer", 16, null);
                timer.IsEnabled = _config.ShowCountdownTimer != false;
                MenuItem pomodoro = MenuAction(UiLanguage.T("Помодоро", "Pomodoro"), delegate { ShowPomodoroWindow(); });
                pomodoro.IsEnabled = _config.ShowPomodoro;
                pomodoro.Icon = LucideIcons.Icon("clock", 16, null);
                MenuItem tabata = MenuAction(UiLanguage.T("Табата", "Tabata"), ShowTabataWindow);
                tabata.Icon = LucideIcons.Icon("dumbbell", 16, null);
                menu.Items.Add(timer);
                menu.Items.Add(pomodoro);
                menu.Items.Add(tabata);
                menu.Opened += delegate { timer.IsEnabled = _config.ShowCountdownTimer != false; pomodoro.IsEnabled = _config.ShowPomodoro; };
            }
            else if (key == "music") AddMusicMenu(menu);
            else if (key != "weather")
            {
                MenuItem open = MenuAction(UiLanguage.T("Открыть: ", "Open: ") + BottomIndicatorName(key),
                    delegate { ToggleBottomModuleWindow(key); });
                string icon = key == "reminders" ? "list-checks" : key == "rdp" ? "monitor-check" :
                    key == "pomodoro" ? "clock" : key == "countdown" ? "timer" : null;
                if (icon != null) open.Icon = LucideIcons.Icon(icon, 16, null);
                menu.Items.Add(open);
            }
            if (compact)
            {
                MenuItem hide = MenuAction(UiLanguage.T("Убрать из панели", "Remove from panel"), delegate
                {
                    AppConfig pending = _config.Copy();
                    pending.BottomPanelFavorites = BottomPanelFavorites(pending);
                    pending.BottomPanelMode = "compact";
                    pending.BottomPanelFavorites.Remove(key);
                    if (SaveConfigChanges(pending)) ApplyBottomPanelMode();
                });
                hide.Icon = LucideIcons.Icon("eye-off", 16, null);
                hide.IsEnabled = _canSave;
                menu.Items.Add(new Separator());
                menu.Items.Add(hide);
            }
            AttachBottomContextMenu(indicator, menu);
        }

        internal static void AttachBottomContextMenu(FrameworkElement indicator, ContextMenu menu)
        {
            indicator.ContextMenu = menu;
            // Open just the indicator's own menu on right click.
            // ContextMenu remains attached for the keyboard context-menu key.
            indicator.PreviewMouseRightButtonUp += delegate(object sender, MouseButtonEventArgs e)
            {
                if (e.ChangedButton != MouseButton.Right) return;
                e.Handled = true;
                menu.PlacementTarget = indicator;
                menu.IsOpen = true;
            };
        }

        private ContextMenu CreateWeatherContextMenu()
        {
            // Each indicator or workspace card gets its own menu and live provider checks.
            ContextMenu menu = new ContextMenu();
            MenuItem forecast = new MenuItem { Header = UiLanguage.T("Прогноз на неделю", "Weekly forecast") };
            forecast.Click += delegate { ShowForecastWindow(); };
            forecast.Icon = LucideIcons.Icon("calendar-days", 16, null);
            menu.Items.Add(forecast);
            MenuItem refresh = new MenuItem { Header = UiLanguage.T("Обновить погоду", "Refresh weather") };
            refresh.Click += delegate { RefreshWeather(); };
            refresh.Tag = "WidgetMenu:weather-refresh";
            refresh.Icon = LucideIcons.Icon("refresh-cw", 16, null);
            menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem { Header = UiLanguage.T("Источник погоды", "Weather source"), IsEnabled = false, Icon = LucideIcons.Icon("cloud", 16, null) });
            MenuItem met = new MenuItem { Header = "MET Norway", IsCheckable = true };
            MenuItem openMeteo = new MenuItem { Header = "Open-Meteo", IsCheckable = true };
            met.Click += delegate { SelectWeatherProvider("metno"); };
            openMeteo.Click += delegate { SelectWeatherProvider("openmeteo"); };
            menu.Items.Add(met);
            menu.Items.Add(openMeteo);
            menu.Opened += delegate
            {
                string current = WeatherProviderKey(_config.WeatherProvider);
                met.IsChecked = current == "metno";
                openMeteo.IsChecked = current == "openmeteo";
            };
            menu.Items.Add(new Separator());
            MenuItem city = new MenuItem { Header = UiLanguage.T("Изменить город", "Change city") };
            city.Click += delegate { ShowSettingsSection("weather"); };
            city.Icon = LucideIcons.Icon("map-pin", 16, null);
            menu.Items.Add(city);
            menu.Items.Add(refresh);
            return menu;
        }

        private void SelectWeatherProvider(string provider)
        {
            string selected = WeatherProviderKey(provider);
            if (WeatherProviderKey(_config.WeatherProvider) == selected) return;
            AppConfig pending = _config.Copy();
            pending.WeatherProvider = selected;
            if (!SaveConfigChanges(pending)) return;
            if (_weatherTimer != null) _weatherTimer.Interval = WeatherRefreshInterval();
            RefreshWeather();
        }


        private void ResetWeatherSnapshot()
        {
            _lastWeather = null;
            _lastWeatherSavedUtc = DateTime.MinValue;
            _lastWeatherIsCached = false;
            if (_weatherCacheExpiryTimer != null) _weatherCacheExpiryTimer.Stop();
        }

        private void SetWeatherSnapshot(WeatherSnapshot forecast, DateTime savedUtc, bool cached)
        {
            _lastWeather = forecast;
            _lastWeatherSavedUtc = savedUtc;
            _lastWeatherSuccessUtc = savedUtc;
            _lastWeatherIsCached = cached;
            if (_weatherCacheExpiryTimer == null)
            {
                _weatherCacheExpiryTimer = new DispatcherTimer();
                _weatherCacheExpiryTimer.Tick += delegate
                {
                    _weatherCacheExpiryTimer.Stop();
                    if (_lastWeather == null) return;
                    if (WeatherDiskCache.IsFresh(_lastWeatherSavedUtc, DateTime.UtcNow))
                    {
                        ScheduleWeatherExpiration();
                        return;
                    }
                    ResetWeatherSnapshot();
                    _lastWeatherError = UiLanguage.T("сохранённые данные устарели", "cached data expired");
                    _weather.Text = _weatherPending ? UiLanguage.T("Погода: обновление…", "Weather: refreshing…") : UiLanguage.T("Погода: ", "Weather: ") + _lastWeatherError;
                    _weather.ToolTip = UiLanguage.T("Последний полученный прогноз старше 24 часов.", "Last forecast is older than 24 hours.") + LastWeatherSuccessHint();
                    UpdateForecastWindow();
                };
            }
            ScheduleWeatherExpiration();
        }

        private void ScheduleWeatherExpiration()
        {
            _weatherCacheExpiryTimer.Stop();
            TimeSpan remaining = _lastWeatherSavedUtc.Add(WeatherDiskCache.Lifetime) - DateTime.UtcNow;
            _weatherCacheExpiryTimer.Interval = remaining > TimeSpan.Zero ? remaining : TimeSpan.FromMilliseconds(100);
            _weatherCacheExpiryTimer.Start();
        }

        private void ShowWeatherSnapshot()
        {
            if (_lastWeather == null) return;
            string saved = _lastWeather.UpdatedAt.ToString("dd.MM HH:mm");
            _weather.Text = _lastWeather.CompactSummary() +
                (_lastWeatherIsCached ? UiLanguage.T(" · сохранено", " · saved") : "");
            _weather.ToolTip = _lastWeather.Summary() + "\n" + (_lastWeatherIsCached
                ? UiLanguage.T("Сохранённые данные от ", "Cached data from ") + saved + ". " +
                  (String.IsNullOrWhiteSpace(_lastWeatherError)
                    ? UiLanguage.T("Ожидается обновление прогноза.", "Waiting for forecast refresh.")
                    : UiLanguage.T("Не удалось обновить: ", "Could not refresh: ") + _lastWeatherError + ".")
                : UiLanguage.T("Источник: ", "Source: ") + _lastWeather.Source + ".") +
                UiLanguage.T("\nДанные: ", "\nData: ") + _lastWeather.Source +
                UiLanguage.T(" (CC BY 4.0). Прогноз обработан AppShelf; ссылки на лицензии — в окне прогноза.", " (CC BY 4.0). Forecast processed by AppShelf; license links are in the forecast window.") +
                UiLanguage.T("\nНажми для прогноза на 7 дней. Правая кнопка — настройки города.", "\nClick for a 7-day forecast. Right-click for city settings.");
        }

        private string LastWeatherSuccessHint()
        {
            if (_lastWeatherSuccessUtc == DateTime.MinValue) return "";
            return UiLanguage.T("\nПоследнее успешное обновление: ", "\nLast successful update: ") +
                _lastWeatherSuccessUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm", CultureInfo.CurrentCulture);
        }

        private void SynchronizeWeatherSettings()
        {
            string city = (_config.WeatherCity ?? "").Trim();
            string provider = WeatherProviderKey(_config.WeatherProvider);
            if (String.Equals(city, _weatherSettingsCity, StringComparison.OrdinalIgnoreCase) &&
                provider == _weatherSettingsProvider && _config.ShowWeather == _weatherSettingsVisible) return;
            _weatherSettingsCity = city;
            _weatherSettingsProvider = provider;
            _weatherSettingsVisible = _config.ShowWeather;
            _weatherSettingsRevision++;
            ResetWeatherSnapshot();
            _lastWeatherCity = city;
            _lastWeatherProvider = provider;
            _lastWeatherError = null;
            WeatherSnapshot cached;
            _lastWeatherSuccessUtc = DateTime.MinValue;
            if (_config.ShowWeather && WeatherDiskCache.TryLoadWithLastSuccess(city, provider, DateTime.UtcNow, out cached, out _lastWeatherSuccessUtc))
            {
                SetWeatherSnapshot(cached, _lastWeatherSuccessUtc, true);
                // Successful MET responses count against the three-hour provider interval across restarts.
                if (provider == "metno" && !_metWeatherRequests.ContainsKey(city))
                    _metWeatherRequests[city] = _lastWeatherSuccessUtc;
                ShowWeatherSnapshot();
            }
            else
            {
                _weather.Text = city.Length == 0 ? UiLanguage.T("Погода: указать город", "Weather: set city") : UiLanguage.T("Погода: обновление…", "Weather: refreshing…");
                _weather.ToolTip = (_lastWeatherSuccessUtc == DateTime.MinValue
                    ? UiLanguage.T("Прогноз для новых настроек ещё не получен.", "Forecast for the new settings is not available yet.")
                    : UiLanguage.T("Последний полученный прогноз старше 24 часов.", "Last forecast is older than 24 hours.")) +
                    LastWeatherSuccessHint();
            }
        }

        private bool WeatherRequestIsCurrent(long revision)
        {
            SynchronizeWeatherSettings();
            return IsLoaded && _config.ShowWeather && revision == _weatherSettingsRevision;
        }

        private async void RefreshWeather()
        {
            await RefreshWeatherCore();
        }

        private async Task RefreshWeatherCore()
        {
            SynchronizeWeatherSettings();
            if (_weatherPending || !_config.ShowWeather) { UpdateForecastWindow(); return; }
            string city = _weatherSettingsCity;
            string provider = _weatherSettingsProvider;
            long revision = _weatherSettingsRevision;
            DateTime previousRequest;
            if (provider == "metno" && _metWeatherRequests.TryGetValue(city, out previousRequest) &&
                DateTime.UtcNow - previousRequest < TimeSpan.FromHours(3))
            {
                if (_lastWeather != null) ShowWeatherSnapshot();
                else _weather.Text = UiLanguage.T("MET Norway: ожидаем интервал обновления", "MET Norway: waiting for refresh interval");
                _weather.ToolTip = (_lastWeather != null ? _lastWeather.Summary() + "\n" : "") +
                    (_lastWeatherIsCached ? UiLanguage.T("Сохранённые данные. ", "Cached data. ") : "") +
                    (String.IsNullOrWhiteSpace(_lastWeatherError) ? "" :
                        UiLanguage.T("Не удалось обновить: ", "Could not refresh: ") + _lastWeatherError + ".\n") +
                    UiLanguage.T("MET Norway: следующий запрос для этого города не раньше ", "MET Norway: next request for this city no earlier than ") +
                    previousRequest.AddHours(3).ToLocalTime().ToString("dd.MM HH:mm") + "." + LastWeatherSuccessHint();
                // A warm restart should poll when the remaining cooldown ends,
                // not another three hours after opening AppShelf.
                if (_weatherTimer != null)
                {
                    TimeSpan remaining = previousRequest.AddHours(3) - DateTime.UtcNow;
                    _weatherTimer.Interval = remaining > TimeSpan.Zero ? remaining : TimeSpan.FromSeconds(1);
                }
                UpdateForecastWindow();
                return;
            }
            if (city.Length == 0)
            {
                _weather.Text = UiLanguage.T("Погода: указать город", "Weather: set city");
                _weather.ToolTip = UiLanguage.T("Нажми, чтобы указать город", "Click to set city");
                ResetWeatherSnapshot();
                _lastWeatherCity = city;
                _lastWeatherError = null;
                UpdateForecastWindow();
                return;
            }
            _weatherPending = true;
            if (_weatherTimer != null) _weatherTimer.Interval = WeatherRefreshInterval();
            if (provider == "metno") _metWeatherRequests[city] = DateTime.UtcNow;
            if (_lastWeather != null) ShowWeatherSnapshot();
            else _weather.Text = UiLanguage.T("Погода: обновление…", "Weather: refreshing…");
            UpdateForecastWindow();
            try
            {
                WeatherSnapshot current = _weatherForecastFetcher == null
                    ? await WeatherClient.GetForecast(city, provider) : await _weatherForecastFetcher(city, provider);
                if (current == null) throw new InvalidDataException("Weather forecast missing.");
                if (WeatherRequestIsCurrent(revision))
                {
                    DateTime now = DateTime.UtcNow;
                    DateTime savedUtc = current.CacheSavedUtc ?? now;
                    if (!WeatherDiskCache.IsFresh(savedUtc, now)) throw new WeatherCacheExpiredException();
                    SetWeatherSnapshot(current, savedUtc, current.CacheSavedUtc.HasValue);
                    _lastWeatherCity = city;
                    _lastWeatherProvider = provider;
                    _lastWeatherError = null;
                    ShowWeatherSnapshot();
                    UpdateForecastWindow();
                    WeatherDiskCache.Save(city, provider, current, savedUtc);
                }
            }
            catch (Exception ex)
            {
                if (WeatherRequestIsCurrent(revision))
                {
                    string reason;
                    _lastWeatherError = DescribeWeatherFailure(ex, out reason);
                    LogWeatherFailure(ex, provider, reason);
                    _lastWeatherCity = city;
                    _lastWeatherProvider = provider;
                    if (_lastWeather != null && WeatherDiskCache.IsFresh(_lastWeatherSavedUtc, DateTime.UtcNow))
                    {
                        _lastWeatherIsCached = true;
                        ShowWeatherSnapshot();
                    }
                    else
                    {
                        ResetWeatherSnapshot();
                        _weather.Text = UiLanguage.T("Погода: ", "Weather: ") + _lastWeatherError;
                        _weather.ToolTip = UiLanguage.T("Ошибка получения погоды: ", "Could not fetch weather: ") + _lastWeatherError +
                            LastWeatherSuccessHint() +
                            UiLanguage.T("\nСледующее обновление по расписанию.", "\nThe next update will run as scheduled.") +
                            UiLanguage.T("\nНажми для прогноза или открой настройки правой кнопкой.", "\nClick for the forecast or right-click for settings.");
                    }
                    UpdateForecastWindow();
                }
            }
            finally
            {
                _weatherPending = false;
                SynchronizeWeatherSettings();
                UpdateForecastWindow();
                // One follow-up for changed settings; a failure for unchanged settings is not retried here.
                if (IsLoaded && _config.ShowWeather && revision != _weatherSettingsRevision) RefreshWeather();
            }
        }

        private AppItem InternalDraggedItem(IDataObject data)
        {
            if (!data.GetDataPresent(TileDragFormat)) return null;
            string path = data.GetData(TileDragFormat) as string;
            if (String.IsNullOrWhiteSpace(path)) return null;
            foreach (AppItem item in _config.Items)
                if (item != null && String.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase))
                    return item;
            return null;
        }

        // Only explicitly defined groups can be reordered. "Без группы" is
        // a special destination, not a movable user-defined group.
        private string InternalDraggedGroup(IDataObject data)
        {
            if (!_config.GroupingEnabled || !data.GetDataPresent(GroupDragFormat)) return null;
            string name = data.GetData(GroupDragFormat) as string;
            if (String.IsNullOrWhiteSpace(name)) return null;
            foreach (string group in AllGroups())
                if (String.Equals(group, name, StringComparison.OrdinalIgnoreCase)) return group;
            return null;
        }

        private static bool HasSupportedFiles(IDataObject data)
        {
            if (!data.GetDataPresent(DataFormats.FileDrop)) return false;
            string[] paths = data.GetData(DataFormats.FileDrop) as string[];
            if (paths == null) return false;
            foreach (string path in paths)
                if (IsSupported(path)) return true;
            return false;
        }

        private static DependencyObject FindVisualAncestor(DependencyObject child)
        {
            if (child == null) return null;
            try { return VisualTreeHelper.GetParent(child); }
            catch (InvalidOperationException) { return LogicalTreeHelper.GetParent(child); }
        }

        // Resolve both the tile underneath the pointer and the nearest group drop
        // zone. The group's Expander is marked as well, so a collapsed or empty
        // group can receive a tile by dropping it on the heading.
        private bool ResolveFreeGroupZone(object originalSource, out string zone,
            out Border surface)
        {
            zone = null;
            surface = null;
            if (!_config.GroupingEnabled ||
                NormalizeGroupLayoutMode(_config.GroupLayoutMode) != "free") return false;
            DependencyObject current = originalSource as DependencyObject;
            while (current != null)
            {
                FrameworkElement element = current as FrameworkElement;
                FreeGroupDropTarget target = element == null
                    ? null : element.Tag as FreeGroupDropTarget;
                if (target != null)
                {
                    zone = target.Zone;
                    surface = target.Surface;
                    return true;
                }
                if (Object.ReferenceEquals(current, this)) break;
                current = FindVisualAncestor(current);
            }
            return false;
        }

        private bool ResolveDropTarget(object originalSource, out AppItem targetItem,
            out Button targetButton, out string group, out Border zone)
        {
            targetItem = null;
            targetButton = null;
            group = "";
            zone = null;
            DependencyObject current = originalSource as DependencyObject;
            while (current != null)
            {
                FrameworkElement element = current as FrameworkElement;
                if (element != null)
                {
                    if (targetItem == null)
                    {
                        Button tile = element as Button;
                        if (tile != null && tile.Tag is AppItem)
                        {
                            targetButton = tile;
                            targetItem = (AppItem)tile.Tag;
                        }
                    }
                    GroupDropTarget dropTarget = element.Tag as GroupDropTarget;
                    if (dropTarget != null)
                    {
                        group = dropTarget.Group;
                        zone = dropTarget.Zone;
                        return true;
                    }
                }
                if (Object.ReferenceEquals(current, this)) break;
                current = FindVisualAncestor(current);
            }
            // Files can also be dropped on the header; internal tiles need a
            // concrete content/group target so accidental releases do nothing.
            return false;
        }

        private void HighlightDropZone(Border zone)
        {
            if (Object.ReferenceEquals(_highlightedDropZone, zone)) return;
            ClearDropHighlight();
            _highlightedDropZone = zone;
            if (zone != null) zone.Background = HoverBrush;
        }

        private void ClearDropHighlight()
        {
            if (_highlightedDropZone == null) return;
            _highlightedDropZone.Background = Brushes.Transparent;
            _highlightedDropZone = null;
        }

        // Never report Move for files from Explorer: the original desktop
        // shortcut must stay untouched. Link is a safe fallback for sources
        // that don't advertise Copy.
        private static DragDropEffects ExternalFileEffect(DragDropEffects allowed)
        {
            if ((allowed & DragDropEffects.Copy) != 0) return DragDropEffects.Copy;
            if ((allowed & DragDropEffects.Link) != 0) return DragDropEffects.Link;
            return DragDropEffects.None;
        }

        private bool UsingSharedOverride(AppConfig config)
        {
            return _canvasMonitorKey != null && config.CanvasSharedMonitors != null &&
                config.CanvasSharedMonitors.Exists(key => String.Equals(key, _canvasMonitorKey, StringComparison.OrdinalIgnoreCase));
        }

        private bool HasCanvasMonitorLayout(AppConfig config)
        {
            return _canvasMonitorKey != null && config.CanvasMonitorPositions != null &&
                config.CanvasMonitorPositions.ContainsKey(_canvasMonitorKey) && !UsingSharedOverride(config);
        }

        private Dictionary<string, FreeCanvasRect> ActiveCanvasPositions(AppConfig config)
        {
            return HasCanvasMonitorLayout(config) ? config.CanvasMonitorPositions[_canvasMonitorKey] : config.CanvasPositions;
        }

        private void UseSharedCanvasLayout()
        {
            if (!_canSave || _canvasBoard == null || (_search != null && !String.IsNullOrWhiteSpace(_search.Text))) return;
            RefreshCanvasMonitor();
            if (!HasCanvasMonitorLayout(_config)) return;
            AppConfig pending = _config.Copy();
            if (pending.CanvasSharedMonitors == null) pending.CanvasSharedMonitors = new List<string>();
            pending.CanvasSharedMonitors.Add(_canvasMonitorKey);
            if (SaveConfigChanges(pending)) RenderTiles();
        }

        private void ConfigureCanvasMonitor()
        {
            if (!_canSave || _canvasBoard == null || (_search != null && !String.IsNullOrWhiteSpace(_search.Text))) return;
            RefreshCanvasMonitor();
            if (_canvasMonitorKey == null || _canvasBoard == null || HasCanvasMonitorLayout(_config)) return;
            AppConfig pending = _config.Copy();
            if (UsingSharedOverride(pending))
            {
                pending.CanvasSharedMonitors.RemoveAll(key => String.Equals(key, _canvasMonitorKey, StringComparison.OrdinalIgnoreCase));
                if (pending.CanvasSharedMonitors.Count == 0) pending.CanvasSharedMonitors = null;
                if (HasCanvasMonitorLayout(pending))
                {
                    if (SaveConfigChanges(pending)) RenderTiles();
                    return;
                }
            }
            _tilesScroller.UpdateLayout();
            var positions = _canvasBoard.CaptureEditableLayout();
            if (positions == null) { ShowStatusMessage(UiLanguage.T("Не удалось подготовить раскладку экрана.", "Could not prepare the screen layout."), true); return; }
            if (pending.CanvasMonitorPositions == null)
                pending.CanvasMonitorPositions = new Dictionary<string, Dictionary<string, FreeCanvasRect>>(StringComparer.OrdinalIgnoreCase);
            pending.CanvasMonitorPositions[_canvasMonitorKey] = positions;
            if (SaveConfigChanges(pending)) RenderTiles();
        }

        private FreeCanvasRect CanvasPosition(string key)
        {
            var positions = ActiveCanvasPositions(_config);
            if (positions != null)
                foreach (KeyValuePair<string, FreeCanvasRect> item in positions)
                    if (String.Equals(item.Key, key, StringComparison.OrdinalIgnoreCase)) return item.Value;
            return null;
        }

        private string CanvasDragKey(IDataObject data)
        {
            if (_canvasBoard == null) return null;
            string group = InternalDraggedGroup(data);
            if (group != null) return "app:" + group;
            return _pluginWidgets == null ? null : _pluginWidgets.CanvasDragKey(data);
        }

        private bool CanEditCanvas()
        { return _canSave && (_canvasBoard == null || !_canvasBoard.IsTemporaryLayout) && (_search == null || String.IsNullOrWhiteSpace(_search.Text)); }

        private void ArrangeCanvas(string command)
        {
            if (command != "reset" || _canvasBoard == null || !_canSave ||
                (_search != null && !String.IsNullOrWhiteSpace(_search.Text))) return;
            AppConfig pending = _config.Copy();
            pending.CanvasInitialized = true;
            if (HasCanvasMonitorLayout(pending))
                pending.CanvasMonitorPositions[_canvasMonitorKey] = new Dictionary<string, FreeCanvasRect>(StringComparer.OrdinalIgnoreCase);
            else pending.CanvasPositions = null;
            if (SaveConfigChanges(pending))
            {
                ClearFullscreenCanvasSnapshot();
                RenderTiles();
            }
        }

        private void MigrateCanvasLayout(AppConfig pending)
        {
            if (pending.GroupLayoutMode != "canvas" || pending.CanvasInitialized || !_config.GroupingEnabled ||
                NormalizeGroupLayoutMode(_config.GroupLayoutMode) == "canvas") return;
            int step = FreeCanvasLayout.NormalizeStep(pending.CanvasGridStep);
            // Selective backup restore can retain canvas positions for widgets
            // while restoring application groups from a legacy layout.
            Dictionary<string, FreeCanvasRect> positions = pending.CanvasPositions ??
                new Dictionary<string, FreeCanvasRect>(StringComparer.OrdinalIgnoreCase);
            List<FreeCanvasRect> occupied = new List<FreeCanvasRect>(positions.Values);
            List<KeyValuePair<string, Border>> cards = new List<KeyValuePair<string, Border>>();
            foreach (GroupLayoutCard group in _groupLayoutCards)
                cards.Add(new KeyValuePair<string, Border>("app:" + group.Group, group.Card));
            if (_pluginWidgets != null) cards.AddRange(_pluginWidgets.CanvasCards());
            foreach (KeyValuePair<string, Border> item in cards)
            {
                if (positions.ContainsKey(item.Key)) continue;
                Border card = item.Value;
                if (card.ActualWidth <= 0 || card.ActualHeight <= 0 || !card.IsDescendantOf(_tileHost)) continue;
                Point origin;
                try { origin = card.TransformToAncestor(_tileHost).Transform(new Point()); }
                catch (InvalidOperationException) { continue; }
                int width = Math.Max((int)Math.Ceiling(200.0 / step), (int)Math.Ceiling((card.ActualWidth + 8) / step));
                int height = Math.Max(2, (int)Math.Ceiling((card.ActualHeight + 8) / step));
                FreeCanvasRect rect = new FreeCanvasRect(FreeCanvasLayout.Snap(origin.X, step), FreeCanvasLayout.Snap(origin.Y, step), width, height);
                if (!FreeCanvasLayout.CanPlace(rect, occupied))
                    rect = FreeCanvasLayout.FindFirstFree(width, height, Math.Max(width, (int)Math.Ceiling(Math.Max(800, _tileHost.ActualWidth) / step)), occupied);
                if (rect == null) continue;
                positions.Add(item.Key, rect); occupied.Add(rect);
            }
            if (positions.Count != 0) pending.CanvasPositions = positions;
            pending.CanvasInitialized = true;
        }

        private bool SaveCanvasPlacement(string key, FreeCanvasRect candidate)
        {
            if (_canvasBoard == null || !CanEditCanvas() || !FreeCanvasLayout.IsValid(candidate)) return false;
            AppConfig pending = _config.Copy();
            pending.CanvasInitialized = true;
            string currentMonitor = CurrentCanvasMonitorKey();
            if (currentMonitor != null && !String.Equals(currentMonitor, _canvasMonitorKey, StringComparison.OrdinalIgnoreCase))
            { QueueCanvasMonitorRefresh(); return false; }
            var layout = ActiveCanvasPositions(pending);
            if (layout == null) pending.CanvasPositions = layout = new Dictionary<string, FreeCanvasRect>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, FreeCanvasRect> positions = _canvasBoard.Capture();
            // Do not turn temporary collision reflow into permanent geometry.
            // Initialize unsaved cards; change only the explicitly edited card.
            Dictionary<string, FreeCanvasRect> changes = new Dictionary<string, FreeCanvasRect>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, FreeCanvasRect> item in positions)
                if (!layout.ContainsKey(item.Key)) changes[item.Key] = item.Value;
            FreeCanvasRect preference = _canvasBoard.PreferenceForEdit(key, candidate);
            if (preference == null) return false;
            changes[key] = preference;
            foreach (KeyValuePair<string, FreeCanvasRect> item in changes)
                layout[item.Key] = item.Value.Copy();
            if (!SaveConfigChanges(pending)) return false;
            foreach (KeyValuePair<string, FreeCanvasRect> item in changes)
                _canvasBoard.SetPreferred(item.Key, item.Value);
            return true;
        }

        private bool HandleCanvasGroupDrag(DragEventArgs e, bool drop)
        {
            string key = CanvasDragKey(e.Data);
            if (key == null) return false;
            e.Effects = DragDropEffects.None;
            if (!CanEditCanvas()) { e.Handled = true; return true; }
            _canvasBoard.ShowGrid(true);
            FreeCanvasRect candidate = _canvasBoard.MoveCandidate(key, e.GetPosition(_canvasBoard));
            _canvasBoard.ShowPreview(candidate);
            if (candidate != null && (!drop || SaveCanvasPlacement(key, candidate))) e.Effects = DragDropEffects.Move;
            if (drop) _canvasBoard.EndGroupDrag();
            e.Handled = true;
            return true;
        }

        private void OnDragOver(object sender, DragEventArgs e)
        {
            if (HandleBottomOrderDrag(e, false)) return;
            e.Effects = DragDropEffects.None;
            if (HandleCanvasGroupDrag(e, false)) return;
            if (_pluginWidgets != null && _pluginWidgets.IsWidgetDrag(e.Data))
            {
                ClearDropHighlight();
                if (_canSave && _pluginWidgets.PreviewWidgetDrop(e)) e.Effects = DragDropEffects.Move;
                e.Handled = true; return;
            }
            AppItem targetItem;
            Button targetButton;
            string group;
            Border zone;
            bool hasDestination = ResolveDropTarget(e.OriginalSource,
                out targetItem, out targetButton, out group, out zone);
            string draggedGroup = InternalDraggedGroup(e.Data);
            string freeZone;
            Border freeSurface;
            bool hasFreeZone = ResolveFreeGroupZone(e.OriginalSource,
                out freeZone, out freeSurface);
            if (_pluginWidgets != null && _pluginWidgets.IsGroupDrag(e.Data))
            {
                if (hasFreeZone && _pluginWidgets.CanDropGroup(e.Data, freeZone)) e.Effects = DragDropEffects.Move;
                HighlightDropZone(e.Effects == DragDropEffects.Move ? freeSurface : null);
                e.Handled = true; return;
            }
            if (_canSave && draggedGroup != null && hasFreeZone)
            {
                bool movingZone = !String.Equals(GroupZoneFor(draggedGroup),
                    freeZone, StringComparison.Ordinal);
                bool reordering = hasDestination && group.Length != 0 &&
                    !String.Equals(draggedGroup, group, StringComparison.OrdinalIgnoreCase);
                if (movingZone || reordering) e.Effects = DragDropEffects.Move;
            }
            else if (_canSave && draggedGroup != null && hasDestination &&
                group.Length != 0 && !String.Equals(draggedGroup, group, StringComparison.OrdinalIgnoreCase))
                e.Effects = DragDropEffects.Move;
            else if (_canSave && InternalDraggedItem(e.Data) != null && hasDestination)
                e.Effects = DragDropEffects.Move;
            else if (_canSave && (HasSupportedFiles(e.Data) || DroppedSiteUrl(e.Data) != null))
                e.Effects = ExternalFileEffect(e.AllowedEffects);

            HighlightDropZone(e.Effects == DragDropEffects.None ? null :
                draggedGroup != null && hasFreeZone ? freeSurface : zone);
            e.Handled = true;
        }

        private void OnDragLeave(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(BottomOrderDragFormat, false))
            {
                ClearBottomOrderDragPreview();
                e.Handled = true;
                return;
            }
            if (_canvasBoard != null) _canvasBoard.ShowGrid(false);
            if (_pluginWidgets != null) _pluginWidgets.ClearWidgetDropPreview();
            ClearDropHighlight();
        }

        private void OnDropData(object sender, DragEventArgs e)
        {
            if (HandleBottomOrderDrag(e, true)) return;
            ClearDropHighlight();
            e.Effects = DragDropEffects.None;
            if (!_canSave) { ShowSaveDisabled(); e.Handled = true; return; }
            if (HandleCanvasGroupDrag(e, true)) return;
            if (_pluginWidgets != null && _pluginWidgets.IsWidgetDrag(e.Data))
            {
                if (_pluginWidgets.DropWidget(e)) e.Effects = DragDropEffects.Move;
                e.Handled = true; return;
            }

            AppItem targetItem;
            Button targetButton;
            string group;
            Border zone;
            bool hasDestination = ResolveDropTarget(e.OriginalSource,
                out targetItem, out targetButton, out group, out zone);
            string draggedGroup = InternalDraggedGroup(e.Data);
            AppItem dragged = InternalDraggedItem(e.Data);
            string freeZone;
            Border freeSurface;
            bool hasFreeZone = ResolveFreeGroupZone(e.OriginalSource,
                out freeZone, out freeSurface);
            if (_pluginWidgets != null && _pluginWidgets.IsGroupDrag(e.Data))
            {
                if (hasFreeZone && _pluginWidgets.DropGroup(e.Data, freeZone)) e.Effects = DragDropEffects.Move;
                e.Handled = true; return;
            }
            if (draggedGroup != null && hasFreeZone)
            {
                bool sameZone = String.Equals(GroupZoneFor(draggedGroup),
                    freeZone, StringComparison.Ordinal);
                bool changed = sameZone && hasDestination && group.Length != 0 &&
                    !String.Equals(draggedGroup, group, StringComparison.OrdinalIgnoreCase)
                    ? SwapGroups(draggedGroup, group)
                    : !sameZone && SetGroupZoneOverride(draggedGroup, freeZone);
                if (changed) e.Effects = DragDropEffects.Move;
            }
            else if (draggedGroup != null && hasDestination && group.Length != 0 &&
                !String.Equals(draggedGroup, group, StringComparison.OrdinalIgnoreCase))
            {
                if (SwapGroups(draggedGroup, group)) e.Effects = DragDropEffects.Move;
            }
            else if (dragged != null && hasDestination)
            {
                bool insertAfter = targetButton != null &&
                    e.GetPosition(targetButton).X >= targetButton.ActualWidth / 2;
                if (MoveDroppedItem(dragged, targetItem, group, insertAfter)) e.Effects = DragDropEffects.Move;
            }
            else if (HasSupportedFiles(e.Data) &&
                ExternalFileEffect(e.AllowedEffects) != DragDropEffects.None)
            {
                string[] paths = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (paths != null)
                {
                    if (AddPaths(paths, hasDestination && _config.GroupingEnabled ? group : ""))
                        e.Effects = ExternalFileEffect(e.AllowedEffects);
                }
            }
            else if (ExternalFileEffect(e.AllowedEffects) != DragDropEffects.None)
            {
                Uri site = DroppedSiteUrl(e.Data);
                if (site != null &&
                    AddSite(site, SiteLinks.SuggestedName(site),
                        hasDestination && _config.GroupingEnabled ? group : ""))
                    e.Effects = ExternalFileEffect(e.AllowedEffects);
            }
            e.Handled = true;
        }

        private bool MoveDroppedItem(AppItem dragged, AppItem targetItem,
            string destinationGroup, bool insertAfter)
        {
            if (Object.ReferenceEquals(dragged, targetItem)) return false;
            int draggedIndex = _config.Items.IndexOf(dragged);
            if (draggedIndex < 0) return false;
            AppConfig pending = _config.Copy();
            AppItem moved = pending.Items[draggedIndex];

            // When grouping is disabled, only reorder: do not erase membership
            // information the user may want to restore later.
            if (_config.GroupingEnabled)
                moved.Group = destinationGroup ?? "";

            pending.Items.RemoveAt(draggedIndex);
            int insertionIndex = -1;
            if (targetItem != null)
            {
                int targetIndex = _config.Items.IndexOf(targetItem);
                if (targetIndex > draggedIndex) targetIndex--;
                if (targetIndex >= 0) insertionIndex = targetIndex + (insertAfter ? 1 : 0);
            }
            if (insertionIndex < 0)
            {
                // Drop on the group heading or in free space: append to group.
                if (_config.GroupingEnabled)
                {
                    for (int i = 0; i < pending.Items.Count; i++)
                        if (String.Equals(GroupOf(pending.Items[i]), destinationGroup,
                            StringComparison.OrdinalIgnoreCase)) insertionIndex = i + 1;
                }
                if (insertionIndex < 0) insertionIndex = pending.Items.Count;
            }
            pending.Items.Insert(insertionIndex, moved);
            if (!SaveConfigChanges(pending)) return false;
            RenderTiles();
            ShowStatusMessage(UiLanguage.T("Перемещено: ", "Moved: ") + dragged.Name +
                (_config.GroupingEnabled ? " → " + (String.IsNullOrEmpty(destinationGroup)
                    ? UiLanguage.T("Без группы", "Ungrouped") : destinationGroup) : UiLanguage.T(" · порядок изменён", " · order changed")));
            return true;
        }

        private static bool IsSupported(string path)
        {
            if (Directory.Exists(path)) return true;
            if (!File.Exists(path)) return false;
            string ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
            return ext == ".exe" || ext == ".lnk" || ext == ".bat" || ext == ".cmd" ||
                ext == ".url" || ext == ".msc" || ext == ".com";
        }

        // Browsers expose dragged links using different formats. Accept only HTTP(S) URIs;
        // never treat internal tile/group drag identifiers as external websites.
        private static Uri DroppedSiteUrl(IDataObject data)
        {
            string[] formats = new string[]
            {
                "UniformResourceLocatorW", "text/uri-list", "text/x-moz-url",
                DataFormats.UnicodeText, "UniformResourceLocator", DataFormats.Text
            };
            foreach (string format in formats)
            {
                try
                {
                    if (!data.GetDataPresent(format)) continue;
                    object raw = data.GetData(format);
                    string text = raw as string;
                    Stream stream = raw as Stream;
                    if (text == null && stream != null)
                    {
                        if (stream.CanSeek && stream.Length > 16384) continue;
                        long position = stream.CanSeek ? stream.Position : 0;
                        try
                        {
                            // DragOver and Drop may receive the very same browser stream.
                            if (stream.CanSeek) stream.Position = 0;
                            using (MemoryStream copy = new MemoryStream())
                            {
                                byte[] buffer = new byte[1024];
                                int read;
                                bool oversized = false;
                                while ((read = stream.Read(buffer, 0, buffer.Length)) != 0)
                                {
                                    if (copy.Length + read > 16384) { oversized = true; break; }
                                    copy.Write(buffer, 0, read);
                                }
                                if (oversized) continue;
                                byte[] bytes = copy.ToArray();
                                text = format == "UniformResourceLocatorW" || format == "text/x-moz-url"
                                    ? Encoding.Unicode.GetString(bytes)
                                    : Encoding.UTF8.GetString(bytes);
                            }
                        }
                        finally { if (stream.CanSeek) stream.Position = position; }
                    }
                    if (String.IsNullOrWhiteSpace(text) || text.Length > 8192) continue;
                    foreach (string line in text.Split(new char[] { '\r', '\n', '\0' },
                        StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (line.StartsWith("#", StringComparison.Ordinal)) continue;
                        Uri uri;
                        // Dragged text must already be an absolute URL, not arbitrary words.
                        if (line.IndexOf("://", StringComparison.Ordinal) < 0) continue;
                        if (SiteLinks.TryNormalize(line, out uri)) return uri;
                    }
                }
                catch (Exception) { } // An unsupported browser format is not a failed drop.
            }
            return null;
        }

        private bool AddSite(Uri url, string label, string destinationGroup)
        {
            if (!_canSave) { ShowSaveDisabled(); return false; }
            string name = (label ?? "").Trim();
            if (name.Length == 0 || name.Length > 120) return false;
            foreach (AppItem existing in _config.Items)
            {
                if (existing == null) continue;
                Uri previous = SiteLinks.ReadShortcutUrl(existing.Path);
                if (previous != null &&
                    String.Equals(previous.AbsoluteUri, url.AbsoluteUri, StringComparison.Ordinal))
                {
                    ShowStatusMessage(UiLanguage.T("Этот сайт уже добавлен: ", "This website is already added: ") + name);
                    return false;
                }
            }
            string filename = null;
            try
            {
                filename = SiteLinks.CreateShortcut(url);
                AppConfig pending = _config.Copy();
                pending.Items.Add(new AppItem
                {
                    Path = filename,
                    Name = name,
                    Group = _config.GroupingEnabled ? (destinationGroup ?? "") : "",
                    RunAsAdmin = false
                });
                if (!SaveConfigChanges(pending)) return false;
                RenderTiles();
                ShowStatusMessage(UiLanguage.T("Добавлен сайт: ", "Website added: ") + name);
                return true;
            }
            catch (Exception ex)
            {
                ShowError(UiLanguage.T("Не удалось добавить сайт.", "Could not add website."), ex);
                return false;
            }
            finally
            {
                // Never keep an orphan if apps.json could not be committed.
                if (filename != null && !ContainsAppPath(_config.Items, filename))
                {
                    try { File.Delete(filename); }
                    catch (Exception ex) { ConfigStore.Log(ex); }
                }
            }
        }

        private void ShowAddSiteDialog(string initialUrl, string destinationGroup)
        {
            if (!_canSave) { ShowSaveDisabled(); return; }
            StackPanel form;
            Window dialog = CompactDialog(this, UiLanguage.T("Добавить сайт", "Add website"), "globe", 420, out form);
            var urlLabel = Text(UiLanguage.T("Адрес сайта (https://...)", "Website address (https://...)"), 13, MutedBrush);
            form.Children.Add(urlLabel);
            TextBox urlBox = new TextBox
            {
                Text = initialUrl ?? "", MaxLength = 4096, Height = 32,
                VerticalContentAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 5, 0, 9), Padding = new Thickness(6, 4, 6, 4)
            };
            System.Windows.Automation.AutomationProperties.SetLabeledBy(urlBox, urlLabel);
            form.Children.Add(urlBox);
            var nameLabel = Text(UiLanguage.T("Название плитки", "Tile name"), 13, MutedBrush);
            form.Children.Add(nameLabel);
            TextBox nameBox = new TextBox
            {
                MaxLength = 120, Height = 32,
                VerticalContentAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 5, 0, 5), Padding = new Thickness(6, 4, 6, 4)
            };
            System.Windows.Automation.AutomationProperties.SetLabeledBy(nameBox, nameLabel);
            form.Children.Add(nameBox);
            bool editingName = false;
            bool fillingName = false;
            nameBox.TextChanged += delegate { if (!fillingName) editingName = true; };
            urlBox.TextChanged += delegate
            {
                if (editingName) return;
                Uri parsed;
                fillingName = true;
                nameBox.Text = SiteLinks.TryNormalize(urlBox.Text, out parsed)
                    ? SiteLinks.SuggestedName(parsed) : "";
                fillingName = false;
            };
            TextBlock error = Text("", 11, AccentBrush);
            error.TextWrapping = TextWrapping.Wrap;
            error.Margin = new Thickness(0, 0, 0, 5);
            form.Children.Add(error);
            Button save = CompactActions(dialog, form, UiLanguage.T("Добавить сайт", "Add website"), true);
            Action validate = delegate {
                Uri parsed;
                bool validUrl = SiteLinks.TryNormalize(urlBox.Text, out parsed);
                bool named = !String.IsNullOrWhiteSpace(nameBox.Text);
                save.IsEnabled = validUrl && named;
                error.Text = !validUrl && !String.IsNullOrWhiteSpace(urlBox.Text)
                    ? UiLanguage.T("Введите корректный адрес HTTP или HTTPS.", "Enter a valid HTTP or HTTPS address.")
                    : validUrl && !named ? UiLanguage.T("Укажите название сайта.", "Enter a website name.") : "";
            };
            urlBox.TextChanged += delegate { validate(); };
            nameBox.TextChanged += delegate { validate(); };
            Uri initialSite;
            if (SiteLinks.TryNormalize(urlBox.Text, out initialSite))
            {
                fillingName = true;
                nameBox.Text = SiteLinks.SuggestedName(initialSite);
                fillingName = false;
            }
            validate();
            save.Click += delegate
            {
                Uri url;
                if (!SiteLinks.TryNormalize(urlBox.Text, out url))
                {
                    error.Text = UiLanguage.T("Введите корректный адрес HTTP или HTTPS.", "Enter a valid HTTP or HTTPS address.");
                    return;
                }
                if (String.IsNullOrWhiteSpace(nameBox.Text))
                {
                    error.Text = UiLanguage.T("Укажите название сайта.", "Enter a website name.");
                    return;
                }
                if (AddSite(url, nameBox.Text, destinationGroup))
                    dialog.DialogResult = true;
                else error.Text = UiLanguage.T("Сайт уже добавлен или сохранить изменения не удалось.", "The website is already added or changes could not be saved.");
            };
            dialog.Loaded += delegate { urlBox.Focus(); urlBox.CaretIndex = urlBox.Text.Length; };
            dialog.ShowDialog();
        }

        private void AddFromDialog()
        {
            OpenFileDialog dialog = new OpenFileDialog
            {
                Title = UiLanguage.T("Добавить приложения в AppShelf", "Add applications to AppShelf"), Multiselect = true,
                Filter = UiLanguage.T("Программы и ярлыки (*.exe;*.lnk;*.bat;*.cmd;*.url;*.msc;*.com)|", "Programs and shortcuts (*.exe;*.lnk;*.bat;*.cmd;*.url;*.msc;*.com)|") +
                    UiLanguage.T("*.exe;*.lnk;*.bat;*.cmd;*.url;*.msc;*.com|Все файлы (*.*)|*.*", "*.exe;*.lnk;*.bat;*.cmd;*.url;*.msc;*.com|All files (*.*)|*.*")
            };
            if (dialog.ShowDialog(this) == true) AddPaths(dialog.FileNames);
        }

        private void AddFolderFromDialog()
        {
            if (!_canSave) { ShowSaveDisabled(); return; }
            using (Forms.FolderBrowserDialog dialog = new Forms.FolderBrowserDialog())
            {
                dialog.Description = UiLanguage.T("Выберите папку для быстрого доступа из AppShelf", "Select a folder for quick access from AppShelf");
                dialog.ShowNewFolderButton = false;
                if (dialog.ShowDialog() == Forms.DialogResult.OK)
                    AddPaths(new string[] { dialog.SelectedPath });
            }
        }

        private void ShowStartMenuFolder()
        {
            try
            {
                string folder = Environment.GetFolderPath(Environment.SpecialFolder.StartMenu);
                Process.Start(new ProcessStartInfo { FileName = folder, UseShellExecute = true });
            }
            catch (Exception ex) { ShowError(UiLanguage.T("Не удалось открыть меню «Пуск».", "Could not open the Start menu."), ex); }
        }

        private void AddPaths(string[] paths)
        {
            AddPaths(paths, "");
        }

        private bool AddPaths(string[] paths, string destinationGroup)
        {
            if (!_canSave) { ShowSaveDisabled(); return false; }
            List<AppItem> additions = new List<AppItem>();
            List<string> createdShortcuts = new List<string>();
            try
            {
                foreach (string raw in paths)
                {
                    string path;
                    try { path = System.IO.Path.GetFullPath(raw); }
                    catch { continue; }
                    if (!IsSupported(path)) continue;
                    if (ContainsAppPath(_config.Items, path) || ContainsAppPath(additions, path)) continue;
                    bool folder = Directory.Exists(path);
                    string label = folder
                        ? System.IO.Path.GetFileName(path.TrimEnd(
                            System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar))
                        : System.IO.Path.GetFileNameWithoutExtension(path);
                    if (String.IsNullOrWhiteSpace(label)) label = path;
                    string savedPath = path;
                    bool shortcut = !folder && ConfigStore.IsShortcut(path);
                    if (shortcut)
                    {
                        try
                        {
                            savedPath = ConfigStore.CopyShortcut(path);
                            createdShortcuts.Add(savedPath);
                        }
                        catch (Exception ex) { ShowError(UiLanguage.T("Не удалось сохранить копию ярлыка «", "Could not save a copy of shortcut «") + path + "».", ex); continue; }
                    }
                    additions.Add(new AppItem
                    {
                        Path = savedPath,
                        SourcePath = shortcut ? path : null,
                        Name = label,
                        Kind = folder ? "folder" : null,
                        RunAsAdmin = false,
                        Group = _config.GroupingEnabled ? (destinationGroup ?? "") : ""
                    });
                }
                // Build from the latest live state after any copy-error dialogs have closed.
                AppConfig pending = _config.Copy();
                foreach (AppItem addition in additions)
                    if (!ContainsAppPath(pending.Items, addition.SourcePath ?? addition.Path)) pending.Items.Add(addition);
                if (pending.Items.Count == _config.Items.Count)
                {
                    if (paths.Length != 0) ShowStatusMessage(UiLanguage.T("Новых приложений нет: уже добавлены или не поддерживаются.", "No new apps: already added or unsupported."));
                    return false;
                }
                if (!SaveConfigChanges(pending)) return false;
                RenderTiles();
                return true;
            }
            finally { DeleteUnusedShortcutCopies(createdShortcuts); }
        }

        private static bool SameStoredPath(string first, string second)
        {
            if (String.IsNullOrWhiteSpace(first) || String.IsNullOrWhiteSpace(second)) return false;
            // Explorer may supply a folder with or without its trailing separator.
            return String.Equals(first.TrimEnd('\\', '/'), second.TrimEnd('\\', '/'),
                StringComparison.OrdinalIgnoreCase);
        }

        private static bool ContainsAppPath(IEnumerable<AppItem> items, string path)
        {
            foreach (AppItem item in items)
                if (item != null && (SameStoredPath(item.Path, path) ||
                    SameStoredPath(item.SourcePath, path))) return true;
            return false;
        }

        private void DeleteUnusedShortcutCopies(IEnumerable<string> paths)
        {
            foreach (string path in paths)
                if (!ContainsAppPath(_config.Items, path))
                {
                    try { File.Delete(path); }
                    catch (Exception ex) { ConfigStore.Log(ex); }
                }
        }

        private ImageSource GetIcon(string path)
        {
            Uri site = SiteLinks.ReadShortcutUrl(path);
            if (site != null)
            {
                string key = SiteLinks.IconPath(site);
                ImageSource icon;
                if (_iconCache.TryGetValue(key, out icon) && icon != null) return icon;
                icon = SiteLinks.LoadCachedIcon(site);
                if (icon != null) { _iconCache[key] = icon; return icon; }
                if (_faviconRequested.Add(key))
                {
                    // Network access must never block the UI or delay launching a tile.
                    Task.Run<bool>(delegate { return SiteLinks.FetchFavicon(site); })
                        .ContinueWith(delegate(Task<bool> task)
                        {
                            if (task.IsFaulted || task.IsCanceled || !task.Result) return;
                            Dispatcher.BeginInvoke(new Action(delegate
                            {
                                if (!IsLoaded) return;
                                ImageSource loaded = SiteLinks.LoadCachedIcon(site);
                                if (loaded != null)
                                {
                                    _iconCache[key] = loaded;
                                    RenderTiles();
                                }
                            }));
                        });
                }
            }
            ImageSource cached;
            if (_iconCache.TryGetValue(path, out cached)) return cached;
            ImageSource result = null;
            try { result = ShellIcon.GetWithoutShortcutOverlay(path); }
            catch (Exception ex) { ConfigStore.Log(ex); }
            _iconCache[path] = result;
            return result;
        }

        private static string FolderIconInitials(string name)
        {
            string title = (name ?? "").Trim();
            string[] words = title.Split(new char[] { ' ', '-', '_', '.' },
                StringSplitOptions.RemoveEmptyEntries);
            StringBuilder initials = new StringBuilder(2);
            if (words.Length > 1)
            {
                foreach (string word in words)
                {
                    foreach (char ch in word)
                        if (Char.IsLetterOrDigit(ch))
                        {
                            initials.Append(ch);
                            break;
                        }
                    if (initials.Length == 2) break;
                }
            }
            if (initials.Length < 2)
            {
                initials.Clear();
                foreach (char ch in title)
                    if (Char.IsLetterOrDigit(ch))
                    {
                        initials.Append(ch);
                        if (initials.Length == 2) break;
                    }
            }
            return initials.Length == 0 ? UiLanguage.T("П", "A") : initials.ToString().ToUpperInvariant();
        }

        private static FrameworkElement MakeFolderIcon(AppItem item, double size)
        {
            // FNV-1a over the canonical path yields the same color after a restart.
            uint hash = 2166136261u;
            string key = (item.Path ?? "").TrimEnd('\\', '/').ToUpperInvariant();
            unchecked
            {
                foreach (char ch in key)
                {
                    hash ^= ch;
                    hash *= 16777619u;
                }
            }
            Color[] palette = new Color[]
            {
                Color.FromRgb(63, 122, 188), Color.FromRgb(132, 93, 183),
                Color.FromRgb(53, 146, 132), Color.FromRgb(186, 107, 75),
                Color.FromRgb(62, 135, 168), Color.FromRgb(161, 91, 141),
                Color.FromRgb(104, 127, 186), Color.FromRgb(151, 121, 72)
            };
            Color color = palette[(int)(hash % (uint)palette.Length)];
            SolidColorBrush front = new SolidColorBrush(color);
            SolidColorBrush tab = new SolidColorBrush(Color.FromRgb(
                (byte)Math.Min(255, color.R + 24),
                (byte)Math.Min(255, color.G + 24),
                (byte)Math.Min(255, color.B + 24)));
            front.Freeze();
            tab.Freeze();

            // Vector icon; nothing is downloaded or stored outside apps.json.
            Canvas canvas = new Canvas { Width = 64, Height = 64 };
            canvas.Children.Add(new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 7,20 V 17 Q 7,12 12,12 H 25 L 31,18 H 51 Q 57,18 57,24 V 49 Q 57,54 52,54 H 12 Q 7,54 7,49 Z"),
                Fill = tab, Stroke = new SolidColorBrush(Color.FromArgb(85, 255, 255, 255)),
                StrokeThickness = 1
            });
            canvas.Children.Add(new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 6,26 Q 6,23 10,23 H 54 Q 58,23 58,27 V 50 Q 58,55 53,55 H 11 Q 6,55 6,50 Z"),
                Fill = front, Stroke = new SolidColorBrush(Color.FromArgb(65, 255, 255, 255)),
                StrokeThickness = 1
            });
            TextBlock initials = new TextBlock
            {
                Text = FolderIconInitials(item.Name),
                FontFamily = new FontFamily("Segoe UI"), FontSize = 19,
                FontWeight = FontWeights.Bold, Foreground = Brushes.White,
                TextAlignment = TextAlignment.Center, Width = 64
            };
            Canvas.SetLeft(initials, 0);
            Canvas.SetTop(initials, 28);
            canvas.Children.Add(initials);
            return new Viewbox
            {
                Width = size, Height = size, Child = canvas,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center
            };
        }

        private Button MakeTile(AppItem item)
        {
            string mode = CurrentTileDisplayMode();
            bool compact = mode == "compact";
            bool labeled = mode == "labeled";
            double tileScale = FluentUi.NormalizeTileScale(_config.TileScalePercent) / 100.0;
            Button tile = new Button
            {
                Width = Math.Round((compact ? 78 : (labeled ? 124 : 100)) * tileScale),
                Height = Math.Round((compact ? 78 : (labeled ? 123 : 100)) * tileScale),
                Margin = new Thickness(3, 3, 8, 5), Padding = new Thickness(8),
                Background = TileBrush, BorderBrush = StrokeBrush, BorderThickness = new Thickness(1),
                Foreground = WhiteBrush, Cursor = Cursors.Hand, AllowDrop = true,
                Tag = item,
                ToolTip = item.Name + "\n" + (SiteLinks.ReadShortcutUrl(item.Path) == null
                    ? (item.SourcePath ?? item.Path)
                    : SiteLinks.ReadShortcutUrl(item.Path).AbsoluteUri) +
                    (item.RunAsAdmin ? UiLanguage.T("\nПо умолчанию: запуск от администратора", "\nDefault: run as administrator") : "") +
                    UiLanguage.T("\nПравая кнопка — действия", "\nRight-click for actions")
            };
            StackPanel inside = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            double iconSize = Math.Round((compact ? 47 : 51) * tileScale);
            if (String.Equals(item.Kind, "folder", StringComparison.OrdinalIgnoreCase))
            {
                inside.Children.Add(MakeFolderIcon(item, iconSize));
            }
            else
            {
                ImageSource icon = GetIcon(item.Path);
                if (icon == null)
                {
                    TextBlock fallback = Text("▣", 35, AccentBrush);
                    fallback.HorizontalAlignment = HorizontalAlignment.Center;
                    inside.Children.Add(fallback);
                }
                else
                {
                    inside.Children.Add(new Image
                    {
                        Source = icon, Width = iconSize, Height = iconSize,
                        Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center
                    });
                }
            }
            if (labeled)
            {
                TextBlock label = Text(item.Name, 12, WhiteBrush);
                label.Margin = new Thickness(0, 9 * tileScale, 0, 0);
                label.MaxWidth = Math.Round(108 * tileScale);
                label.TextAlignment = TextAlignment.Center;
                label.TextWrapping = TextWrapping.Wrap;
                label.TextTrimming = TextTrimming.CharacterEllipsis;
                label.MaxHeight = 33;
                inside.Children.Add(label);
                if (item.RunAsAdmin)
                {
                    TextBlock uac = Text(UiLanguage.T("◆  администратор", "◆  administrator"), 10, AccentBrush);
                    uac.HorizontalAlignment = HorizontalAlignment.Center;
                    inside.Children.Add(uac);
                }
            }
            tile.Content = inside;
            bool suppressClickAfterDrag = false;
            tile.PreviewMouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e)
            {
                suppressClickAfterDrag = false;
                _dragCandidate = item;
                _dragStart = e.GetPosition(this);
            };
            tile.PreviewMouseMove += delegate(object sender, MouseEventArgs e)
            {
                if (!_canSave || _dragInProgress || !Object.ReferenceEquals(_dragCandidate, item) ||
                    e.LeftButton != MouseButtonState.Pressed) return;
                Point current = e.GetPosition(this);
                if (Math.Abs(current.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
                    Math.Abs(current.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;

                _dragCandidate = null;
                _dragInProgress = true;
                suppressClickAfterDrag = true;
                // Buttons capture the mouse for Click; release it before dragging,
                // otherwise letting go could also launch the program.
                if (tile.IsMouseCaptured) tile.ReleaseMouseCapture();
                try
                {
                    DataObject data = new DataObject();
                    data.SetData(TileDragFormat, item.Path);
                    DragDrop.DoDragDrop(tile, data, DragDropEffects.Move);
                }
                catch (Exception ex)
                {
                    ShowError(UiLanguage.T("Не удалось переместить плитку перетаскиванием.", "Could not move the tile by dragging."), ex);
                }
                finally
                {
                    _dragInProgress = false;
                    ClearDropHighlight();
                }
                e.Handled = true;
            };
            tile.Click += delegate
            {
                if (_dragInProgress || suppressClickAfterDrag) return;
                LaunchItem(item, item.RunAsAdmin);
            };
            tile.ContextMenu = MakeContextMenu(item);
            return tile;
        }

        private static string GroupOf(AppItem item)
        {
            return (item.Group ?? "").Trim();
        }

        private AppItem FirstMatch()
        {
            foreach (AppItem item in _config.Items)
                if (Matches(item)) return item;
            return null;
        }

        private bool Matches(AppItem item)
        {
            if (item == null || String.IsNullOrWhiteSpace(item.Path)) return false;
            string query = _search == null ? "" : (_search.Text ?? "").Trim();
            return query.Length == 0 || (item.Name ?? "").IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string NormalizeGroupWidthMode(string value)
        {
            return value == "content" ? "content" : "full";
        }

        private static string NormalizeGroupLayoutMode(string value)
        {
            return value == "grid" || value == "free" || value == "canvas" ? value : "vertical";
        }

        private static readonly string[] FreeGroupZones = {
            "top-left", "top-center", "top-right",
            "middle-left", "middle-center", "middle-right",
            "bottom-left", "bottom-center", "bottom-right"
        };

        private static string NormalizeGroupZone(string value)
        {
            return Array.IndexOf(FreeGroupZones, value) >= 0 ? value : "top-left";
        }

        private static string FreeGroupZoneLabel(string zone)
        {
            switch (zone)
            {
                case "top-center": return UiLanguage.T("Сверху по центру", "Top center");
                case "top-right": return UiLanguage.T("Сверху справа", "Top right");
                case "middle-left": return UiLanguage.T("По центру слева", "Middle left");
                case "middle-center": return UiLanguage.T("По центру", "Center");
                case "middle-right": return UiLanguage.T("По центру справа", "Middle right");
                case "bottom-left": return UiLanguage.T("Снизу слева", "Bottom left");
                case "bottom-center": return UiLanguage.T("Снизу по центру", "Bottom center");
                case "bottom-right": return UiLanguage.T("Снизу справа", "Bottom right");
                default: return UiLanguage.T("Сверху слева", "Top left");
            }
        }

        private string GroupZoneFor(string group)
        {
            if (!String.IsNullOrWhiteSpace(group) && _config.GroupZoneOverrides != null)
            {
                foreach (KeyValuePair<string, string> saved in _config.GroupZoneOverrides)
                    if (String.Equals(saved.Key, group, StringComparison.OrdinalIgnoreCase) &&
                        Array.IndexOf(FreeGroupZones, saved.Value) >= 0)
                        return saved.Value;
            }
            return NormalizeGroupZone(_config.GroupDefaultZone);
        }

        private static string NormalizeGroupAlignment(string value)
        {
            return value == "center" || value == "right" || value == "alternate"
                ? value : "left";
        }

        private static string NormalizeGroupOverride(string value)
        {
            return value == "left" || value == "center" || value == "right"
                ? value : null;
        }

        private string GroupAlignmentFor(string group, int position)
        {
            if (_config.GroupAlignmentOverrides != null && !String.IsNullOrWhiteSpace(group))
            {
                string preference;
                if (_config.GroupAlignmentOverrides.TryGetValue(group, out preference))
                {
                    string valid = NormalizeGroupOverride(preference);
                    if (valid != null) return valid;
                }
            }
            string alignment = NormalizeGroupAlignment(_config.GroupAlignment);
            return alignment == "alternate" ? (position % 2 == 0 ? "left" : "right") : alignment;
        }

        // Width is based on tile slots (including their margins), not a fixed
        // percentage of the window. The final column count is limited by the
        // viewport so WrapPanel can flow into additional lines.
        private double NaturalGroupWidth(int itemCount, double available)
        {
            string mode = CurrentTileDisplayMode();
            double scale = FluentUi.NormalizeTileScale(_config.TileScalePercent) / 100.0;
            double tileWidth = Math.Round((mode == "compact" ? 78 :
                mode == "labeled" ? 124 : 100) * scale) + 11;
            const double chrome = 38; // Group border/padding and drop-zone padding.
            int columns = Math.Min(Math.Max(1, itemCount),
                Math.Max(1, (int)Math.Floor(Math.Max(1, available - chrome) / tileWidth)));
            // Empty groups need a larger visible drop target; nonempty cards
            // may hug their last tile with only modest room for the header.
            double minimum = itemCount == 0 ? 190 : 168;
            return Math.Max(1, Math.Min(available,
                Math.Max(minimum, Math.Ceiling(columns * tileWidth + chrome))));
        }

        private void ShowFreeGroupZoneHints(bool visible)
        {
            foreach (TextBlock hint in _freeZoneHints)
                hint.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }

        // Nine independent drop targets with a common column width and
        // independent vertical tracks. A tall group
        // in one column must not push down groups in the other columns.
        internal sealed class FreeZoneBoard : Grid
        {
            private bool narrow;
            private double viewport;
            private readonly double[] heights = new double[9];

            internal void SetViewport(bool stack, double height)
            {
                if (narrow == stack && Math.Abs(viewport - height) < 0.1) return;
                narrow = stack; viewport = height;
                InvalidateMeasure();
            }

            protected override Size MeasureOverride(Size constraint)
            {
                double width = Double.IsInfinity(constraint.Width) ? 600 : Math.Max(0, constraint.Width);
                double columnWidth = narrow ? width : width / 3;
                double desiredHeight = 0;
                for (int i = 0; i < InternalChildren.Count; i++)
                {
                    UIElement cell = InternalChildren[i];
                    cell.Measure(new Size(columnWidth, Double.PositiveInfinity));
                    heights[i] = Math.Max(i / 3 == 1 || narrow ? 26 : 0, cell.DesiredSize.Height);
                    if (narrow) desiredHeight += heights[i];
                }
                if (!narrow)
                    for (int col = 0; col < 3; col++)
                        desiredHeight = Math.Max(desiredHeight, heights[col] + heights[3 + col] + heights[6 + col]);
                return new Size(width, Math.Max(viewport, desiredHeight));
            }

            protected override Size ArrangeOverride(Size finalSize)
            {
                if (narrow)
                {
                    double y = 0;
                    for (int i = 0; i < InternalChildren.Count; i++)
                    {
                        InternalChildren[i].Arrange(new Rect(0, y, finalSize.Width, heights[i]));
                        y += heights[i];
                    }
                }
                else
                {
                    double width = finalSize.Width / 3;
                    for (int col = 0; col < 3; col++)
                    {
                        double top = heights[col], bottom = heights[6 + col];
                        double total = Math.Max(viewport, top + heights[3 + col] + bottom);
                        double middle = Math.Max(0, total - top - bottom);
                        InternalChildren[col].Arrange(new Rect(col * width, 0, width, top));
                        InternalChildren[3 + col].Arrange(new Rect(col * width, top, width, middle));
                        InternalChildren[6 + col].Arrange(new Rect(col * width, top + middle, width, bottom));
                    }
                }
                return finalSize;
            }
        }

        private void UpdateFreeBoardLayout(double available)
        {
            if (_freeLayoutGrid == null) return;
            bool narrow = available < 600;
            double viewportHeight = _tilesScroller.ActualHeight -
                _tilesScroller.Padding.Top - _tilesScroller.Padding.Bottom;
            if (Double.IsNaN(viewportHeight) || viewportHeight < 0) viewportHeight = 0;
            ((FreeZoneBoard)_freeLayoutGrid).SetViewport(narrow, viewportHeight);
            for (int i = 0; i < FreeGroupZones.Length; i++)
            {
                int row = i / 3;
                int col = i % 3;
                Border cell = _freeZoneCells[i];
                StackPanel stack = _freeZoneHosts[FreeGroupZones[i]];
                Grid.SetRow(cell, narrow ? i : row);
                Grid.SetColumn(cell, narrow ? 0 : col);
                Grid.SetColumnSpan(cell, narrow ? 3 : 1);
                cell.MinHeight = narrow && stack.Children.Count == 0 ? 26 : 0;
                stack.HorizontalAlignment = col == 0 ? HorizontalAlignment.Left :
                    col == 1 ? HorizontalAlignment.Center : HorizontalAlignment.Right;
                stack.VerticalAlignment = narrow || row == 0 ? VerticalAlignment.Top :
                    row == 1 ? VerticalAlignment.Center : VerticalAlignment.Bottom;
            }
        }

        // Extend the scroll viewport only for raised cards. Matching inner
        // space keeps the old board origin, scroll range and bottom anchors.
        // Clip all other parts of the extension so the empty header still
        // receives window drags and the command islands stay interactive.
        private void UpdateCanvasHeader()
        {
            if (_tilesScroller == null || !_tilesScroller.IsVisible || !_tilesScroller.IsArrangeValid) return;
            FreeCanvasBoard board = _canvasBoard;
            double extra = 0;
            if (board != null)
            {
                if (!board.IsArrangeValid || !_headerBorder.IsArrangeValid) return;
                Point middle = _mainHeaderMiddle.TranslatePoint(new Point(), board);
                double left = middle.X + _mainHeaderGroupHost.ActualWidth + 6;
                double right = (_panelSearchCard.IsVisible ? _mainHeaderSearchReservation : (FrameworkElement)_headerRightPlate)
                    .TranslatePoint(new Point(), board).X - 6;
                double height = _headerBorder.ActualHeight;
                double padding = _tilesScroller.Padding.Top;
                double lift = height + padding - 4;
                board.VerticalOffset = _tilesScroller.VerticalOffset;
                board.SetHeaderLane(right > left && height > 4 ?
                    new Rect(left, -lift, right - left, height - 4) : Rect.Empty);
                if (board.HeaderRects.Count > 0) extra = Math.Max(0, lift);
            }
            if (_tileHost.Margin.Top != extra)
            {
                _tileHost.Margin = new Thickness(0, extra, 0, 0);
                _tilesScroller.Margin = new Thickness(0, -extra, 0, 0);
                var bar = _tilesScroller.Template.FindName("PART_VerticalScrollBar", _tilesScroller) as FrameworkElement;
                if (bar != null) bar.Margin = new Thickness(0, extra, 0, 0);
                if (extra == 0) _tilesScroller.Clip = null;
                return;
            }
            if (extra == 0) return;
            Point origin = board.TranslatePoint(new Point(), _tilesScroller);
            GeometryGroup clip = _tilesScroller.Clip as GeometryGroup;
            if (clip == null)
            {
                clip = new GeometryGroup { FillRule = FillRule.Nonzero };
                _tilesScroller.Clip = clip;
            }
            SetCanvasClipRect(clip, 0, new Rect(0, extra, _tilesScroller.ActualWidth,
                Math.Max(0, _tilesScroller.ActualHeight - extra)));
            for (int i = 0; i < board.HeaderRects.Count; i++)
            {
                Rect rect = board.HeaderRects[i];
                rect.Offset(origin.X, origin.Y);
                SetCanvasClipRect(clip, i + 1, rect);
            }
            while (clip.Children.Count > board.HeaderRects.Count + 1)
                clip.Children.RemoveAt(clip.Children.Count - 1);
        }

        private static void SetCanvasClipRect(GeometryGroup clip, int index, Rect rect)
        {
            if (clip.Children.Count <= index) clip.Children.Add(new RectangleGeometry(rect));
            else
            {
                var part = (RectangleGeometry)clip.Children[index];
                if (part.Rect != rect) part.Rect = rect;
            }
        }

        private void UpdateGroupWidths()
        {
            if (_canvasBoard != null)
            {
                double outer = _tilesScroller.ActualWidth > 1 ? _tilesScroller.ActualWidth : Width;
                string mode = HasCanvasMonitorLayout(_config) ? "scroll" : FreeCanvasLayout.NormalizeViewportMode(_config.CanvasViewportMode);
                double viewport = outer - _tilesScroller.Padding.Left - _tilesScroller.Padding.Right - SystemParameters.VerticalScrollBarWidth;
                // In scrolling mode use the actual available width, not a
                // hypothetical vertical bar. Other strategies keep the stable
                // reserved width to avoid oscillating between layouts.
                if (mode == "scroll" && _tilesScroller.ViewportWidth > 0 && !Double.IsInfinity(_tilesScroller.ViewportWidth))
                    viewport = _tilesScroller.ViewportWidth;
                _canvasBoard.SetViewport(Math.Max(1, viewport), mode);
                double height = _tilesScroller.ViewportHeight;
                if (height <= 0 || Double.IsInfinity(height)) height = _tilesScroller.ActualHeight - _tilesScroller.Padding.Top - _tilesScroller.Padding.Bottom;
                _canvasBoard.SetViewportHeight(height - _tileHost.Margin.Top);
                _canvasBoard.InvalidateMeasure();
                return;
            }
            if (_updatingGroupWidths || _tilesScroller == null ||
                (_groupLayoutCards.Count == 0 && _freeLayoutGrid == null)) return;
            // Reserve scrollbar room even while hidden: otherwise the scrollbar
            // appearing may alter wrapping and oscillate around the threshold.
            double outerWidth = _tilesScroller.ActualWidth;
            if (Double.IsNaN(outerWidth) || outerWidth <= 1)
                outerWidth = !Double.IsNaN(ActualWidth) && ActualWidth > 1
                    ? ActualWidth : Width;
            double available = outerWidth - _tilesScroller.Padding.Left -
                _tilesScroller.Padding.Right - SystemParameters.VerticalScrollBarWidth;
            if (Double.IsNaN(available) || Double.IsInfinity(available) || available <= 1) return;

            string layout = NormalizeGroupLayoutMode(_config.GroupLayoutMode);
            bool grid = layout == "grid";
            bool free = layout == "free";
            bool natural = free || grid || NormalizeGroupWidthMode(_config.GroupWidthMode) == "content";
            try
            {
                _updatingGroupWidths = true;
                if (free) UpdateFreeBoardLayout(available);
                foreach (GroupLayoutCard group in _groupLayoutCards)
                {
                    Border card = group.Card;
                    if (natural)
                    {
                        // Reserve the right gap between cards only in grid mode.
                        double limit = Math.Max(1, free
                            ? (available < 600 ? available - 12 : available / 3 - 16)
                            : available - (grid ? 9 : 0));
                        // Collapsed groups have no visible tiles; keep only a small drop target.
                        Expander expander = card.Child as Expander;
                        int visibleTiles = expander != null && !expander.IsExpanded ? 0 : group.TileCount;
                        double width = NaturalGroupWidth(visibleTiles, limit);
                        if (Double.IsNaN(card.Width) || Math.Abs(card.Width - width) > 0.5)
                            card.Width = width;
                        string align = grid || free ? "left" :
                            GroupAlignmentFor(group.Group, group.Position);
                        card.HorizontalAlignment = align == "right" ? HorizontalAlignment.Right :
                            align == "center" ? HorizontalAlignment.Center : HorizontalAlignment.Left;
                        card.Margin = new Thickness(0, 0, grid ? 9 : 0, 8);
                        group.Heading.MaxWidth = Math.Max(1, width - 84);
                    }
                    else
                    {
                        card.Width = Double.NaN;
                        card.HorizontalAlignment = HorizontalAlignment.Stretch;
                        card.Margin = new Thickness(0, 0, 0, 8);
                        group.Heading.MaxWidth = Double.PositiveInfinity;
                    }
                }
                if (free)
                {
                    if (_pluginWidgets != null) _pluginWidgets.FitBoard(available < 600 ? available - 12 : available / 3 - 16);
                    _freeLayoutGrid.InvalidateMeasure();
                }
            }
            finally { _updatingGroupWidths = false; }
        }

        // Used by the appearance slider. Changing brush values in place preserves
        // the live group expansion state, app tiles, keyboard focus and drag targets.
        private void ApplyGroupAppearancePreview(string preset, int opacity)
        {
            if (_tileHost == null) return;
            Brush groupBrush = FluentUi.MainGroupBackground(preset, opacity);
            Brush borderBrush = FluentUi.MainGroupBorder(preset);
            if (_pluginWidgets != null) _pluginWidgets.ApplyAppearance(groupBrush, borderBrush);
            foreach (GroupLayoutCard group in _groupLayoutCards)
            {
                group.Card.Background = groupBrush;
                group.Card.BorderBrush = borderBrush;
            }
        }

        private bool IsMainHeaderGroup(string group)
        {
            return _config.MainHeaderGroups != null &&
                _config.MainHeaderGroups.Exists(name => String.Equals(name, group, StringComparison.OrdinalIgnoreCase));
        }

        private bool CanMountMainHeaderGroup(double left, double width)
        {
            if (_mainHeaderMiddle == null || _mainHeaderSearchReservation == null ||
                _mainHeaderSuspended || _fullscreenRestore != null || !(_mainHeaderMiddle.ActualWidth > 0)) return false;
            double middleWidth = _mainHeaderMiddle.ActualWidth;
            double reservationWidth = Math.Min(290, middleWidth);
            // The docked row measures its real children and grows in height;
            // the canvas starts below it, so only horizontal fit is needed.
            return HeaderBandRect.Finite(left) && HeaderBandRect.Finite(width) &&
                left >= 0 && width > 0 && left + width <= middleWidth - reservationWidth;
        }

        private void QueueMainHeaderGroupLayout()
        {
            if (_mainHeaderLayoutQueued || Dispatcher.HasShutdownStarted || _mainHeaderGroupHost == null ||
                _mainHeaderRequestedWidths.Count == 0) return;
            _mainHeaderLayoutQueued = true;
            Dispatcher.BeginInvoke(new Action(delegate
            {
                _mainHeaderLayoutQueued = false;
                double used = 0;
                int count = 0;
                foreach (double width in _mainHeaderRequestedWidths)
                    if (CanMountMainHeaderGroup(used, width))
                    {
                        count++;
                        used += width + MainHeaderGroupGap;
                    }
                if (_mainHeaderGroupHost.Children.Count != count) RenderTiles();
            }), DispatcherPriority.Loaded);
        }

        private double MainHeaderGroupWidth(string group, double defaultWidth)
        {
            double width;
            if (_config.MainHeaderWidths != null && _config.MainHeaderWidths.TryGetValue(group, out width) &&
                HeaderBandRect.Finite(width) && width >= MinimumMainHeaderGroupWidth && width <= 4096) return width;
            return Math.Max(MinimumMainHeaderGroupWidth, defaultWidth);
        }

        private bool CanEditMainHeaderGroup(string group)
        {
            return _canSave && !_mainHeaderSuspended && _fullscreenRestore == null &&
                _mainHeaderCards.ContainsKey(group) && (_search == null || String.IsNullOrWhiteSpace(_search.Text));
        }

        private void OrderMainHeaderCards()
        {
            if (_mainHeaderGroupHost == null || _config.MainHeaderGroups == null) return;
            int position = 0;
            foreach (string group in _config.MainHeaderGroups)
            {
                Border card;
                if (group == null || !_mainHeaderCards.TryGetValue(group, out card)) continue;
                int current = _mainHeaderGroupHost.Children.IndexOf(card);
                if (current < position) continue;
                if (current != position)
                {
                    _mainHeaderGroupHost.Children.RemoveAt(current);
                    _mainHeaderGroupHost.Children.Insert(position, card);
                }
                position++;
            }
        }

        private bool MoveMainHeaderGroup(string source, string target, bool after)
        {
            if (String.IsNullOrEmpty(source) || String.IsNullOrEmpty(target) ||
                String.Equals(source, target, StringComparison.OrdinalIgnoreCase) ||
                !CanEditMainHeaderGroup(source) || !CanEditMainHeaderGroup(target) ||
                _config.MainHeaderGroups == null) return false;
            AppConfig pending = _config.Copy();
            List<string> order = pending.MainHeaderGroups;
            int sourceIndex = order.FindIndex(item => String.Equals(item, source, StringComparison.OrdinalIgnoreCase));
            if (sourceIndex < 0) return false;
            string canonical = order[sourceIndex];
            order.RemoveAt(sourceIndex);
            int targetIndex = order.FindIndex(item => String.Equals(item, target, StringComparison.OrdinalIgnoreCase));
            if (targetIndex < 0) return false;
            int position = targetIndex + (after ? 1 : 0);
            if (position == sourceIndex) return false;
            order.Insert(position, canonical);
            if (!SaveConfigChanges(pending)) return false;
            OrderMainHeaderCards();
            return true;
        }

        private bool FitsMainHeaderResize(string group, double width)
        {
            if (!CanEditMainHeaderGroup(group) || !HeaderBandRect.Finite(width) ||
                width < MinimumMainHeaderGroupWidth || width > 4096) return false;
            double otherWidths = Math.Max(0, _mainHeaderCards.Count - 1) * MainHeaderGroupGap;
            foreach (KeyValuePair<string, Border> item in _mainHeaderCards)
                if (!String.Equals(item.Key, group, StringComparison.OrdinalIgnoreCase)) otherWidths += item.Value.Width;
            return CanMountMainHeaderGroup(otherWidths, width);
        }

        private void AttachMainHeaderGestures(string group, Border card, DockPanel title)
        {
            title.Cursor = Cursors.SizeWE;
            card.AllowDrop = true;
            DragEventHandler inspect = delegate(object sender, DragEventArgs e)
            {
                if (!e.Data.GetDataPresent(MainHeaderGroupDragFormat, false)) return;
                e.Handled = true;
                e.Effects = DragDropEffects.None;
                string source = e.Data.GetData(MainHeaderGroupDragFormat, false) as string;
                if (String.IsNullOrEmpty(source) || !String.Equals(source, _mainHeaderDragSource, StringComparison.OrdinalIgnoreCase) ||
                    !CanEditMainHeaderGroup(source) || !CanEditMainHeaderGroup(group) ||
                    String.Equals(source, group, StringComparison.OrdinalIgnoreCase)) return;
                bool after = e.GetPosition(card).X >= card.ActualWidth / 2d;
                if (e.RoutedEvent != DragDrop.DropEvent || MoveMainHeaderGroup(source, group, after))
                    e.Effects = DragDropEffects.Move;
            };
            card.DragOver += inspect;
            card.Drop += inspect;

            var handle = new System.Windows.Controls.Primitives.Thumb
            {
                Width = 16, Height = 18, Focusable = false, Cursor = Cursors.SizeWE,
                Margin = new Thickness(3, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Top,
                ToolTip = UiLanguage.T("Изменить ширину верхней группы", "Resize the upper group")
            };
            handle.Tag = "MainHeaderGroupResize";
            System.Windows.Automation.AutomationProperties.SetName(handle, Convert.ToString(handle.ToolTip));
            var hit = new FrameworkElementFactory(typeof(Border));
            hit.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            var mark = new FrameworkElementFactory(typeof(TextBlock));
            mark.SetValue(TextBlock.TextProperty, "↔");
            mark.SetValue(TextBlock.ForegroundProperty, MutedBrush);
            mark.SetValue(TextBlock.FontSizeProperty, 12d);
            mark.SetValue(TextBlock.TextAlignmentProperty, TextAlignment.Center);
            hit.AppendChild(mark);
            handle.Template = new ControlTemplate(typeof(System.Windows.Controls.Primitives.Thumb)) { VisualTree = hit };
            DockPanel.SetDock(handle, Dock.Right);
            title.Children.Insert(0, handle);
            double initial = 0, candidate = 0;
            bool active = false, allowed = false;
            Action updateHandle = delegate { handle.Opacity = title.IsMouseOver || active ? 1 : 0; };
            handle.Opacity = 0;
            title.MouseEnter += delegate { updateHandle(); };
            title.MouseLeave += delegate { updateHandle(); };
            handle.DragStarted += delegate
            {
                active = CanEditMainHeaderGroup(group);
                if (!active) return;
                initial = candidate = card.Width;

                allowed = false;
                updateHandle();
            };
            handle.DragDelta += delegate(object sender, System.Windows.Controls.Primitives.DragDeltaEventArgs e)
            {
                if (!active) return;
                // The Thumb can report displacement from its starting point
                // on each callback. Keep the actual row stationary until drop.
                candidate = Math.Max(MinimumMainHeaderGroupWidth, Math.Round(initial + e.HorizontalChange));
                allowed = FitsMainHeaderResize(group, candidate);
            };
            handle.DragCompleted += delegate(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
            {
                if (!active) return;
                active = false;
                updateHandle();
                if (e.Canceled || !allowed || !FitsMainHeaderResize(group, candidate) ||
                    Math.Abs(candidate - initial) < 0.5)
                { card.Width = initial; return; }
                AppConfig pending = _config.Copy();
                if (pending.MainHeaderWidths == null)
                    pending.MainHeaderWidths = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                pending.MainHeaderWidths[group] = candidate;
                if (SaveConfigChanges(pending)) RenderTiles();
                else card.Width = initial;
            };
        }

        private void SetMainHeaderGroup(string group)
        {
            if (!_canSave || _fullscreenRestore != null ||
                NormalizeGroupLayoutMode(_config.GroupLayoutMode) != "canvas") return;
            AppConfig pending = _config.Copy();
            if (pending.MainHeaderGroups == null) pending.MainHeaderGroups = new List<string>();
            int removed = pending.MainHeaderGroups.RemoveAll(name =>
                String.Equals(name, group, StringComparison.OrdinalIgnoreCase));
            if (removed == 0) pending.MainHeaderGroups.Add(group);
            if (pending.MainHeaderGroups.Count == 0) pending.MainHeaderGroups = null;
            if (SaveConfigChanges(pending)) RenderTiles();
        }

        private void RenderTiles()
        {
            if (_tileHost == null) return;
            // Legacy renderers are used exclusively for the one-time geometry conversion.
            // No layout selector or normal rendering path can activate them after conversion.
            if (_config.GroupingEnabled && NormalizeGroupLayoutMode(_config.GroupLayoutMode) != "canvas")
            {
                AppConfig pending = _config.Copy();
                pending.GroupLayoutMode = "canvas";
                if (!pending.CanvasInitialized)
                {
                    RenderTilesCore(true);
                    // The nine-zone layout anchors groups to the measured viewport.
                    // At startup its first real height is available in Loaded.
                    if (NormalizeGroupLayoutMode(_config.GroupLayoutMode) == "free" && !IsLoaded) return;
                    if (IsLoaded) _tilesScroller.UpdateLayout();
                    double outer = _tilesScroller.ActualWidth > 1 ? _tilesScroller.ActualWidth : Width;
                    double width = Math.Max(200, outer - _tilesScroller.Padding.Left - _tilesScroller.Padding.Right - SystemParameters.VerticalScrollBarWidth);
                    _tileHost.Measure(new Size(width, Double.PositiveInfinity));
                    _tileHost.Arrange(new Rect(0, 0, width, Math.Max(1, _tileHost.DesiredSize.Height)));
                    MigrateCanvasLayout(pending);
                }
                pending.CanvasInitialized = true;
                // Read-only or temporarily unwritable profiles still get the new layout in memory;
                // no legacy setting or user content is deleted by this conversion.
                if (!_canSave || !SaveConfigChanges(pending, false)) _config = pending;
            }
            RenderTilesCore();
        }

        private void RenderTilesCore(bool ignoreSearch = false)
        {
            if (_tileHost == null) return;
            if (_pluginWidgets != null) _pluginWidgets.DetachBoard();
            _tileHost.Children.Clear();
            _groupLayoutCards.Clear();
            _mainHeaderRequestedWidths.Clear();
            _mainHeaderMountedGroups.Clear();
            _mainHeaderCards.Clear();
            if (_mainHeaderGroupHost != null) _mainHeaderGroupHost.Children.Clear();
            double headerGroupUsed = 0;
            _freeLayoutGrid = null;
            _canvasBoard = null;
            _tilesScroller.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            _freeZoneHosts.Clear();
            _freeZoneCells.Clear();
            _freeZoneHints.Clear();
            int count = 0;
            if (!_config.GroupingEnabled)
            {
                WrapPanel list = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Stretch };
                Border zone = NewDropZone("", list);
                _tileHost.Children.Add(zone);
                foreach (AppItem item in _config.Items)
                {
                    if (!ignoreSearch && !Matches(item)) continue;
                    list.Children.Add(MakeTile(item));
                    count++;
                }
            }
            else
            {
                List<string> groups = AllGroups();
                string layoutMode = NormalizeGroupLayoutMode(_config.GroupLayoutMode);
                bool gridMode = layoutMode == "grid";
                bool freeMode = layoutMode == "free";
                bool canvasMode = layoutMode == "canvas";
                WrapPanel gridHost = null;
                StackPanel legacyList = null;
                if (canvasMode)
                {
                    _canvasBoard = new FreeCanvasBoard(FreeCanvasLayout.NormalizeStep(_config.CanvasGridStep));
                    _canvasBoard.FillViewportOnArrange = true;
                    _canvasBoard.HorizontalAlignment = HorizontalAlignment.Stretch;
                    _canvasBoard.VerticalAlignment = VerticalAlignment.Stretch;
                    _canvasBoard.CommitPlacement = SaveCanvasPlacement;
                    _canvasBoard.CanEdit = CanEditCanvas;
                    _tilesScroller.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
                    _tileHost.Children.Add(_canvasBoard);
                }
                if (gridMode)
                {
                    gridHost = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Stretch };
                    _tileHost.Children.Add(gridHost);
                }
                if (!canvasMode && !gridMode && !freeMode)
                {
                    legacyList = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
                    _tileHost.Children.Add(legacyList);
                }
                if (freeMode)
                {
                    _freeLayoutGrid = new FreeZoneBoard
                    {
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        VerticalAlignment = VerticalAlignment.Top
                    };
                    for (int i = 0; i < 9; i++)
                        _freeLayoutGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    for (int i = 0; i < 3; i++)
                        _freeLayoutGrid.ColumnDefinitions.Add(new ColumnDefinition
                        { Width = new GridLength(1, GridUnitType.Star), MinWidth = 0 });
                    for (int i = 0; i < FreeGroupZones.Length; i++)
                    {
                        string key = FreeGroupZones[i];
                        Grid content = new Grid();
                        StackPanel stack = new StackPanel { Orientation = Orientation.Vertical };
                        content.Children.Add(stack);
                        TextBlock hint = Text(FreeGroupZoneLabel(key), 11, MutedBrush);
                        hint.HorizontalAlignment = HorizontalAlignment.Center;
                        hint.VerticalAlignment = VerticalAlignment.Center;
                        hint.IsHitTestVisible = false;
                        hint.Visibility = Visibility.Collapsed;
                        content.Children.Add(hint);
                        Border cell = new Border
                        {
                            Background = Brushes.Transparent,
                            Padding = new Thickness(4),
                            AllowDrop = true,
                            Child = content,
                            ToolTip = UiLanguage.T("Перетащи сюда группу: ", "Drag a group here: ") + FreeGroupZoneLabel(key)
                        };
                        cell.Tag = new FreeGroupDropTarget(key, cell);
                        Grid.SetRow(cell, i / 3);
                        Grid.SetColumn(cell, i % 3);
                        _freeLayoutGrid.Children.Add(cell);
                        _freeZoneCells.Add(cell);
                        _freeZoneHints.Add(hint);
                        _freeZoneHosts.Add(key, stack);
                    }
                    _tileHost.Children.Add(_freeLayoutGrid);
                }
                // The special ungrouped section is only useful when it contains
                // visible applications. Keep it last, after the user-defined groups.
                bool hasUngrouped = false;
                foreach (AppItem item in _config.Items)
                    if (GroupOf(item).Length == 0 && (ignoreSearch || Matches(item)))
                    {
                        hasUngrouped = true;
                        break;
                    }
                if (hasUngrouped) groups.Add("");
                foreach (string group in groups)
                {
                    WrapPanel list = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Stretch };
                    int inGroup = 0;
                    foreach (AppItem item in _config.Items)
                    {
                        if (!String.Equals(GroupOf(item), group, StringComparison.OrdinalIgnoreCase) ||
                            (!ignoreSearch && !Matches(item)))
                            continue;
                        list.Children.Add(MakeTile(item));
                        inGroup++;
                        count++;
                    }
                    // User-defined groups remain visible even when empty so they
                    // can receive dragged tiles. "Без группы" is hidden if empty.
                    Border zone = NewDropZone(group, list);
                    Expander section = new Expander
                    {
                        IsExpanded = true, Foreground = WhiteBrush, Margin = new Thickness(0),
                        Template = FluentUi.MainGroupExpanderTemplate()
                    };
                    TextBlock heading = Text((group.Length == 0 ? UiLanguage.T("Без группы", "Ungrouped") : group) +
                        "  ·  " + inGroup, 15, WhiteBrush);
                    heading.FontWeight = FontWeights.SemiBold;
                    heading.Margin = new Thickness(5, 0, 0, 4);
                    heading.TextTrimming = TextTrimming.None;
                    heading.TextWrapping = TextWrapping.Wrap;
                    heading.ToolTip = heading.Text;
                    DockPanel headerPanel = new DockPanel { LastChildFill = true, Background = Brushes.Transparent };
                    System.Windows.Automation.AutomationProperties.SetAutomationId(headerPanel, "main-app-group-header");
                    // A plain header click still toggles; a drag cancels that
                    // click and follows the existing mode-specific board path.
                    if (group.Length == 0)
                        headerPanel.MouseLeftButtonUp += delegate { section.IsExpanded = !section.IsExpanded; };
                    if (group.Length != 0)
                    {
                        string selectedGroup = group;
                        List<string> orderedGroups = AllGroups();
                        int position = orderedGroups.FindIndex(delegate(string name)
                        { return String.Equals(name, selectedGroup, StringComparison.OrdinalIgnoreCase); });
                        ContextMenu groupMenu = new ContextMenu();
                        MenuItem up = ContextAction(UiLanguage.T("Переместить выше", "Move up"), "arrow-up", delegate { MoveGroup(selectedGroup, -1); });
                        up.IsEnabled = _canSave && position > 0;
                        MenuItem down = ContextAction(UiLanguage.T("Переместить ниже", "Move down"), "arrow-down", delegate { MoveGroup(selectedGroup, 1); });
                        down.IsEnabled = _canSave && position >= 0 && position < orderedGroups.Count - 1;
                        groupMenu.Items.Add(up);
                        groupMenu.Items.Add(down);
                        if (canvasMode && _fullscreenRestore == null)
                        {
                            bool selected = IsMainHeaderGroup(selectedGroup);
                            MenuItem headerPlacement = MenuAction(selected
                                ? UiLanguage.T("Вернуть группу в рабочую область", "Return group to workspace")
                                : UiLanguage.T("Разместить в верхней области", "Place in the upper area"),
                                delegate { SetMainHeaderGroup(selectedGroup); });
                            headerPlacement.IsEnabled = _canSave;
                            groupMenu.Items.Add(headerPlacement);
                        }
                        if (canvasMode && !IsMainHeaderGroup(selectedGroup))
                            groupMenu.Items.Add(_canvasBoard.AnchorMenu("app:" + selectedGroup));
                        groupMenu.Items.Add(new Separator());
                        groupMenu.Items.Add(ContextAction(UiLanguage.T("Переименовать группу", "Rename group"), "pencil", delegate { RenameGroup(selectedGroup); }));
                        groupMenu.Items.Add(ContextAction(UiLanguage.T("Удалить группу", "Delete group"), "trash-2", delegate { DeleteGroup(selectedGroup); }, true));
                        // Individual overrides are meaningful only for vertically
                        // stacked groups sized to their tiles, never in a compact grid.
                        if (NormalizeGroupLayoutMode(_config.GroupLayoutMode) == "vertical" &&
                            NormalizeGroupWidthMode(_config.GroupWidthMode) == "content")
                        {
                            groupMenu.Items.Add(new Separator());
                            MenuItem alignMenu = new MenuItem { Header = UiLanguage.T("Выравнивание группы", "Group alignment") };
                            string current = null;
                            if (_config.GroupAlignmentOverrides != null)
                                _config.GroupAlignmentOverrides.TryGetValue(selectedGroup, out current);
                            foreach (string option in new[] { "inherit", "left", "center", "right" })
                            {
                                string selected = option;
                                string label = option == "inherit" ? UiLanguage.T("По общему правилу", "Use shared setting") :
                                    option == "left" ? UiLanguage.T("Слева", "Left") :
                                    option == "center" ? UiLanguage.T("По центру", "Center") : UiLanguage.T("Справа", "Right");
                                MenuItem choice = MenuAction(label, delegate
                                { SetGroupAlignmentOverride(selectedGroup, selected); });
                                choice.IsCheckable = true;
                                choice.IsChecked = option == "inherit"
                                    ? NormalizeGroupOverride(current) == null
                                    : current == option;
                                choice.IsEnabled = _canSave;
                                choice.Tag = selected;
                                alignMenu.Items.Add(choice);
                            }
                            // Menu is retained when alignment changes in place.
                            // Refresh checkmarks every time the submenu opens.
                            alignMenu.SubmenuOpened += delegate
                            {
                                string selectedPreference = null;
                                if (_config.GroupAlignmentOverrides != null)
                                    _config.GroupAlignmentOverrides.TryGetValue(selectedGroup,
                                        out selectedPreference);
                                foreach (MenuItem item in alignMenu.Items)
                                {
                                    string value = item.Tag as string;
                                    item.IsChecked = value == "inherit"
                                        ? NormalizeGroupOverride(selectedPreference) == null
                                        : selectedPreference == value;
                                }
                            };
                            groupMenu.Items.Add(alignMenu);
                        }
                        if (freeMode)
                        {
                            groupMenu.Items.Add(new Separator());
                            MenuItem zoneMenu = new MenuItem { Header = UiLanguage.T("Размещение группы", "Group placement") };
                            foreach (string zoneOption in new[] { "inherit",
                                "top-left", "top-center", "top-right",
                                "middle-left", "middle-center", "middle-right",
                                "bottom-left", "bottom-center", "bottom-right" })
                            {
                                string chosenZone = zoneOption;
                                string caption = chosenZone == "inherit"
                                    ? UiLanguage.T("По общему правилу", "Use shared setting") : FreeGroupZoneLabel(chosenZone);
                                MenuItem choice = MenuAction(caption, delegate
                                { SetGroupZoneOverride(selectedGroup, chosenZone); });
                                choice.IsCheckable = true;
                                choice.IsEnabled = _canSave;
                                choice.Tag = chosenZone;
                                zoneMenu.Items.Add(choice);
                            }
                            zoneMenu.SubmenuOpened += delegate
                            {
                                string preference = null;
                                if (_config.GroupZoneOverrides != null)
                                    _config.GroupZoneOverrides.TryGetValue(selectedGroup, out preference);
                                foreach (MenuItem choice in zoneMenu.Items)
                                {
                                    string selected = choice.Tag as string;
                                    choice.IsChecked = selected == "inherit"
                                        ? preference == null : preference == selected;
                                }
                            };
                            groupMenu.Items.Add(zoneMenu);
                        }
                        headerPanel.ContextMenu = groupMenu;
                        heading.ToolTip = heading.Text + "\n" + (freeMode
                            ? UiLanguage.T("Правая кнопка — размещение группы и другие действия", "Right-click for group placement and other actions")
                            : UiLanguage.T("Правая кнопка — порядок, переименование, удаление", "Right-click to reorder, rename or delete"));

                        headerPanel.Cursor = Cursors.SizeAll;
                        headerPanel.ToolTip = canvasMode ? UiLanguage.T("Перетащить группу по свободному холсту", "Drag the group across the free canvas") : freeMode
                            ? UiLanguage.T("Перетащить в одну из девяти зон или на группу в той же зоне", "Drag to one of nine zones or onto a group in the same zone")
                            : UiLanguage.T("Перетащить на заголовок другой группы, чтобы поменять группы местами", "Drag onto another group's header to swap groups");
                        Point canvasDragStart = new Point();
                        headerPanel.PreviewMouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e)
                        {
                            if (_mainHeaderMountedGroups.Contains(selectedGroup))
                            {
                                DependencyObject pointerNode = e.OriginalSource as DependencyObject;
                                while (pointerNode != null && !Object.ReferenceEquals(pointerNode, headerPanel))
                                {
                                    if (pointerNode is System.Windows.Controls.Primitives.Thumb) return;
                                    pointerNode = FindVisualAncestor(pointerNode);
                                }
                            }
                            if (!FluentUi.IsFreeGroupHeaderSource(headerPanel, e.OriginalSource)) return;
                            _groupDragStart = e.GetPosition(this);
                            if (_canvasBoard != null) canvasDragStart = e.GetPosition(_canvasBoard);
                            _groupDragCandidate = headerPanel.CaptureMouse() ? selectedGroup : null;
                            e.Handled = _groupDragCandidate != null;
                        };
                        headerPanel.PreviewMouseLeftButtonUp += delegate(object sender, MouseButtonEventArgs e)
                        {
                            if (!String.Equals(_groupDragCandidate, selectedGroup, StringComparison.OrdinalIgnoreCase)) return;
                            _groupDragCandidate = null;
                            if (headerPanel.IsMouseCaptured) headerPanel.ReleaseMouseCapture();
                            Point point = e.GetPosition(headerPanel);
                            if (new Rect(headerPanel.RenderSize).Contains(point)) section.IsExpanded = !section.IsExpanded;
                            e.Handled = true;
                        };
                        headerPanel.LostMouseCapture += delegate
                        {
                            if (String.Equals(_groupDragCandidate, selectedGroup, StringComparison.OrdinalIgnoreCase))
                                _groupDragCandidate = null;
                        };
                        headerPanel.PreviewMouseMove += delegate(object sender, MouseEventArgs e)
                        {
                            if (_groupDragInProgress ||
                                !String.Equals(_groupDragCandidate, selectedGroup, StringComparison.OrdinalIgnoreCase) ||
                                e.LeftButton != MouseButtonState.Pressed) return;
                            Point current = e.GetPosition(this);
                            if (Math.Abs(current.X - _groupDragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
                                Math.Abs(current.Y - _groupDragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                            _groupDragCandidate = null;
                            if (headerPanel.IsMouseCaptured) headerPanel.ReleaseMouseCapture();
                            if (_mainHeaderMountedGroups.Contains(selectedGroup))
                            {
                                if (!CanEditMainHeaderGroup(selectedGroup)) return;
                                _groupDragInProgress = true;
                                _mainHeaderDragSource = selectedGroup;
                                try { DragDrop.DoDragDrop(headerPanel, new DataObject(MainHeaderGroupDragFormat, selectedGroup), DragDropEffects.Move); }
                                catch (Exception ex)
                                { ShowError(UiLanguage.T("Не удалось переместить верхнюю группу.", "Could not move the upper group."), ex); }
                                finally { _mainHeaderDragSource = null; _groupDragInProgress = false; }
                                e.Handled = true;
                                return;
                            }
                            if (!_canSave || (canvasMode && !CanEditCanvas())) return;
                            _groupDragInProgress = true;
                            try
                            {
                                DataObject data = new DataObject();
                                data.SetData(GroupDragFormat, selectedGroup);
                                if (freeMode) ShowFreeGroupZoneHints(true);
                                if (_canvasBoard != null) _canvasBoard.BeginGroupDrag("app:" + selectedGroup, canvasDragStart);
                                DragDrop.DoDragDrop(headerPanel, data, DragDropEffects.Move);
                            }
                            catch (Exception ex)
                            {
                                ShowError(UiLanguage.T("Не удалось переместить группу.", "Could not move the group."), ex);
                            }
                            finally
                            {
                                _groupDragInProgress = false;
                                ShowFreeGroupZoneHints(false);
                                if (_canvasBoard != null) _canvasBoard.EndGroupDrag();
                                ClearDropHighlight();
                            }
                            e.Handled = true;
                        };
                    }
                    headerPanel.Children.Add(heading);
                    section.Header = headerPanel;
                    section.Content = zone;
                    Action updateGroupControl = delegate
                    {
                        var toggle = section.Template.FindName("Collapse", section) as System.Windows.Controls.Primitives.ToggleButton;
                        if (toggle == null) return;
                        string action = section.IsExpanded ? UiLanguage.T("Свернуть группу", "Collapse group") :
                            UiLanguage.T("Развернуть группу", "Expand group");
                        toggle.ToolTip = action;
                        string accessibleCaption = _mainHeaderMountedGroups.Contains(group)
                            ? System.Windows.Automation.AutomationProperties.GetName(heading) : heading.Text;
                        System.Windows.Automation.AutomationProperties.SetName(toggle, action + ": " + accessibleCaption);
                    };
                    section.Loaded += delegate { updateGroupControl(); };
                    section.Expanded += delegate { updateGroupControl(); };
                    section.Collapsed += delegate { updateGroupControl(); };
                    section.Expanded += delegate { UpdateGroupWidths(); };
                    section.Collapsed += delegate { UpdateGroupWidths(); };
                    section.Tag = new GroupDropTarget(group, zone);
                    section.AllowDrop = true;
                    Border groupCard = new Border
                    {
                        Child = section, Tag = "AppShelfMainGroupCard",
                        Background = FluentUi.MainGroupBackground(_config.MainBackgroundPreset,
                            FluentUi.NormalizeGroupOpacity(_config.GroupOpacity)),
                        BorderBrush = FluentUi.MainGroupBorder(_config.MainBackgroundPreset),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(13),
                        Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(0, 0, 0, 8)
                    };
                    _groupLayoutCards.Add(new GroupLayoutCard(groupCard, group, inGroup,
                        _groupLayoutCards.Count, heading));
                    if (canvasMode)
                    {
                        string key = "app:" + group;
                        System.Windows.Automation.AutomationProperties.SetName(groupCard, group.Length == 0 ? UiLanguage.T("Без группы", "Ungrouped") : group);
                        int columns = (int)Math.Ceiling(NaturalGroupWidth(inGroup, 400) / _canvasBoard.CellStep);
                        FreeCanvasRect saved = CanvasPosition(key);
                        bool selected = !ignoreSearch && group.Length != 0 && IsMainHeaderGroup(group);
                        double width = MainHeaderGroupWidth(group, (saved == null ? columns : saved.Width) * _canvasBoard.CellStep);
                        if (selected) _mainHeaderRequestedWidths.Add(width);
                        if (selected && CanMountMainHeaderGroup(headerGroupUsed, width))
                        {
                            // The tighter dock has a fixed one-line header.
                            // Keep the item count visible when the name is long.
                            string fullCaption = heading.Text;
                            heading.Text = group;
                            heading.TextWrapping = TextWrapping.NoWrap;
                            heading.TextTrimming = TextTrimming.CharacterEllipsis;
                            heading.ToolTip = fullCaption;
                            headerPanel.ToolTip = fullCaption;
                            System.Windows.Automation.AutomationProperties.SetName(heading, fullCaption);
                            TextBlock dockedCount = Text(inGroup.ToString(System.Globalization.CultureInfo.CurrentCulture),
                                15, WhiteBrush);
                            dockedCount.FontWeight = FontWeights.SemiBold;
                            dockedCount.Margin = new Thickness(6, 0, 0, 4);
                            dockedCount.TextWrapping = TextWrapping.NoWrap;
                            dockedCount.Tag = "MainHeaderGroupCount";
                            dockedCount.IsHitTestVisible = false;
                            DockPanel.SetDock(dockedCount, Dock.Right);
                            headerPanel.Children.Insert(0, dockedCount);

                            groupCard.Width = width;
                            groupCard.Margin = new Thickness(0, 0, MainHeaderGroupGap, 0);
                            _mainHeaderGroupHost.Children.Add(groupCard);
                            _mainHeaderMountedGroups.Add(group);
                            _mainHeaderCards.Add(group, groupCard);
                            AttachMainHeaderGestures(group, groupCard, headerPanel);
                            headerGroupUsed += width + MainHeaderGroupGap;
                        }
                        else _canvasBoard.AddCard(key, groupCard, columns, saved);
                    }
                    else if (gridHost != null) gridHost.Children.Add(groupCard);
                    else if (freeMode) _freeZoneHosts[GroupZoneFor(group)].Children.Add(groupCard);
                    else legacyList.Children.Add(groupCard);
                }
            }
            OrderMainHeaderCards();
            if (WidgetsInFreeLayout() && _pluginWidgets != null)
            {
                if (_canvasBoard != null)
                    foreach (KeyValuePair<string, Border> card in _pluginWidgets.AttachCanvas())
                        _canvasBoard.AddCard(card.Key, card.Value, (int)Math.Ceiling(400.0 / _canvasBoard.CellStep), CanvasPosition(card.Key));
                else _pluginWidgets.AttachBoard(_freeZoneHosts, NormalizeGroupZone(_config.GroupDefaultZone));
            }
            if (_canvasBoard != null && _fullscreenCanvasSnapshot != null)
                _canvasBoard.SetFullscreenLayout(_fullscreenCanvasSnapshot);
            UpdateGroupWidths();
            if (_pluginWidgets != null) _pluginWidgets.ApplyAppearance(
                FluentUi.MainGroupBackground(_config.MainBackgroundPreset, FluentUi.NormalizeGroupOpacity(_config.GroupOpacity)),
                FluentUi.MainGroupBorder(_config.MainBackgroundPreset));
            _empty.Text = _config.Items.Count == 0
                ? UiLanguage.T("Пока здесь пусто.\n\nПеретащи EXE или ярлык из Проводника\nили нажми «+ Добавить».", "No apps here yet.\n\nDrag an EXE or shortcut from File Explorer\nor click + Add.")
                : UiLanguage.T("Ничего не найдено.", "No results found.");
            _empty.Visibility = count == 0 && (!WidgetsInFreeLayout() || _pluginWidgets == null || !_pluginWidgets.HasWidgets)
                ? Visibility.Visible : Visibility.Collapsed;
            ShowDefaultStatus(count);
        }

        private Border NewDropZone(string group, WrapPanel list)
        {
            Border zone = new Border
            {
                AllowDrop = true, Background = Brushes.Transparent,
                MinHeight = 58, BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(1), Padding = new Thickness(3),
                Child = list
            };
            zone.Tag = new GroupDropTarget(group, zone);
            list.AllowDrop = true;
            return zone;
        }

        private List<string> AllGroups()
        {
            List<string> groups = new List<string>();
            if (_config.Groups != null)
                foreach (string name in _config.Groups)
                    if (!String.IsNullOrWhiteSpace(name) && !ContainsGroup(groups, name)) groups.Add(name);
            foreach (AppItem item in _config.Items)
            {
                if (item == null) continue;
                string group = GroupOf(item);
                if (group.Length != 0 && !ContainsGroup(groups, group)) groups.Add(group);
            }
            return groups;
        }

        private static bool ContainsGroup(List<string> groups, string name)
        {
            foreach (string group in groups)
                if (String.Equals(group, name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private MenuItem MenuAction(string label, Action action)
        {
            MenuItem item = new MenuItem { Header = label };
            item.Click += delegate { action(); };
            return item;
        }

        private MenuItem ContextAction(string label, string icon, Action action, bool destructive = false)
        {
            MenuItem item = MenuAction(label, action);
            item.Icon = FluentUi.MenuGlyph(icon);
            if (destructive && !SystemParameters.HighContrast)
            {
                Brush danger = FluentUi.Brush("#F0A0A9");
                item.Foreground = danger;
                var path = item.Icon as System.Windows.Shapes.Path;
                if (path != null) path.Stroke = danger;
            }
            return item;
        }

        private ContextMenu MakeContextMenu(AppItem item)
        {
            ContextMenu menu = new ContextMenu();
            bool folder = String.Equals(item.Kind, "folder", StringComparison.OrdinalIgnoreCase);
            menu.Items.Add(ContextAction(folder ? UiLanguage.T("Открыть папку", "Open folder") : UiLanguage.T("Запустить", "Launch"), folder ? "folder-open" : "play",
                delegate { LaunchItem(item, false); }));
            Uri website = folder ? null : SiteLinks.ReadShortcutUrl(item.Path);
            if (!folder && website == null && Launcher.ExecutableLocation(item) != null)
            {
                MenuItem openLocation = MenuAction(
                    UiLanguage.T("Открыть расположение файла", "Open file location"), delegate
                    {
                        try { Launcher.ShowExecutableLocation(item); }
                        catch (Exception ex) { ShowError(UiLanguage.T("Не удалось открыть расположение файла.", "Could not open file location."), ex); }
                    });
                openLocation.Icon = FluentUi.MenuGlyph("folder-open");
                menu.Items.Add(openLocation);
            }
            if (folder)
            {
                menu.Items.Add(ContextAction(UiLanguage.T("Копировать путь", "Copy path"), "clipboard", delegate
                {
                    try { Clipboard.SetText(item.Path); }
                    catch (Exception ex) { ShowError(UiLanguage.T("Не удалось скопировать путь.", "Could not copy path."), ex); }
                }));
            }
            else if (website == null)
            {
                menu.Items.Add(ContextAction(UiLanguage.T("Запустить от администратора", "Run as administrator"), "shield", delegate { LaunchItem(item, true); }));
                MenuItem admin = new MenuItem
                {
                    Header = UiLanguage.T("Всегда запускать от администратора", "Always run as administrator"), Icon = FluentUi.MenuGlyph("shield-check"), IsCheckable = true,
                    IsChecked = item.RunAsAdmin, IsEnabled = _canSave
                };
                admin.Click += delegate
                {
                    int index = _config.Items.IndexOf(item);
                    if (index < 0) return;
                    AppConfig pending = _config.Copy();
                    pending.Items[index].RunAsAdmin = admin.IsChecked;
                    if (SaveConfigChanges(pending)) RenderTiles();
                    admin.IsChecked = item.RunAsAdmin;
                };
                menu.Items.Add(admin);
            }
            else
            {
                Uri address = website;
                menu.Items.Add(ContextAction(UiLanguage.T("Посмотреть адрес…", "View address…"), "link", delegate { ShowSiteAddress(address); }));
                menu.Items.Add(ContextAction(UiLanguage.T("Копировать адрес", "Copy address"), "clipboard", delegate
                {
                    try { Clipboard.SetText(address.AbsoluteUri); }
                    catch (Exception ex) { ShowError(UiLanguage.T("Не удалось скопировать адрес.", "Could not copy address."), ex); }
                }));
                MenuItem editSite = ContextAction(UiLanguage.T("Изменить адрес…", "Edit address…"), "pencil", delegate { EditSiteAddress(item); });
                editSite.IsEnabled = _canSave;
                menu.Items.Add(editSite);
            }
            menu.Items.Add(new Separator());
            menu.Items.Add(ContextAction(UiLanguage.T("Переименовать", "Rename"), "pencil", delegate { RenameItem(item); }));
            MenuItem groupsMenu = new MenuItem { Header = UiLanguage.T("Переместить в группу", "Move to group"), Icon = FluentUi.MenuGlyph("folder-input"), IsEnabled = _canSave };
            MenuItem ungrouped = MenuAction(UiLanguage.T("Без группы", "Ungrouped"), delegate { SetItemGroup(item, ""); });
            ungrouped.IsCheckable = true;
            ungrouped.IsChecked = GroupOf(item).Length == 0;
            groupsMenu.Items.Add(ungrouped);
            foreach (string name in AllGroups())
            {
                string group = name;
                MenuItem toGroup = MenuAction(group, delegate { SetItemGroup(item, group); });
                toGroup.IsCheckable = true;
                toGroup.IsChecked = String.Equals(GroupOf(item), group, StringComparison.OrdinalIgnoreCase);
                groupsMenu.Items.Add(toGroup);
            }
            groupsMenu.Items.Add(new Separator());
            groupsMenu.Items.Add(MenuAction(UiLanguage.T("+ Создать группу…", "+ Create group…"), delegate
            {
                CreateGroup(item);
            }));
            menu.Items.Add(groupsMenu);
            MenuItem left = ContextAction(UiLanguage.T("Переместить левее", "Move left"), "arrow-left", delegate { MoveItem(item, -1); });
            MenuItem right = ContextAction(UiLanguage.T("Переместить правее", "Move right"), "arrow-right", delegate { MoveItem(item, 1); });
            left.IsEnabled = _canSave;
            right.IsEnabled = _canSave;
            menu.Items.Add(left);
            menu.Items.Add(right);
            menu.Items.Add(new Separator());
            menu.Items.Add(ContextAction(UiLanguage.T("Убрать из AppShelf", "Remove from AppShelf"), "trash-2", delegate { RemoveItem(item); }, true));
            return menu;
        }

        private void ShowSiteAddress(Uri uri)
        {
            // The URL is selectable in a read-only field, including long addresses.
            Window dialog = new Window
            {
                Title = UiLanguage.T("AppShelf — Адрес сайта", "AppShelf — Website address"), Owner = this,
                Width = 530, Height = 168, MinWidth = 390,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = HeaderBrush, Foreground = WhiteBrush,
                FontFamily = new FontFamily("Segoe UI")
            };
            StackPanel layout = new StackPanel { Margin = new Thickness(16) };
            dialog.Content = layout;
            layout.Children.Add(Text(UiLanguage.T("Адрес сайта", "Website address"), 13, MutedBrush));
            TextBox link = new TextBox
            {
                Text = uri.AbsoluteUri, IsReadOnly = true,
                VerticalContentAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 6, 0, 8),
                Height = 30, Padding = new Thickness(6, 3, 6, 3)
            };
            layout.Children.Add(link);
            StackPanel buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            layout.Children.Add(buttons);
            Button copy = ActionButton(UiLanguage.T("Копировать", "Copy"), true);
            copy.Click += delegate
            {
                try { Clipboard.SetText(uri.AbsoluteUri); }
                catch (Exception ex) { ShowError(UiLanguage.T("Не удалось скопировать адрес.", "Could not copy address."), ex); }
            };
            buttons.Children.Add(copy);
            Button close = ActionButton(UiLanguage.T("Закрыть", "Close"), false);
            close.IsCancel = true;
            close.Click += delegate { dialog.Close(); };
            buttons.Children.Add(close);
            dialog.Loaded += delegate { link.Focus(); link.SelectAll(); };
            dialog.ShowDialog();
        }

        private void EditSiteAddress(AppItem item)
        {
            if (!_canSave) { ShowSaveDisabled(); return; }
            Uri previous = SiteLinks.ReadShortcutUrl(item.Path);
            if (previous == null) return;
            string proposed = InputDialog(UiLanguage.T("Изменить адрес сайта", "Edit website address"), UiLanguage.T("Новый адрес сайта:", "New website address:"), previous.AbsoluteUri);
            if (proposed == null) return;
            Uri uri;
            if (!SiteLinks.TryNormalize(proposed, out uri))
            {
                MessageBox.Show(this, UiLanguage.T("Введите корректный HTTP(S)-адрес.", "Enter a valid HTTP(S) address."),
                    "AppShelf", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (String.Equals(uri.AbsoluteUri, previous.AbsoluteUri, StringComparison.Ordinal)) return;
            foreach (AppItem existing in _config.Items)
            {
                if (Object.ReferenceEquals(existing, item)) continue;
                Uri duplicate = SiteLinks.ReadShortcutUrl(existing.Path);
                if (duplicate != null &&
                    String.Equals(duplicate.AbsoluteUri, uri.AbsoluteUri, StringComparison.Ordinal))
                {
                    MessageBox.Show(this, UiLanguage.T("Этот сайт уже добавлен.", "This website is already added."),
                        "AppShelf", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
            }
            int index = _config.Items.IndexOf(item);
            if (index < 0) return;
            string created = null;
            try
            {
                created = SiteLinks.CreateShortcut(uri);
                AppConfig pending = _config.Copy();
                pending.Items[index].Path = created;
                pending.Items[index].SourcePath = null;
                pending.Items[index].RunAsAdmin = false;
                if (!SaveConfigChanges(pending)) return;
                RenderTiles();
                ShowStatusMessage(UiLanguage.T("Адрес сайта изменён: ", "Website address changed: ") + uri.AbsoluteUri);
            }
            catch (Exception ex) { ShowError(UiLanguage.T("Не удалось изменить адрес сайта.", "Could not edit website address."), ex); }
            finally
            {
                if (created != null && !ContainsAppPath(_config.Items, created))
                {
                    try { File.Delete(created); }
                    catch (Exception ex) { ConfigStore.Log(ex); }
                }
            }
        }

        private void LaunchItem(AppItem item, bool admin)
        {
            try
            {
                Launcher.Start(item, admin);
                ShowStatusMessage(String.Equals(item.Kind, "folder", StringComparison.OrdinalIgnoreCase)
                    ? UiLanguage.T("Открыта папка: ", "Folder opened: ") + item.Name
                    : UiLanguage.T("Запущено: ", "Launched: ") + item.Name + (admin ? UiLanguage.T(" (запрошены права администратора)", " (administrator privileges requested)") : ""));
            }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode == 1223) ShowStatusMessage(UiLanguage.T("Запуск от администратора отменён.", "Run as administrator canceled."));
                else ShowError(UiLanguage.T("Не удалось запустить «", "Could not launch «") + item.Name + "».", ex);
            }
            catch (Exception ex) { ShowError(UiLanguage.T("Не удалось запустить «", "Could not launch «") + item.Name + "».", ex); }
        }

        private void SetAppSounds(bool enabled)
        {
            if (!_canSave) { ShowSaveDisabled(); return; }
            if ((_config.SoundsEnabled != false) == enabled) return;
            AppConfig pending = _config.Copy();
            pending.SoundsEnabled = enabled;
            SaveConfigChanges(pending);
        }

        private void SetRdpKeepAwake(bool enabled)
        {
            if (!_canSave) { ShowSaveDisabled(); return; }
            if (enabled == _config.RdpKeepAwake) return;
            if (enabled && !ConfirmAntiIdle(_config.AntiIdleScope, _config.AntiIdleKey, _config.AntiIdleSeconds)) return;
            AppConfig pending = _config.Copy();
            pending.RdpKeepAwake = enabled;
            if (SaveConfigChanges(pending))
            {
                UpdateMonitorVisibility();
                UpdateRdpStatus();
            }
        }

        private void SetGrouping(bool enabled)
        {
            if (!_canSave) { ShowSaveDisabled(); _groupMenuItem.IsChecked = _config.GroupingEnabled; return; }
            AppConfig pending = _config.Copy();
            pending.GroupingEnabled = enabled;
            bool saved = SaveConfigChanges(pending);
            _groupMenuItem.IsChecked = _config.GroupingEnabled;
            _newGroupMenuItem.IsEnabled = _config.GroupingEnabled;
            if (saved) RenderTiles();
        }

        private string CurrentTileDisplayMode()
        {
            string mode = _config.TileDisplayMode;
            return mode == "compact" || mode == "normal" || mode == "labeled"
                ? mode : (_config.Compact ? "compact" : "labeled");
        }

        private void UpdateTileModeMenu()
        {
            string mode = CurrentTileDisplayMode();
            _tileModeCompactMenuItem.IsChecked = mode == "compact";
            _tileModeNormalMenuItem.IsChecked = mode == "normal";
            _tileModeLabeledMenuItem.IsChecked = mode == "labeled";
        }

        private void SetTileDisplayMode(string mode)
        {
            if (mode != "compact" && mode != "normal" && mode != "labeled") return;
            if (!_canSave) { ShowSaveDisabled(); UpdateTileModeMenu(); return; }
            if (CurrentTileDisplayMode() == mode) { UpdateTileModeMenu(); return; }
            AppConfig pending = _config.Copy();
            pending.TileDisplayMode = mode;
            // Old AppShelf builds still depend on the compact Boolean.
            pending.Compact = mode != "labeled";
            bool saved = SaveConfigChanges(pending);
            UpdateTileModeMenu();
            if (saved) RenderTiles();
        }

        // A release note belongs to the compiled build, not to whichever
        // CHANGELOG.md happens to be installed alongside the executable.
        private static string CompiledReleaseNotes(string versionText)
        {
            string notesVersion = null;
            string notes = null, notesEnglish = null;
            object[] metadata = typeof(MainWindow).Assembly.GetCustomAttributes(
                typeof(System.Reflection.AssemblyMetadataAttribute), false);
            foreach (object attribute in metadata)
            {
                System.Reflection.AssemblyMetadataAttribute value =
                    attribute as System.Reflection.AssemblyMetadataAttribute;
                if (value == null) continue;
                if (value.Key == "AppShelf.ReleaseNotesVersion") notesVersion = value.Value;
                else if (value.Key == "AppShelf.ReleaseNotes") notes = value.Value;
                else if (value.Key == "AppShelf.ReleaseNotesEn") notesEnglish = value.Value;
            }
            if (UiLanguage.Current == UiLanguage.English && !String.IsNullOrWhiteSpace(notesEnglish))
                notes = notesEnglish;
            // Fail closed when release preparation updates the number but not the notes.
            return String.Equals(notesVersion, versionText, StringComparison.Ordinal) &&
                !String.IsNullOrWhiteSpace(notes) ? notes : null;
        }

        private void ShowAboutWindow()
        {
            string versionText = AppUpdate.InstalledVersionText();
            Window dialog = new Window
            {
                Title = UiLanguage.T("AppShelf — О программе", "AppShelf — About"), Owner = this,
                Width = 460, Height = 390, MinWidth = 380, MinHeight = 245,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = BackgroundBrush, Foreground = WhiteBrush,
                FontFamily = new FontFamily("Segoe UI")
            };
            FluentUi.PrepareWindow(dialog);
            DockPanel root = new DockPanel { Margin = new Thickness(20), LastChildFill = true };
            dialog.Content = root;

            // Buttons remain available even at the smallest supported window size.
            WrapPanel actions = new WrapPanel
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 9, 0, 0)
            };
            DockPanel.SetDock(actions, Dock.Bottom);
            root.Children.Add(actions);
            Func<string, string, string, Button> linkButton = delegate(string tag, string label, string vector)
            {
                Button button = ActionButton(label, false);
                button.Tag = tag;
                System.Windows.Automation.AutomationProperties.SetName(button, label);
                StackPanel content = new StackPanel { Orientation = Orientation.Horizontal };
                content.Children.Add(new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse(vector), Width = 15, Height = 15, Stretch = Stretch.Uniform,
                    Stroke = WhiteBrush, StrokeThickness = 1.6, StrokeLineJoin = PenLineJoin.Round,
                    StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0)
                });
                content.Children.Add(Text(label, 12, WhiteBrush));
                button.Content = content;
                return button;
            };
            Button license = linkButton("AboutLicense", UiLanguage.T("Лицензия", "License"),
                "M 12,3 V 21 M 6,21 H 18 M 3,7 H 21 M 6,7 L 3,13 A 3,3 0 0 0 9,13 Z M 18,7 L 15,13 A 3,3 0 0 0 21,13 Z");
            license.Click += delegate
            {
                try { Process.Start(new ProcessStartInfo("https://github.com/mishakov1c/app_shelf/blob/main/LICENSE")
                    { UseShellExecute = true }); }
                catch (Exception ex) { ShowError(UiLanguage.T("Не удалось открыть лицензию.", "Could not open license."), ex); }
            };
            actions.Children.Add(license);
            Button repository = linkButton("AboutRepository", "GitHub",
                "M 9,19 C 4.7,20.4 4.7,16.5 3,16 M 15,22 V 18.2 C 15,17.1 14.6,16.3 14.1,15.9 C 17.1,15.6 20.2,14.4 20.2,9.2 C 20.2,7.8 19.7,6.7 18.9,5.8 C 19,5.4 19.4,4 18.8,2.2 C 18.8,2.2 17.7,1.9 15.2,3.5 C 13.3,3 10.9,3 9,3.5 C 6.5,1.9 5.4,2.2 5.4,2.2 C 4.8,4 5.2,5.4 5.3,5.8 C 4.5,6.7 4,7.8 4,9.2 C 4,14.4 7.1,15.6 10.1,15.9 C 9.7,16.3 9.2,17.2 9.2,18.2 V 22");
            repository.Click += delegate
            {
                try { Process.Start(new ProcessStartInfo("https://github.com/mishakov1c/app_shelf")
                    { UseShellExecute = true }); }
                catch (Exception ex) { ShowError(UiLanguage.T("Не удалось открыть репозиторий.", "Could not open repository."), ex); }
            };
            actions.Children.Add(repository);
            Button close = ActionButton(UiLanguage.T("Закрыть", "Close"), true);
            close.IsCancel = true;
            close.Click += delegate { dialog.Close(); };
            actions.Children.Add(close);

            // The header and notes scroll together; the footer stays pinned.
            // Otherwise a short dialog could leave the notes with zero height.
            ScrollViewer notesScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            // Reuse the scoped dark scrollbar from Settings without changing other windows.
            FluentUi.StyleSettingsScroll(notesScroll);
            root.Children.Add(notesScroll);
            StackPanel scrollContent = new StackPanel();
            notesScroll.Content = scrollContent;
            StackPanel header = new StackPanel();
            scrollContent.Children.Add(header);
            header.HorizontalAlignment = HorizontalAlignment.Stretch;
            ImageSource brand = FluentUi.BrandImageSource();
            if (brand != null)
            {
                Image logo = new Image
                {
                    Source = brand, Width = 54, Height = 54, Stretch = Stretch.Uniform, Tag = "AboutBrand",
                    HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 7)
                };
                System.Windows.Automation.AutomationProperties.SetName(logo, UiLanguage.T("Логотип AppShelf", "AppShelf logo"));
                header.Children.Add(logo);
            }
            TextBlock title = Text("AppShelf", 23, WhiteBrush);
            title.FontWeight = FontWeights.Bold;
            title.TextAlignment = TextAlignment.Center;
            header.Children.Add(title);
            TextBlock number = Text(UiLanguage.T("Версия ", "Version ") + versionText, 14, AccentBrush);
            number.Margin = new Thickness(0, 4, 0, 8);
            number.TextAlignment = TextAlignment.Center;
            header.Children.Add(number);
            TextBlock description = Text(
                UiLanguage.T("Панель быстрого запуска приложений с напоминаниями, таймерами и инструментами Windows.", "Quick application launcher with reminders, timers and Windows tools."),
                12, MutedBrush);
            description.TextWrapping = TextWrapping.Wrap;
            description.TextAlignment = TextAlignment.Center;
            header.Children.Add(description);
            TextBlock author = Text(UiLanguage.T("Автор: mishakov1c", "Author: mishakov1c"), 12, MutedBrush);
            author.Margin = new Thickness(0, 10, 0, 8);
            author.TextAlignment = TextAlignment.Center;
            header.Children.Add(author);
            TextBlock licenseNotice = Text(
                "© 2026 mishakov1c · GNU GPL v3 (GPL-3.0-only).\n" +
                UiLanguage.T("Программа предоставляется без каких-либо гарантий. Полный текст — «Лицензия».", "This program is provided without warranty. See License for the full text."),
                11, MutedBrush);
            licenseNotice.TextWrapping = TextWrapping.Wrap;
            licenseNotice.TextAlignment = TextAlignment.Center;
            licenseNotice.Margin = new Thickness(0, 0, 0, 12);
            header.Children.Add(licenseNotice);

            StackPanel notesContent = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
            scrollContent.Children.Add(notesContent);
            TextBlock whatsNew = Text(UiLanguage.T("Что нового в версии ", "What's new in version ") + versionText, 14, WhiteBrush);
            whatsNew.FontWeight = FontWeights.SemiBold;
            whatsNew.Margin = new Thickness(0, 0, 0, 8);
            notesContent.Children.Add(whatsNew);
            string notes = CompiledReleaseNotes(versionText);
            if (notes == null)
            {
                TextBlock empty = Text(
                    UiLanguage.T("Список изменений для этой сборки не указан. Полная история версий — на GitHub.", "No release notes for this build. See GitHub for the full version history."),
                    12, MutedBrush);
                empty.TextWrapping = TextWrapping.Wrap;
                notesContent.Children.Add(empty);
            }
            else
            {
                foreach (string note in notes.Split(new char[] { '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    TextBlock bullet = Text("•  " + note.Trim(), 12, WhiteBrush);
                    bullet.TextWrapping = TextWrapping.Wrap;
                    bullet.Margin = new Thickness(0, 0, 0, 7);
                    notesContent.Children.Add(bullet);
                }
            }
            Button history = linkButton("AboutHistory", UiLanguage.T("Полная история изменений", "Full change history"),
                "M 3,12 A 9,9 0 1 0 5.6,5.6 L 3,8 M 3,3 V 8 H 8 M 12,7 V 12 L 15,14");
            history.HorizontalAlignment = HorizontalAlignment.Left;
            history.Margin = new Thickness(0, 6, 0, 0);
            history.Click += delegate
            {
                try { Process.Start(new ProcessStartInfo("https://github.com/mishakov1c/app_shelf/blob/main/CHANGELOG.md")
                    { UseShellExecute = true }); }
                catch (Exception ex) { ShowError(UiLanguage.T("Не удалось открыть историю изменений.", "Could not open change history."), ex); }
            };
            notesContent.Children.Add(history);
            dialog.ShowDialog();
        }

        private Window CompactDialog(Window owner, string title, string icon, double width, out StackPanel layout)
        {
            var dialog = new Window { Owner = owner, Title = title, Width = width, SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = HeaderBrush, Foreground = WhiteBrush, FontFamily = new FontFamily("Segoe UI"), ShowInTaskbar = false };
            layout = new StackPanel { Margin = new Thickness(16, 14, 16, 10) };
            dialog.Content = layout;
            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var glyph = FluentUi.MenuGlyph(icon);
            glyph.Margin = new Thickness(0, 0, 9, 0);
            DockPanel.SetDock(glyph, Dock.Left);
            header.Children.Add(glyph);
            var heading = Text(title, 17, WhiteBrush);
            heading.TextWrapping = TextWrapping.Wrap;
            heading.FontWeight = FontWeights.SemiBold;
            header.Children.Add(heading);
            layout.Children.Add(header);
            return dialog;
        }

        private Button CompactActions(Window dialog, StackPanel layout, string action, bool defaultPrimary)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 8, 0, 0) };
            var cancel = ActionButton(UiLanguage.T("Отмена", "Cancel"), false);
            cancel.IsCancel = true;
            cancel.IsDefault = !defaultPrimary;
            cancel.Click += delegate { dialog.DialogResult = false; };
            row.Children.Add(cancel);
            var primary = ActionButton(action, true);
            primary.IsDefault = defaultPrimary;
            row.Children.Add(primary);
            layout.Children.Add(row);
            if (!defaultPrimary) dialog.Loaded += delegate { cancel.Focus(); };
            return primary;
        }

        private bool ConfirmCompactAction(Window owner, string title, string icon, string warning, string action)
        {
            StackPanel layout;
            var dialog = CompactDialog(owner, title, icon, 430, out layout);
            var message = Text(warning, 13, WhiteBrush);
            message.TextWrapping = TextWrapping.Wrap;
            layout.Children.Add(message);
            CompactActions(dialog, layout, action, false).Click += delegate { dialog.DialogResult = true; };
            return dialog.ShowDialog() == true;
        }

        private string InputDialog(string title, string caption, string initial, string icon = "pencil",
            string action = null, Func<string, bool> allowed = null)
        {
            StackPanel layout;
            var dialog = CompactDialog(this, title, icon, 385, out layout);
            var label = Text(caption, 13, WhiteBrush);
            layout.Children.Add(label);
            var edit = new TextBox { Text = initial ?? "", Height = 31, Margin = new Thickness(0, 6, 0, 3),
                Padding = new Thickness(6, 4, 6, 4) };
            System.Windows.Automation.AutomationProperties.SetLabeledBy(edit, label);
            layout.Children.Add(edit);
            var error = Text(UiLanguage.T("Такая группа уже существует.", "A group with this name already exists."), 12, MutedBrush);
            if (allowed != null) layout.Children.Add(error);
            var ok = CompactActions(dialog, layout, action ?? UiLanguage.T("Сохранить", "Save"), true);
            Action validate = delegate {
                bool filled = !String.IsNullOrWhiteSpace(edit.Text);
                bool valid = filled && (allowed == null || allowed(edit.Text.Trim()));
                ok.IsEnabled = valid;
                error.Visibility = allowed != null && filled && !valid ? Visibility.Visible : Visibility.Collapsed;
            };
            edit.TextChanged += delegate { validate(); };
            ok.Click += delegate { if (ok.IsEnabled) dialog.DialogResult = true; };
            dialog.Loaded += delegate { edit.Focus(); edit.SelectAll(); };
            validate();
            return dialog.ShowDialog() == true ? edit.Text.Trim() : null;
        }

        private string CreateGroup()
        {
            return CreateGroup(null);
        }

        private string CreateGroup(AppItem item)
        {
            if (!_canSave) { ShowSaveDisabled(); return null; }
            string name = InputDialog(UiLanguage.T("Новая группа", "New group"), UiLanguage.T("Название группы:", "Group name:"), "",
                "folder-plus", UiLanguage.T("Создать", "Create"), value => !ContainsGroup(AllGroups(), value));
            if (String.IsNullOrWhiteSpace(name)) return null;
            if (ContainsGroup(AllGroups(), name))
            {
                MessageBox.Show(this, UiLanguage.T("Такая группа уже существует.", "A group with this name already exists."), "AppShelf", MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return null;
            }
            AppConfig pending = _config.Copy();
            pending.Groups.Add(name);
            pending.GroupingEnabled = true;
            if (item != null)
            {
                int index = _config.Items.IndexOf(item);
                if (index < 0) return null;
                pending.Items[index].Group = name;
            }
            if (!SaveConfigChanges(pending)) return null;
            _groupMenuItem.IsChecked = true;
            _newGroupMenuItem.IsEnabled = true;
            RenderTiles();
            return name;
        }

        // The ordering is stored in the existing groups array in apps.json.
        // No config migration or changes to application group membership needed.
        private bool SaveGroupOrder(List<string> orderedGroups)
        {
            AppConfig pending = _config.Copy();
            pending.Groups = new List<string>(orderedGroups);
            if (!SaveConfigChanges(pending)) return false;
            RenderTiles();
            return true;
        }

        private void MoveGroup(string group, int direction)
        {
            if (!_canSave) { ShowSaveDisabled(); return; }
            List<string> groups = AllGroups();
            int current = groups.FindIndex(delegate(string name)
            { return String.Equals(name, group, StringComparison.OrdinalIgnoreCase); });
            int next = current + direction;
            if (current < 0 || next < 0 || next >= groups.Count) return;
            string temp = groups[current];
            groups[current] = groups[next];
            groups[next] = temp;
            SaveGroupOrder(groups);
        }

        private bool SwapGroups(string from, string to)
        {
            if (!_canSave) { ShowSaveDisabled(); return false; }
            if (String.IsNullOrWhiteSpace(from) || String.IsNullOrWhiteSpace(to)) return false;
            List<string> groups = AllGroups();
            int a = groups.FindIndex(delegate(string name)
            { return String.Equals(name, from, StringComparison.OrdinalIgnoreCase); });
            int b = groups.FindIndex(delegate(string name)
            { return String.Equals(name, to, StringComparison.OrdinalIgnoreCase); });
            if (a < 0 || b < 0 || a == b) return false;
            string temp = groups[a];
            groups[a] = groups[b];
            groups[b] = temp;
            return SaveGroupOrder(groups);
        }

        private bool SetGroupZoneOverride(string group, string value)
        {
            if (!_canSave) { ShowSaveDisabled(); return false; }
            if (String.IsNullOrWhiteSpace(group) ||
                (value != "inherit" && Array.IndexOf(FreeGroupZones, value) < 0))
                return false;
            AppConfig pending = _config.Copy();
            Dictionary<string, string> overrides = pending.GroupZoneOverrides ??
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string key in new List<string>(overrides.Keys))
                if (String.Equals(key, group, StringComparison.OrdinalIgnoreCase))
                    overrides.Remove(key);
            if (value != "inherit") overrides[group] = value;
            pending.GroupZoneOverrides = overrides.Count == 0 ? null : overrides;
            if (!SaveConfigChanges(pending)) return false;
            RenderTiles();
            return true;
        }

        private void SetGroupAlignmentOverride(string group, string value)
        {
            if (!_canSave) { ShowSaveDisabled(); return; }
            if (String.IsNullOrWhiteSpace(group) ||
                (value != "inherit" && NormalizeGroupOverride(value) == null)) return;
            AppConfig pending = _config.Copy();
            Dictionary<string, string> overrides = pending.GroupAlignmentOverrides ??
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            overrides.Remove(group);
            if (value != "inherit") overrides[group] = value;
            pending.GroupAlignmentOverrides = overrides.Count == 0 ? null : overrides;
            if (SaveConfigChanges(pending)) UpdateGroupWidths();
        }

        private void RenameGroup(string name)
        {
            if (!_canSave) { ShowSaveDisabled(); return; }
            string newName = InputDialog(UiLanguage.T("Переименовать группу", "Rename group"),
                UiLanguage.T("Новое название:", "New name:"), name, "pencil", null, value => value == name || !ContainsGroup(AllGroups(), value));
            if (String.IsNullOrWhiteSpace(newName) || newName == name) return;
            if (ContainsGroup(AllGroups(), newName))
            {
                MessageBox.Show(this, UiLanguage.T("Такая группа уже существует.", "A group with this name already exists."), "AppShelf", MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }
            AppConfig pending = _config.Copy();
            if (pending.MainHeaderGroups != null)
                for (int i = 0; i < pending.MainHeaderGroups.Count; i++)
                    if (String.Equals(pending.MainHeaderGroups[i], name, StringComparison.OrdinalIgnoreCase))
                        pending.MainHeaderGroups[i] = newName;
            double headerWidth;
            if (pending.MainHeaderWidths != null && pending.MainHeaderWidths.TryGetValue(name, out headerWidth))
            {
                pending.MainHeaderWidths.Remove(name);
                pending.MainHeaderWidths[newName] = headerWidth;
            }
            for (int i = 0; i < pending.Groups.Count; i++)
                if (String.Equals(pending.Groups[i], name, StringComparison.OrdinalIgnoreCase))
                    pending.Groups[i] = newName;
            foreach (AppItem item in pending.Items)
                if (String.Equals(GroupOf(item), name, StringComparison.OrdinalIgnoreCase)) item.Group = newName;
            foreach (var layout in pending.AllCanvasLayouts())
            {
                foreach (string key in new List<string>(layout.Keys))
                    if (String.Equals(key, "app:" + name, StringComparison.OrdinalIgnoreCase))
                    {
                        FreeCanvasRect rect = layout[key];
                        layout.Remove(key);
                        layout["app:" + newName] = rect;
                        break;
                    }
            }
            if (pending.GroupZoneOverrides != null)
            {
                foreach (string key in new List<string>(pending.GroupZoneOverrides.Keys))
                    if (String.Equals(key, name, StringComparison.OrdinalIgnoreCase))
                    {
                        string savedZone = pending.GroupZoneOverrides[key];
                        pending.GroupZoneOverrides.Remove(key);
                        pending.GroupZoneOverrides[newName] = savedZone;
                        break;
                    }
            }
            if (pending.GroupAlignmentOverrides != null)
            {
                string previousKey = null;
                foreach (string key in pending.GroupAlignmentOverrides.Keys)
                    if (String.Equals(key, name, StringComparison.OrdinalIgnoreCase))
                        { previousKey = key; break; }
                if (previousKey != null)
                {
                    string preference = pending.GroupAlignmentOverrides[previousKey];
                    pending.GroupAlignmentOverrides.Remove(previousKey);
                    pending.GroupAlignmentOverrides[newName] = preference;
                }
            }
            if (SaveConfigChanges(pending)) RenderTiles();
        }

        private void DeleteGroup(string name)
        {
            if (!_canSave) { ShowSaveDisabled(); return; }
            if (MessageBox.Show(this, UiLanguage.T("Удалить группу «", "Delete group «") + name + "»?\n" +
                UiLanguage.T("Приложения останутся в AppShelf и перейдут в «Без группы».", "Applications will remain in AppShelf and move to Ungrouped."), "AppShelf",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            AppConfig pending = _config.Copy();
            if (pending.MainHeaderGroups != null)
            {
                pending.MainHeaderGroups.RemoveAll(group => String.Equals(group, name, StringComparison.OrdinalIgnoreCase));
                if (pending.MainHeaderGroups.Count == 0) pending.MainHeaderGroups = null;
            }
            if (pending.MainHeaderWidths != null)
            {
                pending.MainHeaderWidths.Remove(name);
                if (pending.MainHeaderWidths.Count == 0) pending.MainHeaderWidths = null;
            }
            pending.Groups.RemoveAll(delegate(string group)
            { return String.Equals(group, name, StringComparison.OrdinalIgnoreCase); });
            foreach (AppItem item in pending.Items)
                if (String.Equals(GroupOf(item), name, StringComparison.OrdinalIgnoreCase)) item.Group = "";
            foreach (var layout in pending.AllCanvasLayouts())
                foreach (string key in new List<string>(layout.Keys))
                    if (String.Equals(key, "app:" + name, StringComparison.OrdinalIgnoreCase))
                        layout.Remove(key);
            if (pending.GroupZoneOverrides != null)
            {
                foreach (string key in new List<string>(pending.GroupZoneOverrides.Keys))
                    if (String.Equals(key, name, StringComparison.OrdinalIgnoreCase))
                        pending.GroupZoneOverrides.Remove(key);
                if (pending.GroupZoneOverrides.Count == 0) pending.GroupZoneOverrides = null;
            }
            if (pending.GroupAlignmentOverrides != null)
            {
                pending.GroupAlignmentOverrides.Remove(name);
                if (pending.GroupAlignmentOverrides.Count == 0)
                    pending.GroupAlignmentOverrides = null;
            }
            if (SaveConfigChanges(pending)) RenderTiles();
        }

        private void SetItemGroup(AppItem item, string group)
        {
            if (!_canSave) { ShowSaveDisabled(); return; }
            int index = _config.Items.IndexOf(item);
            if (index < 0) return;
            AppConfig pending = _config.Copy();
            pending.Items[index].Group = group ?? "";
            if (SaveConfigChanges(pending)) RenderTiles();
        }

        private void MoveItem(AppItem item, int step)
        {
            if (!_canSave) { ShowSaveDisabled(); return; }
            List<AppItem> visible = new List<AppItem>();
            foreach (AppItem other in _config.Items)
            {
                if (_config.GroupingEnabled && !String.Equals(GroupOf(item), GroupOf(other),
                    StringComparison.OrdinalIgnoreCase)) continue;
                visible.Add(other);
            }
            int index = visible.IndexOf(item);
            int next = index + step;
            if (index < 0 || next < 0 || next >= visible.Count) return;
            int i = _config.Items.IndexOf(item);
            int j = _config.Items.IndexOf(visible[next]);
            AppConfig pending = _config.Copy();
            AppItem moved = pending.Items[i];
            pending.Items[i] = pending.Items[j];
            pending.Items[j] = moved;
            if (SaveConfigChanges(pending)) RenderTiles();
        }

        private void RenameItem(AppItem item)
        {
            if (!_canSave) { ShowSaveDisabled(); return; }
            string name = InputDialog(
                String.Equals(item.Kind, "folder", StringComparison.OrdinalIgnoreCase)
                    ? UiLanguage.T("Переименовать папку в AppShelf", "Rename folder in AppShelf") : UiLanguage.T("Переименовать приложение", "Rename application"),
                UiLanguage.T("Подпись плитки:", "Tile label:"), item.Name);
            if (String.IsNullOrWhiteSpace(name)) return;
            int index = _config.Items.IndexOf(item);
            if (index < 0) return;
            AppConfig pending = _config.Copy();
            pending.Items[index].Name = name;
            if (SaveConfigChanges(pending)) RenderTiles();
        }

        private void RemoveItem(AppItem item)
        {
            if (!_canSave) { ShowSaveDisabled(); return; }
            if (MessageBox.Show(this, UiLanguage.T("Убрать «", "Remove «") + item.Name + UiLanguage.T("» из AppShelf?\n", "» from AppShelf?\n") +
                (String.Equals(item.Kind, "folder", StringComparison.OrdinalIgnoreCase)
                    ? UiLanguage.T("Сама папка и её содержимое не будут удалены.", "The folder and its contents will not be deleted.")
                    : UiLanguage.T("Оригинальный ярлык и программа не будут удалены.", "The original shortcut and program will not be deleted.")), "AppShelf",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            int index = _config.Items.IndexOf(item);
            if (index < 0) return;
            AppConfig pending = _config.Copy();
            pending.Items.RemoveAt(index);
            if (!SaveConfigChanges(pending)) return;
            // Save keeps copies referenced by the new .bak and retires them on a later rotation.
            RenderTiles();
        }

        // Package #11: one independent countdown, never linked to Pomodoro.
        private void UpdateCountdownAvailability()
        {
            if (_config.ShowCountdownTimer == false)
            {
                if (_countdownTimer != null) { _countdownTimer.Stop(); _countdownTimer = null; }
                if (_countdownEngine != null)
                    _countdownEngine.Reset(_countdownEngine.DurationSeconds);
                UpdateTimerTabsAvailability();
                UpdateCountdownUi();
                return;
            }
            UpdateTimerTabsAvailability();
            if (_countdownTimer == null && _weatherTimer != null)
            {
                _countdownTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
                _countdownTimer.Tick += delegate { TickCountdown(); };
                _countdownTimer.Start();
            }
        }

        private void TickCountdown()
        {
            if (_countdownEngine != null && _countdownEngine.Advance(DateTime.UtcNow))
            {
                PlayNotificationSound(NotificationKind.Countdown);
                try { DeliverNotification(new NotificationRequest(NotificationKind.Countdown, 6000,
                    UiLanguage.T("AppShelf · Таймер", "AppShelf · Timer"), UiLanguage.T("Время вышло.", "Time is up.")), false); }
                catch (Exception ex) { ConfigStore.Log(ex); }
                ShowStatusMessage(UiLanguage.T("Таймер завершён.", "Timer completed."));
            }
            UpdateCountdownUi();
        }

        private static string CountdownClock(TimeSpan left)
        {
            int seconds = Math.Max(0, (int)Math.Ceiling(left.TotalSeconds));
            return (seconds / 3600).ToString("00") + ":" +
                (seconds / 60 % 60).ToString("00") + ":" +
                (seconds % 60).ToString("00");
        }

        private bool CountdownActive
        {
            get { return _config.ShowCountdownTimer != false && (_countdownEngine.Running || _countdownEngine.Paused); }
        }

        private bool PomodoroActive
        {
            get { return _config.ShowPomodoro && (_pomodoroRunning || _pomodoroPaused); }
        }

        private void UpdateTimersIndicator()
        {
            if (_timersText == null || _countdownEngine == null) return;
            bool countdownActive = CountdownActive;
            bool pomodoroActive = PomodoroActive;
            string countdown = CountdownClock(_countdownEngine.RemainingAt(DateTime.UtcNow)) + (_countdownEngine.Paused ? " ⏸" : " ▶");
            int seconds = Math.Max(0, (int)Math.Ceiling(PomodoroRemainingNow().TotalSeconds));
            string pomodoro = (seconds / 60).ToString("00") + ":" + (seconds % 60).ToString("00") + (_pomodoroPaused ? " ⏸" : " ▶");
            if (_tabataEngine.Active)
            {
                string tabata = CountdownClock(_tabataEngine.RemainingAt(DateTime.UtcNow)).Substring(3) +
                    (_tabataEngine.Paused ? " ⏸" : " ▶");
                if (countdownActive || pomodoroActive)
                {
                    List<string> active = new List<string>();
                    if (countdownActive) active.Add(UiLanguage.T("Т ", "T ") + countdown);
                    if (pomodoroActive) active.Add(UiLanguage.T("П ", "P ") + pomodoro);
                    active.Add(UiLanguage.T("Тб ", "Tb ") + tabata);
                    _timersText.Text = String.Join(" · ", active);
                }
                else _timersText.Text = UiLanguage.T("Табата: ", "Tabata: ") + tabata;
            }
            else if (countdownActive && pomodoroActive)
                _timersText.Text = UiLanguage.T("Т ", "T ") + countdown + UiLanguage.T(" · П ", " · P ") + pomodoro;
            else if (countdownActive) _timersText.Text = UiLanguage.T("Таймер: ", "Timer: ") + countdown;
            else if (pomodoroActive) _timersText.Text = UiLanguage.T("Помодоро: ", "Pomodoro: ") + PomodoroPhaseName() + " " + pomodoro;
            else _timersText.Text = UiLanguage.T("Таймеры", "Timers");
            UpdateFloatingShelves("timer");
        }

        private void UpdateCountdownUi()
        {
            if (_countdownEngine == null) return;
            string clock = CountdownClock(_countdownEngine.RemainingAt(DateTime.UtcNow));
            if (_countdownText != null)
                _countdownText.Text = UiLanguage.T("Таймер: ", "Timer: ") + clock +
                    (_countdownEngine.Running ? " ▶" : _countdownEngine.Paused ? " ⏸" : "");
            if (_countdownClock != null) _countdownClock.Text = clock;
            if (_countdownStage != null)
                _countdownStage.Text = _countdownEngine.Completed ? UiLanguage.T("Время вышло", "Time is up") :
                    _countdownEngine.Running ? UiLanguage.T("Идёт отсчёт", "Counting down") :
                    _countdownEngine.Paused ? UiLanguage.T("Пауза", "Paused") : UiLanguage.T("Готов к запуску", "Ready to start");
            if (_countdownToggle != null)
                _countdownToggle.Content = _countdownEngine.Running ? UiLanguage.T("Пауза", "Pause") :
                    _countdownEngine.Paused ? UiLanguage.T("Продолжить", "Resume") : UiLanguage.T("Старт", "Start");
            bool editable = !_countdownEngine.Running && !_countdownEngine.Paused;
            if (_countdownHours != null) _countdownHours.IsEnabled = editable;
            if (_countdownMinutes != null) _countdownMinutes.IsEnabled = editable;
            if (_countdownSeconds != null) _countdownSeconds.IsEnabled = editable;
            if (_countdownDurationPicker != null) _countdownDurationPicker.IsEnabled = editable;
            if (_countdownPresets != null) _countdownPresets.IsEnabled = editable;
            if (_pluginWidgets != null) _pluginWidgets.RefreshCoreWidget(CoreWidgetSource.Countdown);
            UpdateTimersIndicator();
        }

        private void ToggleCountdown()
        {
            if (_config.ShowCountdownTimer == false) return;
            DateTime now = DateTime.UtcNow;
            if (_countdownEngine.Running)
            {
                if (_countdownEngine.Advance(now))
                {
                    // The event must be delivered even if the UI thread was blocked.
                    PlayNotificationSound(NotificationKind.Countdown);
                    try { DeliverNotification(new NotificationRequest(NotificationKind.Countdown, 6000,
                        UiLanguage.T("AppShelf · Таймер", "AppShelf · Timer"), UiLanguage.T("Время вышло.", "Time is up.")), false); }
                    catch (Exception ex) { ConfigStore.Log(ex); }
                    ShowStatusMessage(UiLanguage.T("Таймер завершён.", "Timer completed."));
                }
                else _countdownEngine.Pause(now);
            }
            // With no editor the card starts the existing configured duration.
            else if (_countdownEngine.Paused || _countdownHours == null) _countdownEngine.Start(now);
            else
            {
                int h, m, sec;
                if (!Int32.TryParse(_countdownHours.Text, out h) || h < 0 || h > 23 ||
                    !Int32.TryParse(_countdownMinutes.Text, out m) || m < 0 || m > 59 ||
                    !Int32.TryParse(_countdownSeconds.Text, out sec) || sec < 0 || sec > 59 ||
                    h + m + sec == 0)
                {
                    MessageBox.Show(_timersWindow, UiLanguage.T("Укажи время от 00:00:01 до 23:59:59.", "Enter a duration from 00:00:01 to 23:59:59."),
                        UiLanguage.T("AppShelf · Таймер", "AppShelf · Timer"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                int duration = h * 3600 + m * 60 + sec;
                _countdownEngine.Reset(duration);
                _countdownEngine.Start(now);
                if (_canSave && _config.CountdownDurationSeconds != duration)
                {
                    AppConfig pending = _config.Copy();
                    pending.CountdownDurationSeconds = duration;
                    SaveConfigChanges(pending, false);
                }
            }
            UpdateCountdownUi();
        }

        private void ResetCountdown()
        {
            _countdownEngine.Reset(_countdownEngine.DurationSeconds);
            UpdateCountdownUi();
        }

        private void ShowCountdownWindow()
        {
            if (_config.ShowCountdownTimer != false) ShowTimersWindow("countdown");
        }

        private void ShowTimersWindow(string tab)
        {
            if (_timersWindow == null)
            {
                // The new timer window opens on its owner's display. Temporarily
                // cap saved/default size during restore, not a user's later resize.
                double initialCap = tab == "tabata" ? TabataHeightCap(TabataWorkAreaHeight(this)) : Double.PositiveInfinity;
                Window dialog = new Window
                {
                    Title = UiLanguage.T("AppShelf — Таймеры", "AppShelf — Timers"), Owner = this,
                    Width = tab == "countdown" ? 620 : Math.Max(560, Math.Min(968, SystemParameters.WorkArea.Width - 24)),
                    Height = Math.Min(tab == "countdown" ? 560 : 350, initialCap), MinWidth = 560,
                    MinHeight = Math.Min(350, initialCap), MaxHeight = initialCap,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                };
                FluentUi.PrepareWindow(dialog);
                if (!Double.IsPositiveInfinity(initialCap)) dialog.ClearValue(MaxHeightProperty);
                _timersWindow = dialog;
                TrackTabataWorkArea(dialog);
                _timerTabs = new TabControl { Background = dialog.Background, Foreground = WhiteBrush,
                    BorderThickness = new Thickness(0), Margin = new Thickness(12, 8, 12, 8),
                    HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
                _timerTabs.ItemContainerStyle = TimerTabStyle();
                _countdownTab = new TabItem { Header = UiLanguage.T("Обычный таймер", "Countdown"),
                    Tag = "countdown", HeaderTemplate = TimerHeader("Countdown"), Content = BuildCountdownPage() };
                _pomodoroTab = new TabItem { Header = UiLanguage.T("Помодоро", "Pomodoro"),
                    Tag = "pomodoro", HeaderTemplate = TimerHeader("Pomodoro"), Content = BuildPomodoroPage(dialog) };
                _tabataTab = new TabItem { Header = UiLanguage.T("Табата", "Tabata"),
                    Tag = "tabata", HeaderTemplate = TimerHeader("Tabata"), Content = BuildTabataPage() };
                Dictionary<string, TabItem> tabsByKey = new Dictionary<string, TabItem>
                {
                    { "countdown", _countdownTab }, { "pomodoro", _pomodoroTab }, { "tabata", _tabataTab }
                };
                _orderedTimerTabs = new ObservableCollection<TabItem>();
                foreach (string key in TimerTabOrder.Normalize(_config.TimerTabOrder))
                    _orderedTimerTabs.Add(tabsByKey[key]);
                _timerTabs.ItemsSource = _orderedTimerTabs;
                _timerTabDrag = new TimerTabDrag(_timerTabs, dialog, MoveTimerTab);
                _timerTabs.SelectionChanged += delegate(object sender, SelectionChangedEventArgs e)
                {
                    if (e.OriginalSource == _timerTabs) UpdateTimerMinHeight();
                };
                dialog.Content = _timerTabs;
                dialog.Closed += delegate
                {
                    _timerTabDrag.Cancel();
                    _timerTabDrag = null;
                    _orderedTimerTabs = null;
                    _timersWindow = null;
                    _timerTabs = null;
                    _countdownTab = null;
                    _pomodoroTab = null;
                    _countdownClock = null;
                    _countdownStage = null;
                    _countdownToggle = null;
                    _countdownHours = null;
                    _countdownMinutes = null;
                    _countdownSeconds = null;
                    _countdownDurationPicker = null;
                    _countdownPresets = null;
                    _tabataFace = _pomodoroFace = null;
                    _pomodoroClock = null;
                    _pomodoroStage = null;
                    _pomodoroToggle = null;
                    _tabataTab = null;
                    _tabataStage = _tabataClock = null;
                    _tabataProgress = null;
                    _tabataToggle = null;
                };
                UpdateCountdownUi();
                UpdatePomodoroUi();
                UpdateTabataUi();
            }
            UpdateTimerTabsAvailability();
            TabItem destination = tab == "tabata" ? _tabataTab : tab == "pomodoro" ? _pomodoroTab : _countdownTab;
            _timerTabs.SelectedItem = destination;
            UpdateTimerMinHeight();
            if (_timersWindow.WindowState == WindowState.Minimized)
                _timersWindow.WindowState = WindowState.Normal;
            if (!_timersWindow.IsVisible) _timersWindow.Show();
            _timersWindow.Activate();
            // Activation can restore focus to the previously clicked tab header.
            if (_timerTabs.SelectedItem != destination)
            {
                _timerTabs.SelectedItem = destination;
                destination.Focus();
            }
        }

        private void MoveTimerTab(TabItem source, TabItem target, bool before)
        {
            List<TabItem> visible = new List<TabItem>();
            foreach (TabItem tab in _orderedTimerTabs)
                if (tab.Visibility == Visibility.Visible) visible.Add(tab);
            if (source == target || !visible.Remove(source)) return;
            int destination = visible.IndexOf(target);
            if (destination < 0) return;
            visible.Insert(destination + (before ? 0 : 1), source);

            List<TabItem> desired = new List<TabItem>(_orderedTimerTabs);
            bool changed = false;
            for (int index = 0, next = 0; index < desired.Count; index++)
            {
                if (desired[index].Visibility != Visibility.Visible) continue;
                TabItem reordered = visible[next++];
                if (desired[index] != reordered) changed = true;
                desired[index] = reordered;
            }
            if (!changed) return;
            AppConfig pending = _config.Copy();
            pending.TimerTabOrder = desired.ConvertAll(tab => (string)tab.Tag);
            if (!SaveConfigChanges(pending)) return;

            object selected = _timerTabs.SelectedItem;
            for (int index = 0; index < desired.Count; index++)
            {
                int current = _orderedTimerTabs.IndexOf(desired[index]);
                if (current != index) _orderedTimerTabs.Move(current, index);
            }
            _timerTabs.SelectedItem = selected;
        }

        private void UpdateTimerTabsAvailability()
        {
            if (_timersWindow == null) return;
            bool countdown = _config.ShowCountdownTimer != false;
            bool pomodoro = _config.ShowPomodoro;
            _countdownTab.Visibility = countdown ? Visibility.Visible : Visibility.Collapsed;
            _pomodoroTab.Visibility = pomodoro ? Visibility.Visible : Visibility.Collapsed;
            _countdownTab.IsEnabled = countdown;
            _pomodoroTab.IsEnabled = pomodoro;
            if ((!countdown && _timerTabs.SelectedItem == _countdownTab) ||
                (!pomodoro && _timerTabs.SelectedItem == _pomodoroTab))
                _timerTabs.SelectedItem = countdown ? _countdownTab : pomodoro ? _pomodoroTab : _tabataTab;
        }

        private void ShowTabataWindow()
        {
            if (_tabataEngine.Stage == TabataStage.Ready)
                _tabataEngine.Reset(_config.TabataSettings ?? TabataIntervals.Standard);
            ShowTimersWindow("tabata");
            UpdateTabataUi();
        }

        private static string TabataStageName(TabataStage stage)
        {
            switch (stage)
            {
                case TabataStage.Prepare: return UiLanguage.T("Подготовка", "Get ready");
                case TabataStage.Work: return UiLanguage.T("Работа", "Work");
                case TabataStage.Rest: return UiLanguage.T("Отдых", "Rest");
                case TabataStage.CycleRest: return UiLanguage.T("Отдых между циклами", "Rest between cycles");
                case TabataStage.Complete: return UiLanguage.T("Завершено", "Complete");
                default: return UiLanguage.T("Готов к запуску", "Ready to start");
            }
        }

        private void UpdateTabataUi()
        {
            if (_tabataClock != null)
            {
                TabataStage stage = _tabataEngine.Stage;
                TabataIntervals plan = _tabataEngine.Intervals;
                TimeSpan left = _tabataEngine.RemainingAt(DateTime.UtcNow);
                int duration = stage == TabataStage.Rest ? plan.Rest : stage == TabataStage.CycleRest ? plan.CycleRest :
                    stage == TabataStage.Prepare || (stage == TabataStage.Ready && plan.Prepare > 0) ? plan.Prepare : plan.Work;
                _tabataFace.Ring.ShowRemaining(left, duration);
                _tabataClock.Text = CountdownClock(left).Substring(3);
                _tabataStage.Text = TabataStageName(stage) + (_tabataEngine.Paused ? UiLanguage.T(" · Пауза", " · Paused") : "");
                TabataStagePalette palette = _tabataFace.TabataPalette;
                _tabataStage.Foreground = stage == TabataStage.Prepare ? palette.Secondary : palette.Text;
                _tabataFace.SetTabataCount(UiLanguage.T("Раунд ", "Round ") + _tabataEngine.Round + UiLanguage.T(" из ", " of ") + plan.Rounds +
                    (plan.Cycles > 1 ? UiLanguage.T("\nЦикл ", "\nCycle ") + _tabataEngine.Cycle + UiLanguage.T(" из ", " of ") + plan.Cycles : ""));
                _tabataProgress.Foreground = stage == TabataStage.Work ? palette.Work : stage == TabataStage.Rest ? palette.Rest :
                    stage == TabataStage.CycleRest ? palette.CycleRest : stage == TabataStage.Complete ? palette.Text : palette.Prepare;
                _tabataProgress.Maximum = plan.Rounds;
                _tabataProgress.Value = _tabataEngine.FinishedRounds;
                // Project the engine state and schedule without advancing the workout.
                string currentExercise = stage == TabataStage.Work ? _tabataEngine.ExerciseName : "";
                TabataStage? next = null;
                string nextExercise = "";
                if (stage == TabataStage.Ready)
                {
                    next = plan.Prepare > 0 ? TabataStage.Prepare : TabataStage.Work;
                    if (next == TabataStage.Work) nextExercise = plan.RoundName(1);
                }
                else if (stage == TabataStage.Prepare)
                {
                    next = TabataStage.Work;
                    nextExercise = plan.RoundName(1);
                }
                else if (stage == TabataStage.Rest || stage == TabataStage.CycleRest)
                {
                    next = TabataStage.Work;
                    nextExercise = _tabataEngine.ExerciseName;
                }
                else if (stage == TabataStage.Work)
                {
                    next = _tabataEngine.Round < plan.Rounds ? TabataStage.Rest :
                        _tabataEngine.Cycle < plan.Cycles ? TabataStage.CycleRest : TabataStage.Complete;
                }
                int nextSeconds = next == TabataStage.Prepare ? plan.Prepare : next == TabataStage.Work ? plan.Work :
                    next == TabataStage.Rest ? plan.Rest : next == TabataStage.CycleRest ? plan.CycleRest : 0;
                string summary = stage == TabataStage.Ready
                    ? plan.Work + UiLanguage.T(" с работы · ", " s work · ") + plan.Rest + UiLanguage.T(" с отдыха", " s rest")
                    : stage == TabataStage.Complete ? UiLanguage.T("Тренировка завершена", "Workout complete") : "";
                _tabataFace.SetTabataStages(TabataStageName(stage), currentExercise, summary,
                    !next.HasValue ? "—" : next.Value == TabataStage.Complete ? UiLanguage.T("Завершение", "Finish") : TabataStageName(next.Value),
                    nextExercise, nextSeconds > 0 ? CountdownClock(TimeSpan.FromSeconds(nextSeconds)).Substring(3) : "");
                _tabataToggle.Content = _tabataEngine.Running ? UiLanguage.T("Пауза", "Pause") :
                    _tabataEngine.Paused ? UiLanguage.T("Продолжить", "Resume") : UiLanguage.T("Старт", "Start");
            }
            if (_pluginWidgets != null) _pluginWidgets.RefreshCoreWidget(CoreWidgetSource.Tabata);
            UpdateTimersIndicator();
        }

        private static readonly Brush TabataCycleRestBrush = FluentUi.Brush("#D9ABFF");

        private void TickTabata()
        {
            TabataCue cue = _tabataEngine.Advance(DateTime.UtcNow);
            if (!_tabataEngine.Running) _tabataTimer.Stop();
            HandleTabataCue(cue);
            UpdateTabataUi();
        }

        private void HandleTabataCue(TabataCue cue)
        {
            if (cue == TabataCue.None) return;
            int generation = System.Threading.Interlocked.Increment(ref _tabataSoundGeneration);
            DateTime expires = DateTime.UtcNow.AddMilliseconds(750);
            if (!_notificationsMuted && !_tabataEngine.DelayedSample)
                NotificationAudio.PlayTabata(_config, cue, delegate
                {
                    return generation == System.Threading.Volatile.Read(ref _tabataSoundGeneration) && DateTime.UtcNow < expires;
                });
            if (cue != TabataCue.Complete) return;
            try
            {
                DeliverNotification(new NotificationRequest(NotificationKind.Tabata, 6000,
                    UiLanguage.T("AppShelf · Табата", "AppShelf · Tabata"),
                    UiLanguage.T("Тренировка завершена.", "Workout complete.")), false);
            }
            catch (Exception ex) { ConfigStore.Log(ex); }
        }

        private void ToggleTabata(TabataIntervals draft)
        {
            DateTime now = DateTime.UtcNow;
            if (_tabataEngine.Running)
            {
                _tabataTimer.Stop();
                System.Threading.Interlocked.Increment(ref _tabataSoundGeneration);
                HandleTabataCue(_tabataEngine.Pause(now));
            }
            else
            {
                if (_tabataTimer == null)
                {
                    _tabataTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
                    _tabataTimer.Tick += delegate { TickTabata(); };
                }
                if (_tabataEngine.Paused) _tabataEngine.Resume(now);
                else HandleTabataCue(_tabataEngine.Start(draft, now));
                _tabataTimer.Start();
            }
            UpdateTabataUi();
        }

        private void ResetTabata()
        {
            if (_tabataTimer != null) _tabataTimer.Stop();
            System.Threading.Interlocked.Increment(ref _tabataSoundGeneration);
            _tabataEngine.Reset(_config.TabataSettings ?? TabataIntervals.Standard);
            UpdateTabataUi();
        }

        private bool ConfirmTabataReduction()
        {
            return MessageBox.Show(_timersWindow,
                UiLanguage.T("В удаляемых раундах есть названия упражнений. Уменьшить число раундов и убрать эти названия?",
                    "Removed rounds have exercise names. Reduce the round count and discard those names?"),
                UiLanguage.T("Табата", "Tabata"), MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
        }

        // The face is a projection of the two existing clocks. No animation clock,
        // new dispatcher timer, or per-view copy of a running session is needed.
        private sealed class TimerArc : FrameworkElement
        {
            private readonly Pen _track;
            private readonly Pen _fill;
            private double _fraction;
            internal double Fraction { get { return _fraction; } }

            internal TimerArc(Brush accent, Brush track)
            {
                _track = new Pen(track, 7);
                _fill = new Pen(accent, 7) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                _fill.Freeze();
                _track.Freeze();
                IsHitTestVisible = false;
            }

            internal void ShowRemaining(TimeSpan left, double totalSeconds)
            {
                double next = totalSeconds > 0 ? Math.Max(0, Math.Min(1, left.TotalSeconds / totalSeconds)) : 0;
                if (next == _fraction) return;
                _fraction = next;
                InvalidateVisual();
            }

            protected override void OnRender(DrawingContext dc)
            {
                Point center = new Point(ActualWidth / 2, ActualHeight / 2);
                double radius = Math.Min(center.X, center.Y) - _fill.Thickness / 2;
                if (radius <= 0) return;
                dc.DrawEllipse(null, _track, center, radius, radius);
                if (_fraction <= 0) return;
                if (_fraction >= 1)
                {
                    dc.DrawEllipse(null, _fill, center, radius, radius);
                    return;
                }
                double angle = 2 * Math.PI * _fraction;
                Point end = new Point(center.X + radius * Math.Sin(angle), center.Y - radius * Math.Cos(angle));
                StreamGeometry arc = new StreamGeometry();
                using (StreamGeometryContext g = arc.Open())
                {
                    g.BeginFigure(new Point(center.X, center.Y - radius), false, false);
                    g.ArcTo(end, new Size(radius, radius), 0, _fraction > 0.5, SweepDirection.Clockwise, true, false);
                }
                arc.Freeze();
                dc.DrawGeometry(null, _fill, arc);
            }
        }

        private static readonly Brush TabataAccent = FluentUi.Brush("#BD9AFF");
        private static readonly FontFamily ClockFont = new FontFamily("Consolas, Courier New");

        // Only the Tabata face follows Windows here; the other timer pages keep their palette.
        private sealed class TabataStagePalette
        {
            internal readonly Brush Canvas, Current, Next, Line, Accent, AccentText, Text, Secondary;
            internal readonly Brush Button, Work, Rest, CycleRest, Prepare;

            internal TabataStagePalette(bool dark)
            {
                bool contrast = SystemParameters.HighContrast;
                Canvas = contrast ? SystemColors.WindowBrush : dark ? BackgroundBrush : Solid("#F7F9FD");
                Current = contrast ? Canvas : Solid(dark ? "#29243D" : "#F0E9FB");
                Next = contrast ? Canvas : dark ? HeaderBrush : Solid("#EDF3FA");
                Line = contrast ? SystemColors.WindowTextBrush : dark ? StrokeBrush : Solid("#A8B7CC");
                Accent = contrast ? SystemColors.HighlightBrush : dark ? TabataAccent : Solid("#6D3EA6");
                AccentText = contrast ? SystemColors.HighlightTextBrush : dark ? BackgroundBrush : Brushes.White;
                Text = contrast ? SystemColors.WindowTextBrush : dark ? WhiteBrush : Solid("#17263A");
                Secondary = contrast ? Text : dark ? MutedBrush : Solid("#475A71");
                Button = contrast ? Canvas : dark ? TileBrush : Solid("#E2EBF7");
                Work = contrast ? Accent : dark ? FluentUi.Green : Solid("#116F54");
                Rest = contrast ? Accent : dark ? FluentUi.Amber : Solid("#865000");
                CycleRest = contrast ? Accent : dark ? TabataCycleRestBrush : Accent;
                Prepare = contrast ? Accent : dark ? AccentBrush : Solid("#235997");
            }
        }

        private sealed class TabataStageCard
        {
            internal readonly Border Border;
            private readonly bool _isCurrent;
            private readonly TextBlock _caption, _type, _title, _footer;
            private readonly RowDefinition _captionSlot = new RowDefinition();
            private readonly RowDefinition _typeSlot = new RowDefinition();
            private readonly RowDefinition _titleSlot = new RowDefinition();
            private readonly RowDefinition _footerSlot = new RowDefinition();

            internal TabataStageCard(bool current, TabataStagePalette palette)
            {
                _isCurrent = current;
                string tag = current ? "TabataStageCurrent" : "TabataStageNext";
                string caption = current ? UiLanguage.T("Сейчас", "Now") : UiLanguage.T("Далее", "Next");
                Grid content = new Grid();
                content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                content.ColumnDefinitions.Add(new ColumnDefinition());
                content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                content.RowDefinitions.Add(_captionSlot);
                content.RowDefinitions.Add(_typeSlot);
                content.RowDefinitions.Add(_titleSlot);
                content.RowDefinitions.Add(_footerSlot);

                _caption = Text(caption, 14, current ? palette.Accent : palette.Secondary);
                _caption.Tag = tag + "Caption";
                _caption.FontWeight = FontWeights.SemiBold;
                content.Children.Add(_caption);
                _type = Text("", 13, palette.Secondary);
                _type.Tag = tag + "Type";
                _type.TextTrimming = TextTrimming.CharacterEllipsis;
                _type.Visibility = Visibility.Hidden;
                Grid.SetRow(_type, 1);
                content.Children.Add(_type);
                _title = Text("", 22, palette.Text);
                _title.Tag = tag + "Title";
                _title.FontWeight = FontWeights.SemiBold;
                _title.VerticalAlignment = VerticalAlignment.Top;
                _title.TextWrapping = TextWrapping.Wrap;
                _title.TextTrimming = TextTrimming.CharacterEllipsis;
                _title.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
                Grid.SetRow(_title, 2);
                Grid.SetColumnSpan(_title, 3);
                content.Children.Add(_title);
                // The current card may show a non-running summary, never a countdown.
                _footer = Text("", current ? 12 : 15, palette.Secondary);
                _footer.Tag = tag + (current ? "Summary" : "Duration");
                _footer.TextTrimming = TextTrimming.CharacterEllipsis;
                if (!current) _footer.FontFamily = ClockFont;
                _footer.Visibility = Visibility.Hidden;
                Grid.SetRow(_footer, 3);
                content.Children.Add(_footer);
                Border = new Border { Child = content, Tag = tag, CornerRadius = new CornerRadius(11),
                    Background = current ? palette.Current : palette.Next,
                    BorderBrush = current ? palette.Accent : palette.Line, BorderThickness = new Thickness(2) };
            }

            internal void SetLayout(bool editing, bool stacked, bool shortHeight)
            {
                // A single metadata row leaves height for the editor even when
                // its footer wraps in the narrowest supported window.
                bool compactCaption = stacked || editing;
                // In the editor the current summary shares the type slot:
                // Ready/Complete have a summary, but never an exercise type.
                bool shareTypeSlot = editing && _isCurrent;
                double lineHeight = editing ? 22 : stacked || shortHeight ? 24 : 26;
                int lines = editing || (stacked && shortHeight) ? 2 : stacked || shortHeight ? 3 : 4;
                _title.FontSize = editing ? 19 : 22;
                _captionSlot.Height = new GridLength(shortHeight ? 18 : 20);
                _title.LineHeight = lineHeight;
                _titleSlot.Height = new GridLength(lineHeight * lines);
                _title.MaxHeight = lineHeight * lines;
                _typeSlot.Height = new GridLength(compactCaption ? 0 : 17);
                _footerSlot.Height = new GridLength(compactCaption ? 0 : 20);
                Grid.SetColumnSpan(_caption, compactCaption ? 1 : 3);
                Grid.SetRow(_type, compactCaption ? 0 : 1);
                Grid.SetColumn(_type, compactCaption ? 1 : 0);
                Grid.SetColumnSpan(_type, compactCaption ? 1 : 3);
                _type.Margin = new Thickness(compactCaption ? 8 : 0, 0, 0, 0);
                Grid.SetRow(_footer, compactCaption ? 0 : 3);
                Grid.SetColumn(_footer, shareTypeSlot ? 1 : compactCaption ? 2 : 0);
                Grid.SetColumnSpan(_footer, shareTypeSlot ? 2 : compactCaption ? 1 : 3);
                _footer.Margin = new Thickness(shareTypeSlot ? 8 : 0, 0, 0, 0);
                double padding = editing ? 4 : shortHeight ? 3 : stacked ? 6 : 8;
                Border.Padding = new Thickness(stacked ? 12 : 13, padding, stacked ? 12 : 13, padding);
            }

            internal void SetStage(string stage, string exercise, string footer)
            {
                bool named = !String.IsNullOrEmpty(exercise);
                string title = named ? exercise : stage;
                if (_title.Text != title)
                {
                    _title.Text = title;
                    _title.ToolTip = title;
                }
                string type = named ? stage : "";
                if (_type.Text != type)
                {
                    _type.Text = type;
                    _type.Visibility = named ? Visibility.Visible : Visibility.Hidden;
                }
                if (_footer.Text != footer)
                {
                    _footer.Text = footer;
                    _footer.ToolTip = footer.Length == 0 ? null : footer;
                    _footer.Visibility = footer.Length == 0 ? Visibility.Hidden : Visibility.Visible;
                }
            }
        }

        // A single, vector-scaled surface per timer page. Viewbox normally
        // measures its child at infinity; give it a finite design width so
        // wrapping, star columns and the compact breakpoint still work.
        private sealed class TimerDisplay : Viewbox
        {
            internal const double EditorWidth = 1000;
            private readonly double _designWidth;
            private bool _editing;

            internal TimerDisplay(FrameworkElement content, string key, double designWidth)
            {
                Tag = key + "Display";
                Child = content;
                _designWidth = designWidth;
                Stretch = Stretch.Uniform;
                HorizontalAlignment = HorizontalAlignment.Center;
                VerticalAlignment = VerticalAlignment.Center;
            }

            internal void SetEditing(bool editing)
            {
                _editing = editing;
                // Keep the editor at normal size and give its scrollable form
                // the remaining height, even after maximizing the window.
                StretchDirection = editing ? StretchDirection.DownOnly : StretchDirection.Both;
                Grid.SetRowSpan(this, editing ? 1 : 2);
            }

            protected override Size MeasureOverride(Size constraint)
            {
                ((FrameworkElement)Child).Width = Math.Min(constraint.Width, _editing ? EditorWidth : _designWidth);
                return base.MeasureOverride(constraint);
            }
        }

        private sealed class IntervalTimerFace : Grid
        {
            internal readonly TimerDisplay Display;
            internal readonly TimerArc Ring;
            internal readonly TextBlock Clock = Text("", 45, WhiteBrush);
            internal readonly TextBlock Stage = Text("", 22, WhiteBrush);
            internal readonly TextBlock Count;
            internal readonly TextBlock Caption;
            internal readonly TextBlock Title = Text("", 23, WhiteBrush);
            internal readonly TextBlock Subtitle = Text("", 15, MutedBrush);
            internal readonly StackPanel Badge = new StackPanel();
            private readonly Grid _commands = new Grid();
            private readonly Viewbox _dial;
            private readonly Border _detail;
            private readonly Grid _heading = new Grid();
            private readonly Brush _accent;
            internal readonly TabataStagePalette TabataPalette;
            private readonly Grid _stageCards;
            private readonly TabataStageCard _currentCard, _nextCard;
            private readonly Border _roundBadge;
            private bool _editing, _shortWorkArea;
            private string _tabataCountText = "";
            internal bool Editing { get { return _editing; } }

            internal IntervalTimerFace(string key, Brush accent, TabataStagePalette palette = null)
            {
                _accent = accent;
                TabataPalette = palette;
                Tag = key + "Face";
                Display = new TimerDisplay(this, key, 744);
                VerticalAlignment = VerticalAlignment.Center;
                ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40, GridUnitType.Star) });
                ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60, GridUnitType.Star) });
                RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                Ring = new TimerArc(accent, palette == null ? StrokeBrush : palette.Line) { Tag = key + "Ring" };
                if (palette != null)
                {
                    Clock.Foreground = palette.Text;
                    Stage.Foreground = palette.Text;
                }
                Grid dial = new Grid { Width = 176, Height = 176 };
                dial.Children.Add(Ring);
                Clock.FontFamily = ClockFont;
                Clock.FontWeight = FontWeights.Bold;
                Clock.Tag = key + "Clock";
                dial.Children.Add(new Viewbox { Child = Clock, MaxWidth = 135, MaxHeight = 68,
                    StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center });
                _dial = new Viewbox { Child = dial, HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 15, 0) };
                Children.Add(_dial);

                StackPanel info = new StackPanel();
                SetColumn(info, 1);
                Children.Add(info);
                _heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                _heading.ColumnDefinitions.Add(new ColumnDefinition());
                _heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Image icon = TimerIcon(key, 30);
                if (icon != null)
                {
                    icon.Margin = new Thickness(0, 0, 10, 0);
                    _heading.Children.Add(icon);
                }
                Stage.Tag = key + "Stage";
                Stage.FontWeight = FontWeights.Bold;
                Stage.TextWrapping = TextWrapping.Wrap;
                SetColumn(Stage, 1);
                _heading.Children.Add(Stage);
                Count = Text("", 13, accent);
                Count.Tag = key + "Count";
                Count.FontWeight = FontWeights.SemiBold;
                Count.TextAlignment = TextAlignment.Center;
                Badge.Children.Add(Count);
                Border badge = new Border { Background = TileBrush, BorderBrush = StrokeBrush, BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(7), Padding = new Thickness(12, 4, 12, 4), Child = Badge,
                    Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                if (palette != null)
                {
                    badge.Width = 124;
                    badge.Background = palette.Button;
                    badge.BorderBrush = palette.Line;
                    _commands.Tag = "TabataStageActions";
                }
                _roundBadge = badge;
                SetColumn(badge, 2);
                _heading.Children.Add(badge);
                info.Children.Add(_heading);

                if (palette == null)
                {
                    Caption = Text("", 13, accent);
                    Caption.FontWeight = FontWeights.SemiBold;
                    Caption.Tag = key + "DetailCaption";
                    Title.Tag = key + "Detail";
                    Title.FontWeight = FontWeights.SemiBold;
                    Title.TextWrapping = TextWrapping.Wrap;
                    Title.TextTrimming = TextTrimming.CharacterEllipsis;
                    Title.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
                    Title.HorizontalAlignment = HorizontalAlignment.Left;
                    Subtitle.Tag = key + "Duration";
                    Subtitle.FontFamily = ClockFont;
                    Subtitle.Visibility = Visibility.Collapsed;
                    StackPanel details = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                    details.Children.Add(Caption);
                    details.Children.Add(Title);
                    details.Children.Add(Subtitle);
                    details.SizeChanged += delegate(object sender, SizeChangedEventArgs e) { if (e.WidthChanged) FitTitle(); };
                    _detail = new Border { BorderBrush = StrokeBrush, BorderThickness = new Thickness(1), Background = HeaderBrush,
                        CornerRadius = new CornerRadius(10), Child = details, Tag = key + "Details" };
                    info.Children.Add(_detail);
                }
                else
                {
                    _stageCards = new Grid { Tag = "TabataStageCards" };
                    _stageCards.ColumnDefinitions.Add(new ColumnDefinition());
                    _stageCards.ColumnDefinitions.Add(new ColumnDefinition());
                    _stageCards.ColumnDefinitions.Add(new ColumnDefinition());
                    _stageCards.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    _stageCards.RowDefinitions.Add(new RowDefinition());
                    _stageCards.RowDefinitions.Add(new RowDefinition());
                    _currentCard = new TabataStageCard(true, palette);
                    _nextCard = new TabataStageCard(false, palette);
                    _stageCards.Children.Add(_currentCard.Border);
                    _stageCards.Children.Add(_nextCard.Border);
                    info.Children.Add(_stageCards);
                }
                _commands.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100) });
                _commands.ColumnDefinitions.Add(new ColumnDefinition());
                _commands.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(146) });
                SetRow(_commands, 1);
                Children.Add(_commands);
                SizeChanged += delegate(object sender, SizeChangedEventArgs e) { if (e.WidthChanged) ArrangeFace(); };
                ArrangeFace();
            }

            internal void SetActions(Button reset, Button toggle, Button settings)
            {
                Button[] buttons = { reset, toggle, settings };
                for (int i = 0; i < buttons.Length; i++)
                {
                    Button button = buttons[i];
                    button.Padding = new Thickness(5, 4, 5, 4);
                    button.FontSize = 14;
                    button.FontWeight = FontWeights.SemiBold;
                    button.Margin = i == 1 ? new Thickness(9, 0, 9, 0) : new Thickness(0);
                    button.HorizontalAlignment = HorizontalAlignment.Stretch;
                    SetColumn(button, i);
                    _commands.Children.Add(button);
                }
                toggle.Background = toggle.BorderBrush = _accent;
                if (TabataPalette != null)
                {
                    toggle.Foreground = TabataPalette.AccentText;
                    foreach (Button button in new[] { reset, settings })
                    {
                        button.Background = TabataPalette.Button;
                        button.BorderBrush = TabataPalette.Line;
                        button.Foreground = TabataPalette.Text;
                    }
                }
                else
                {
                    // Preserve the existing Pomodoro button presentation.
                    toggle.MouseEnter += delegate { toggle.Foreground = WhiteBrush; };
                    toggle.MouseLeave += delegate { toggle.Foreground = BackgroundBrush; };
                }
            }

            internal void SetEditing(bool editing)
            {
                _editing = editing;
                Display.SetEditing(editing);
                ArrangeFace();
            }

            internal void SetShortWorkArea(bool shortArea)
            {
                if (_shortWorkArea == shortArea) return;
                _shortWorkArea = shortArea;
                ArrangeFace();
            }

            internal void SetTabataCount(string count)
            {
                _tabataCountText = count;
                Count.Text = _shortWorkArea && !_editing ? count.Replace("\n", " · ") : count;
            }

            internal void SetTabataStages(string current, string currentExercise, string summary,
                string next, string nextExercise, string duration)
            {
                _currentCard.SetStage(current, currentExercise, summary);
                _nextCard.SetStage(next, nextExercise, duration);
            }

            internal void SetDetails(string caption, string title, string subtitle)
            {
                Caption.Text = caption;
                Subtitle.Text = subtitle;
                Subtitle.Visibility = String.IsNullOrEmpty(subtitle) ? Visibility.Collapsed : Visibility.Visible;
                if (Title.Text == title) return;
                Title.Text = title;
                Title.ToolTip = title;
                FitTitle();
            }

            private void FitTitle()
            {
                double size = _editing ? 18 : 23;
                double available = ((FrameworkElement)Title.Parent).ActualWidth;
                double limit = Double.PositiveInfinity;
                // Measure only when the name or its available width changes. Avoid
                // a tiny orphan on the second line of a long exercise name, even
                // when a wide window could almost fit the whole name on one line.
                if (available > 0 && Title.Text.Length > 0)
                {
                    TextBlock probe = new TextBlock { Text = Title.Text, FontFamily = Title.FontFamily,
                        FontWeight = Title.FontWeight, TextWrapping = TextWrapping.Wrap,
                        LineStackingStrategy = LineStackingStrategy.BlockLineHeight };
                    for (;; size--)
                    {
                        probe.FontSize = size;
                        probe.LineHeight = Math.Ceiling(size * 1.28);
                        probe.Measure(new Size(available, Double.PositiveInfinity));
                        if (probe.DesiredSize.Height <= 2 * probe.LineHeight + 0.5 || size <= 15) break;
                    }
                    if (Title.Text.Length > 32 && Title.Text.IndexOf(' ') >= 0)
                    {
                        double low = 0, high = available;
                        for (int step = 0; step < 6; step++)
                        {
                            double width = (low + high) / 2;
                            probe.Measure(new Size(width, Double.PositiveInfinity));
                            if (probe.DesiredSize.Height <= 2 * probe.LineHeight + 0.5) high = width;
                            else low = width;
                        }
                        limit = Math.Min(available, Math.Ceiling(high) + 1);
                    }
                }
                Title.FontSize = size;
                Title.LineHeight = Math.Ceiling(size * 1.28);
                Title.MaxHeight = 2 * Title.LineHeight;
                Title.MaxWidth = limit;
            }

            private void ArrangeFace()
            {
                bool narrow = ActualWidth > 0 && ActualWidth < 680;
                ColumnDefinitions[0].Width = new GridLength(narrow ? 30 : 40, GridUnitType.Star);
                ColumnDefinitions[1].Width = new GridLength(narrow ? 70 : 60, GridUnitType.Star);
                SetRowSpan(_dial, narrow ? 1 : 2);
                SetColumn(_commands, narrow ? 0 : 1);
                SetColumnSpan(_commands, narrow ? 2 : 1);
                _dial.Width = _dial.Height = _editing ? 112 : narrow ? 127 : 176;
                _commands.Height = _editing ? 35 : 42;
                _commands.Margin = new Thickness(0, _editing ? 8 : 16, 0, 0);
                Stage.FontSize = _editing || narrow ? 17 : 22;
                Count.FontSize = narrow ? 12 : 13;
                if (TabataPalette == null)
                {
                    _heading.MinHeight = _editing ? 30 : 38;
                    _detail.Margin = new Thickness(0, _editing ? 5 : 10, 0, 0);
                    _detail.Padding = new Thickness(narrow ? 10 : 15, _editing ? 3 : 7, narrow ? 10 : 15, _editing ? 3 : 7);
                    _detail.MinHeight = _editing ? 75 : 102;
                    FitTitle();
                }
                else
                {
                    bool shortHeight = _shortWorkArea && !_editing;
                    Stage.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
                    Stage.LineHeight = shortHeight ? 19 : _editing || narrow ? 21 : 26;
                    Stage.TextWrapping = shortHeight ? TextWrapping.NoWrap : TextWrapping.Wrap;
                    Stage.TextTrimming = shortHeight ? TextTrimming.CharacterEllipsis : TextTrimming.None;
                    _heading.Height = shortHeight ? 32 : 2 * Stage.LineHeight;
                    _roundBadge.Width = shortHeight ? 190 : 124;
                    _roundBadge.Padding = shortHeight ? new Thickness(8, 2, 8, 2) : new Thickness(12, 4, 12, 4);
                    SetTabataCount(_tabataCountText);
                    if (shortHeight)
                    {
                        // Preserve the 22-DIP exercise titles and avoid clipping the commands.
                        Stage.FontSize = 16;
                        _commands.Height = 36;
                        _commands.Margin = new Thickness(0, 6, 0, 0);
                    }
                    // Leave room for the existing exercise editor and its only scroller.
                    // In training view the full-size cards still stack at narrow widths.
                    bool stackStages = narrow && !_editing;
                    _stageCards.Margin = new Thickness(0, _editing || shortHeight ? 4 : 8, 0, 0);
                    _stageCards.ColumnDefinitions[1].Width = new GridLength(stackStages ? 0 : 10);
                    _stageCards.ColumnDefinitions[2].Width = stackStages ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
                    _stageCards.RowDefinitions[1].Height = new GridLength(stackStages ? shortHeight ? 5 : 8 : 0);
                    _stageCards.RowDefinitions[2].Height = stackStages ? GridLength.Auto : new GridLength(0);
                    SetRow(_nextCard.Border, stackStages ? 2 : 0);
                    SetColumn(_nextCard.Border, stackStages ? 0 : 2);
                    _currentCard.SetLayout(_editing, stackStages, shortHeight);
                    _nextCard.SetLayout(_editing, stackStages, shortHeight);
                }
            }
        }

        private const double TabataStackedMinHeight = 430;

        private static double TabataHeightCap(double workAreaHeight)
        {
            return workAreaHeight > 0 && workAreaHeight < TabataStackedMinHeight
                ? Math.Max(1, workAreaHeight - 4) : Double.PositiveInfinity;
        }

        private static double TabataWorkAreaHeight(Window window)
        {
            // Before SourceInitialized the timer is still being centered on its owner.
            IntPtr handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero && window.Owner != null)
                handle = new WindowInteropHelper(window.Owner).Handle;
            if (handle != IntPtr.Zero)
            {
                Drawing.Rectangle screen, work;
                HwndSource source = HwndSource.FromHwnd(handle);
                if (source != null && source.CompositionTarget != null &&
                    ShelfDisplayNative.GetBounds(ShelfDisplayNative.MonitorFor(handle), out screen, out work))
                {
                    double dips = source.CompositionTarget.TransformFromDevice.Transform(new Vector(0, work.Height)).Y;
                    if (dips > 0 && !Double.IsInfinity(dips)) return dips;
                }
            }
            return SystemParameters.WorkArea.Height;
        }

        private void TrackTabataWorkArea(Window dialog)
        {
            bool queued = false;
            Action queue = delegate
            {
                if (queued || _timersWindow != dialog || _timerTabs == null ||
                    _timerTabs.SelectedItem != _tabataTab || Dispatcher.HasShutdownStarted) return;
                queued = true;
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(delegate
                {
                    queued = false;
                    if (_timersWindow == dialog && _timerTabs != null && _timerTabs.SelectedItem == _tabataTab)
                        UpdateTimerMinHeight();
                }));
            };
            dialog.SourceInitialized += delegate { queue(); };
            dialog.LocationChanged += delegate { queue(); };
            dialog.DpiChanged += delegate { queue(); };
        }

        private void ApplyTabataWorkArea(double workAreaHeight)
        {
            double cap = TabataHeightCap(workAreaHeight);
            _tabataFace.SetShortWorkArea(!Double.IsPositiveInfinity(cap));
            // Only lower the forced minimum. Don't replace a size a user chose
            // before moving to this display; the existing editor minimum is unchanged.
            bool stacked = _tabataFace.ActualWidth > 0 && _tabataFace.ActualWidth < 680;
            _timersWindow.MinHeight = _tabataFace.Editing ? 540 :
                Math.Min(stacked ? TabataStackedMinHeight : 350, cap);
        }

        private void UpdateTimerMinHeight()
        {
            if (_timersWindow == null || _timerTabs == null) return;
            if (_timerTabs.SelectedItem == _tabataTab && _tabataFace != null)
            {
                ApplyTabataWorkArea(TabataWorkAreaHeight(_timersWindow));
                return;
            }
            bool pomodoro = _timerTabs.SelectedItem == _pomodoroTab && _pomodoroFace != null;
            _timersWindow.MinHeight = !pomodoro || _pomodoroFace.Editing ? 540 : 350;
        }

        private Grid IntervalPage(IntervalTimerFace face, Border card)
        {
            Grid page = new Grid { Margin = new Thickness(10, 8, 14, 8) };
            page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            page.RowDefinitions.Add(new RowDefinition());
            Grid.SetRow(card, 1);
            card.MaxWidth = TimerDisplay.EditorWidth;
            card.Visibility = Visibility.Collapsed;
            face.SetEditing(false);
            page.Children.Add(face.Display);
            page.Children.Add(card);
            return page;
        }

        private void ShowTimerEditor(IntervalTimerFace face, Border card, bool opening)
        {
            face.SetEditing(opening);
            card.Visibility = opening ? Visibility.Visible : Visibility.Collapsed;
            UpdateTimerMinHeight();
        }

        private FrameworkElement BuildTabataPage()
        {
            return BuildTabataPageWithPalette(CloudDarkTheme());
        }

        private FrameworkElement BuildTabataPageWithPalette(bool dark)
        {
            var palette = new TabataStagePalette(dark);
            _tabataFace = new IntervalTimerFace("Tabata", palette.Accent, palette);
            _tabataFace.SizeChanged += delegate(object sender, SizeChangedEventArgs e)
            {
                if (e.WidthChanged) UpdateTimerMinHeight();
            };
            _tabataStage = _tabataFace.Stage;
            _tabataClock = _tabataFace.Clock;
            _tabataProgress = new ProgressBar { Height = 3, Margin = new Thickness(0, 3, 0, 0), Background = palette.Line };
            System.Windows.Automation.AutomationProperties.SetName(_tabataProgress, UiLanguage.T("Завершённые раунды", "Completed rounds"));
            _tabataFace.Badge.Children.Add(_tabataProgress);
            _tabataToggle = ActionButton(UiLanguage.T("Старт", "Start"), true);
            _tabataToggle.Tag = "TabataToggle";

            Border card = new Border { Background = TileBrush, BorderBrush = StrokeBrush, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 4, 0, 0) };
            DockPanel body = new DockPanel();
            card.Child = body;
            card.Tag = "TabataSettings";
            Grid page = IntervalPage(_tabataFace, card);
            StackPanel footer = new StackPanel();
            DockPanel.SetDock(footer, Dock.Bottom);
            body.Children.Add(footer);
            StackPanel settings = new StackPanel();
            ScrollViewer editor = new ScrollViewer { Content = settings, Tag = "TabataExercisesEditor",
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            // The one scroll viewer contains only the draft; the commands stay in reach.
            WrapPanel firstRow = new WrapPanel { Margin = new Thickness(0, 4, 0, 4) };
            WrapPanel secondRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
            settings.Children.Add(firstRow);
            settings.Children.Add(secondRow);
            TextBox work = TimerNumberBox(firstRow, UiLanguage.T("Работа", "Work"), 20, 1, TabataIntervals.MaxSeconds, "TabataWork");
            TextBox rest = TimerNumberBox(firstRow, UiLanguage.T("Отдых", "Rest"), 10, 1, TabataIntervals.MaxSeconds, "TabataRest");
            TextBox prepare = TimerNumberBox(firstRow, UiLanguage.T("Подготовка", "Get ready"), 10, 0, TabataIntervals.MaxSeconds, "TabataPrepare");
            TextBox rounds = TimerNumberBox(secondRow, UiLanguage.T("Раунды", "Rounds"), 8, 1, TabataIntervals.MaxRounds, "TabataRounds");
            TextBox cycles = TimerNumberBox(secondRow, UiLanguage.T("Циклы", "Cycles"), 1, 1, TabataIntervals.MaxCycles, "TabataCycles");
            TextBox cycleRest = TimerNumberBox(secondRow, UiLanguage.T("Между циклами", "Between cycles"), 60, 1, TabataIntervals.MaxSeconds, "TabataCycleRest");
            TextBlock message = Text("", 12, FluentUi.Amber);
            message.TextWrapping = TextWrapping.Wrap;
            // The editor is a draft. Typing a smaller count (including an
            // intermediate digit) never destroys hidden names or changes a preset.
            string[] names = new string[TabataIntervals.MaxRounds];
            StackPanel exerciseRows = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 4) };
            settings.Children.Add(exerciseRows);
            List<TextBox> fields = new List<TextBox>();
            Button repeat = TimerPresetButton(UiLanguage.T("Повторить последовательность", "Repeat sequence"), "TabataRepeatSequence", delegate
            {
                // PocketHub repeatExerciseSequence: snapshot visible nonblank names
                // first. Only gaps advance the sequence, never a manually named row.
                List<string> sequence = new List<string>();
                foreach (TextBox field in fields)
                    if (!String.IsNullOrWhiteSpace(field.Text)) sequence.Add(field.Text);
                if (sequence.Count == 0) return;
                int next = 0;
                foreach (TextBox field in fields)
                    if (String.IsNullOrWhiteSpace(field.Text)) field.Text = sequence[next++ % sequence.Count];
            });
            repeat.ToolTip = UiLanguage.T("Заполнить пустые раунды по порядку введённых упражнений. Введённые названия останутся на месте.",
                "Fill empty rounds by repeating the entered exercises in order. Existing names stay in place.");
            ToolTipService.SetShowOnDisabled(repeat, true);
            DockPanel editorHeading = new DockPanel();
            DockPanel.SetDock(editorHeading, Dock.Top);
            DockPanel.SetDock(repeat, Dock.Right);
            repeat.Margin = new Thickness(4, 0, 0, 2);
            editorHeading.Children.Add(repeat);
            editorHeading.Children.Add(Text(UiLanguage.T("Интервалы в секундах", "Intervals in seconds"), 13, WhiteBrush));
            body.Children.Add(editorHeading);
            body.Children.Add(editor);
            Button exercises = null;
            Action updateCaption = delegate
            {
                int count;
                if (!TryTimerPart(rounds.Text, 1, TabataIntervals.MaxRounds, out count)) count = 0;
                int named = 0;
                for (int i = 0; i < count; i++) if (!String.IsNullOrWhiteSpace(names[i])) named++;
                exercises.Content = UiLanguage.T("Упражнения", "Exercises") + (named == 0 ? "" : " (" + named + ")");
                repeat.Visibility = exerciseRows.Visibility;
                repeat.IsEnabled = named > 0 && named < count;
            };
            Action renderExercises = delegate
            {
                updateCaption();
                fields.Clear();
                exerciseRows.Children.Clear();
                int count;
                if (exerciseRows.Visibility != Visibility.Visible || !TryTimerPart(rounds.Text, 1, TabataIntervals.MaxRounds, out count)) return;
                for (int i = 0; i < count; i++)
                {
                    int index = i;
                    string label = UiLanguage.T("Раунд ", "Round ") + (i + 1);
                    // Keep the full font and native input metrics. The default 7 DIP
                    // top/bottom padding per field costs 112 DIP over eight rows.
                    DockPanel row = new DockPanel { Margin = new Thickness(0, 0, 8, 2) };
                    TextBlock number = Text(label, 12, MutedBrush);
                    number.Width = 76;
                    row.Children.Add(number);
                    TextBox input = new TextBox { Text = names[i] ?? "", MaxLength = TabataIntervals.MaxRoundNameLength,
                        Tag = "TabataRoundName" + (i + 1), Padding = new Thickness(8, 2, 8, 2),
                        VerticalContentAlignment = VerticalAlignment.Center };
                    System.Windows.Automation.AutomationProperties.SetName(input, label);
                    input.TextChanged += delegate { names[index] = input.Text; updateCaption(); };
                    fields.Add(input);
                    row.Children.Add(input);
                    exerciseRows.Children.Add(row);
                }
            };
            exercises = TimerPresetButton("", "TabataExercises", delegate
            {
                bool opening = exerciseRows.Visibility != Visibility.Visible;
                exerciseRows.Visibility = opening ? Visibility.Visible : Visibility.Collapsed;
                ShowTimerEditor(_tabataFace, card, opening);
                renderExercises();
                if (opening)
                {
                    editor.UpdateLayout();
                    editor.ScrollToVerticalOffset(Math.Min(editor.ScrollableHeight, exerciseRows.TranslatePoint(new Point(), settings).Y));
                }
                else editor.ScrollToTop();
            });
            exercises.ToolTip = UiLanguage.T("Названия повторяются в каждом цикле. Сохраните интервалы или обновите пресет.",
                "Names repeat each cycle. Save intervals or update the preset to keep them.");
            rounds.TextChanged += delegate { renderExercises(); };

            Func<TabataIntervals> read = delegate
            {
                int w, r, rn, c, p, cr;
                if (TryTimerPart(work.Text, 1, TabataIntervals.MaxSeconds, out w) &&
                    TryTimerPart(rest.Text, 1, TabataIntervals.MaxSeconds, out r) &&
                    TryTimerPart(rounds.Text, 1, TabataIntervals.MaxRounds, out rn) &&
                    TryTimerPart(cycles.Text, 1, TabataIntervals.MaxCycles, out c) &&
                    TryTimerPart(prepare.Text, 0, TabataIntervals.MaxSeconds, out p) &&
                    TryTimerPart(cycleRest.Text, 1, TabataIntervals.MaxSeconds, out cr))
                {
                    for (int i = 0; i < rn; i++)
                    {
                        if (TabataIntervals.ValidName(names[i] ?? "")) continue;
                        message.Text = UiLanguage.T("Проверьте название упражнения в раунде ", "Check the exercise name in round ") + (i + 1);
                        return null;
                    }
                    for (int i = rn; i < names.Length; i++)
                    {
                        if (String.IsNullOrWhiteSpace(names[i])) continue;
                        if (!ConfirmTabataReduction()) return null;
                        break;
                    }
                    var result = new TabataIntervals(w, r, rn, c, p, cr, names);
                    if (_config.TabataSettings != null) result.ExtensionData = _config.TabataSettings.ExtensionData;
                    return result;
                }
                message.Text = UiLanguage.T("Интервалы: 1–3599 с; подготовка: 0–3599 с; раунды: 1–64; циклы: 1–32.",
                    "Intervals: 1–3599 s; preparation: 0–3599 s; rounds: 1–64; cycles: 1–32.");
                return null;
            };
            Action<TabataIntervals> fill = delegate(TabataIntervals intervals)
            {
                work.Text = intervals.Work.ToString();
                rest.Text = intervals.Rest.ToString();
                rounds.Text = intervals.Rounds.ToString();
                cycles.Text = intervals.Cycles.ToString();
                prepare.Text = intervals.Prepare.ToString();
                cycleRest.Text = intervals.CycleRest.ToString();
                for (int i = 0; i < names.Length; i++) names[i] = intervals.RoundName(i + 1);
                renderExercises();
                message.Text = "";
            };
            Button reset = ActionButton(UiLanguage.T("Сброс", "Reset"), false);
            reset.Tag = "TabataReset";
            reset.Click += delegate { ResetTabata(); fill(_tabataEngine.Intervals); };
            _tabataFace.SetActions(reset, _tabataToggle, exercises);
            _tabataToggle.Click += delegate
            {
                TabataIntervals draft = _tabataEngine.Active ? _tabataEngine.Intervals : read();
                if (draft == null)
                {
                    if (message.Text.Length > 0 && !_tabataFace.Editing)
                    {
                        exercises.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        editor.ScrollToTop();
                    }
                    return;
                }
                message.Text = "";
                if (!_tabataEngine.Active)
                {
                    Array.Clear(names, draft.Rounds, names.Length - draft.Rounds);
                    updateCaption();
                }
                ToggleTabata(draft);
            };

            WrapPanel presetsRow = new WrapPanel { Margin = new Thickness(0, 3, 0, 4) };
            ComboBox presets = new ComboBox { MinWidth = 146, MaxWidth = 220, Tag = "TabataPresets", Margin = new Thickness(0, 0, 8, 0) };
            System.Windows.Automation.AutomationProperties.SetName(presets, UiLanguage.T("Пресеты", "Presets"));
            TextBox name = new TextBox { Width = 150, MaxLength = TabataPreset.MaxNameLength, Tag = "TabataPresetName" };
            name.ToolTip = UiLanguage.T("Имя нового или выбранного пресета", "New or selected preset name");
            System.Windows.Automation.AutomationProperties.SetName(name, (string)name.ToolTip);
            presetsRow.Children.Add(presets);
            presetsRow.Children.Add(name);
            footer.Children.Add(presetsRow);
            WrapPanel actions = new WrapPanel();
            footer.Children.Add(actions);
            footer.Children.Add(message);
            TextBlock hint = Text(UiLanguage.T("Изменения применяются при следующем запуске; звуки используют профиль обычного таймера.",
                "Changes apply on the next start; sounds use the Countdown profile."), 11, MutedBrush);
            hint.TextWrapping = TextWrapping.Wrap;
            footer.Children.Add(hint);

            Action refresh = null;
            Action<AppConfig> save = delegate(AppConfig pending)
            {
                if (!SaveConfigChanges(pending)) { refresh(); return; }
                if (_tabataEngine.Stage == TabataStage.Ready) ResetTabata();
                refresh();
            };
            actions.Children.Add(TimerPresetButton(UiLanguage.T("Сохранить интервалы", "Save intervals"), "TabataSave", delegate
            {
                TabataIntervals intervals = read();
                if (intervals == null) return;
                AppConfig pending = _config.Copy();
                pending.TabataSettings = intervals;
                pending.SelectedTabataPreset = null;
                save(pending);
            }));
            Action<bool> savePreset = delegate(bool edit)
            {
                TabataIntervals intervals = read();
                if (intervals == null) return;
                AppConfig pending = _config.Copy();
                if (pending.TabataPresets == null) pending.TabataPresets = new List<TabataPreset>();
                int current = edit ? pending.TabataPresets.FindIndex(item => item.Name == pending.SelectedTabataPreset) : -1;
                if (edit && current < 0) return;
                string title = name.Text.Trim();
                int duplicate = pending.TabataPresets.FindIndex(item => String.Equals(item.Name, title, StringComparison.OrdinalIgnoreCase));
                if (!TabataPreset.IsUserName(title) || (duplicate >= 0 && duplicate != current))
                {
                    message.Text = UiLanguage.T("Введите уникальное имя пользовательского пресета.", "Enter a unique name for the user preset.");
                    return;
                }
                TabataPreset preset = new TabataPreset(title, intervals);
                if (edit)
                {
                    preset.ExtensionData = pending.TabataPresets[current].ExtensionData;
                    pending.TabataPresets[current] = preset;
                }
                else pending.TabataPresets.Add(preset);
                pending.SelectedTabataPreset = title;
                pending.TabataSettings = intervals;
                save(pending);
            };
            actions.Children.Add(TimerPresetButton(UiLanguage.T("Создать пресет", "Create preset"), "TabataCreatePreset", delegate { savePreset(false); }));
            Button editPreset = TimerPresetButton(UiLanguage.T("Обновить", "Update"), "TabataEditPreset", delegate { savePreset(true); });
            actions.Children.Add(editPreset);
            Button deletePreset = TimerPresetButton(UiLanguage.T("Удалить", "Delete"), "TabataDeletePreset", delegate
            {
                AppConfig pending = _config.Copy();
                if (pending.TabataPresets == null || pending.TabataPresets.RemoveAll(item => item.Name == pending.SelectedTabataPreset) == 0) return;
                pending.SelectedTabataPreset = null;
                save(pending);
            });
            actions.Children.Add(deletePreset);

            bool refreshing = false;
            refresh = delegate
            {
                refreshing = true;
                presets.Items.Clear();
                presets.Items.Add(new ComboBoxItem { Content = UiLanguage.T("Свои интервалы", "Custom intervals") });
                presets.Items.Add(new ComboBoxItem { Content = UiLanguage.T("Табата", "Tabata"), Tag = TabataPreset.StandardKey });
                if (_config.TabataPresets != null)
                    foreach (TabataPreset preset in _config.TabataPresets)
                        presets.Items.Add(new ComboBoxItem { Content = preset.Name, Tag = preset.Name });
                string selected = _config.SelectedTabataPreset;
                if (selected == null && _config.TabataSettings == null) selected = TabataPreset.StandardKey;
                foreach (ComboBoxItem item in presets.Items)
                    if (Object.Equals(item.Tag, selected)) { presets.SelectedItem = item; break; }
                bool editable = selected != null && selected != TabataPreset.StandardKey;
                editPreset.IsEnabled = deletePreset.IsEnabled = editable;
                name.Text = editable ? selected : "";
                fill(_config.TabataSettings ?? TabataIntervals.Standard);
                refreshing = false;
            };
            presets.SelectionChanged += delegate
            {
                if (refreshing || presets.SelectedItem == null) return;
                string selected = (string)((ComboBoxItem)presets.SelectedItem).Tag;
                AppConfig pending = _config.Copy();
                pending.SelectedTabataPreset = selected;
                if (selected == TabataPreset.StandardKey) pending.TabataSettings = TabataIntervals.Standard;
                else if (selected != null) pending.TabataSettings = pending.TabataPresets.Find(item => item.Name == selected).Intervals;
                else if (pending.TabataSettings == null) pending.TabataSettings = TabataIntervals.Standard;
                save(pending);
            };
            refresh();
            return new Border { Tag = "TabataPage", Child = page, Background = palette.Canvas };
        }

        private static Style TimerTabStyle()
        {
            Style style = new Style(typeof(TabItem));
            style.Setters.Add(new Setter(Control.ForegroundProperty, MutedBrush));
            style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
            style.Setters.Add(new Setter(Control.BorderBrushProperty, Brushes.Transparent));
            style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(12, 8, 12, 7)));
            style.Setters.Add(new Setter(Control.FocusVisualStyleProperty,
                FluentUi.FocusVisualStyleFor(AccentBrush, 6)));
            style.Setters.Add(new Setter(ToolTipService.ShowsToolTipOnKeyboardFocusProperty, true));
            ControlTemplate template = new ControlTemplate(typeof(TabItem));
            FrameworkElementFactory border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(Border.BorderThicknessProperty, new Thickness(0, 0, 0, 2));
            border.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") {
                RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") {
                RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            border.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") {
                RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            FrameworkElementFactory header = new FrameworkElementFactory(typeof(ContentPresenter));
            header.SetValue(ContentPresenter.ContentSourceProperty, "Header");
            border.AppendChild(header);
            template.VisualTree = border;
            style.Setters.Add(new Setter(Control.TemplateProperty, template));
            Trigger selected = new Trigger { Property = TabItem.IsSelectedProperty, Value = true };
            selected.Setters.Add(new Setter(Control.ForegroundProperty, WhiteBrush));
            selected.Setters.Add(new Setter(Control.BorderBrushProperty, AccentBrush));
            selected.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.SemiBold));
            style.Triggers.Add(selected);
            MultiTrigger tabata = new MultiTrigger();
            tabata.Conditions.Add(new Condition(TabItem.IsSelectedProperty, true));
            tabata.Conditions.Add(new Condition(FrameworkElement.TagProperty, "tabata"));
            tabata.Setters.Add(new Setter(Control.BorderBrushProperty, TabataAccent));
            style.Triggers.Add(tabata);
            return style;
        }

        // Use the PocketHub artwork and the approved stopwatch unchanged in both
        // build paths. Each owner gets its own element, not a shared visual.
        private static readonly Dictionary<string, BitmapSource> TimerImages = new Dictionary<string, BitmapSource>();

        private static BitmapSource TimerImage(string key)
        {
            BitmapSource source;
            if (TimerImages.TryGetValue(key, out source)) return source;
            using (Stream stream = typeof(MainWindow).Assembly.GetManifestResourceStream("AppShelf." + key + ".png"))
            {
                if (stream == null) return null;
                source = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                source.Freeze();
                TimerImages.Add(key, source);
                return source;
            }
        }

        private static Image TimerIcon(string key, double size)
        {
            BitmapSource source = TimerImage(key);
            if (source == null) return null;
            Image icon = new Image { Source = source, Width = size, Height = size,
                VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false, Focusable = false,
                SnapsToDevicePixels = true, UseLayoutRounding = true, Tag = key + "Icon" };
            RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
            return icon;
        }

        private static DataTemplate TimerHeader(string key)
        {
            BitmapSource source = TimerImage(key);
            if (source == null) return null;
            FrameworkElementFactory row = new FrameworkElementFactory(typeof(StackPanel));
            row.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
            FrameworkElementFactory icon = new FrameworkElementFactory(typeof(Image));
            icon.SetValue(Image.SourceProperty, source);
            icon.SetValue(FrameworkElement.WidthProperty, 19.0);
            icon.SetValue(FrameworkElement.HeightProperty, 19.0);
            icon.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 7, 0));
            icon.SetValue(RenderOptions.BitmapScalingModeProperty, BitmapScalingMode.HighQuality);
            row.AppendChild(icon);
            FrameworkElementFactory caption = new FrameworkElementFactory(typeof(TextBlock));
            caption.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding());
            caption.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            row.AppendChild(caption);
            return new DataTemplate { VisualTree = row };
        }

        private FrameworkElement BuildCountdownPage()
        {
            StackPanel panel = new StackPanel();
            DockPanel summary = new DockPanel();
            Image icon = TimerIcon("Countdown", 36);
            if (icon != null)
            {
                icon.Margin = new Thickness(0, 0, 10, 0);
                DockPanel.SetDock(icon, Dock.Left);
                summary.Children.Add(icon);
            }
            StackPanel labels = new StackPanel();
            TextBlock heading = Text(UiLanguage.T("ТАЙМЕР ОБРАТНОГО ОТСЧЁТА", "COUNTDOWN TIMER"), 11, AccentBrush);
            heading.FontWeight = FontWeights.SemiBold;
            heading.Margin = new Thickness(0, 0, 0, 8);
            labels.Children.Add(heading);
            _countdownStage = Text("", 14, MutedBrush);
            labels.Children.Add(_countdownStage);
            summary.Children.Add(labels);
            panel.Children.Add(summary);
            _countdownClock = Text("", 55, WhiteBrush);
            _countdownClock.FontWeight = FontWeights.Bold;
            _countdownClock.Margin = new Thickness(0, 8, 0, 15);
            panel.Children.Add(_countdownClock);
            WrapPanel buttons = new WrapPanel();
            _countdownToggle = ActionButton(UiLanguage.T("Старт", "Start"), true);
            _countdownToggle.Click += delegate { ToggleCountdown(); };
            buttons.Children.Add(_countdownToggle);
            Button reset = ActionButton(UiLanguage.T("Сброс", "Reset"), false);
            reset.Click += delegate { ResetCountdown(); };
            buttons.Children.Add(reset);
            panel.Children.Add(buttons);
            TextBlock hint = Text(UiLanguage.T("Длительность (ЧЧ:ММ:СС)", "Duration (HH:MM:SS)"), 12, MutedBrush);
            hint.Margin = new Thickness(0, 7, 0, 5);
            panel.Children.Add(hint);
            _countdownDurationPicker = CreateCountdownDurationPicker(_countdownEngine.DurationSeconds);
            panel.Children.Add(_countdownDurationPicker);
            _countdownPresets = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            foreach (int seconds in new int[] { 10, 60, 300, 600, 900, 1800 })
            {
                int selected = seconds;
                Button preset = TimerPresetButton(seconds < 60 ? seconds + UiLanguage.T(" сек", " sec") :
                    (seconds / 60) + UiLanguage.T(" мин", " min"), "CountdownPreset" + seconds,
                    delegate { SetCountdownDraft(selected); });
                _countdownPresets.Children.Add(preset);
            }
            panel.Children.Add(_countdownPresets);
            TextBlock soundHint = Text(UiLanguage.T("Звук настраивается в общих настройках AppShelf.", "Sound is configured in AppShelf settings."), 11, MutedBrush);
            soundHint.Margin = new Thickness(0, 12, 0, 0);
            panel.Children.Add(soundHint);
            return new TimerDisplay(panel, "Countdown", 500) { Margin = new Thickness(10, 16, 10, 10) };
        }

        private string PomodoroPhaseName()
        {
            if (_pomodoroPhase == 0) return UiLanguage.T("Работа", "Work");
            return _pomodoroPhase == 1 ? UiLanguage.T("Короткий перерыв", "Short break") : UiLanguage.T("Длинный перерыв", "Long break");
        }

        private TimeSpan PomodoroPhaseDuration()
        {
            int minutes = _pomodoroPhase == 0 ? _config.PomodoroWorkMinutes :
                (_pomodoroPhase == 1 ? _config.PomodoroShortMinutes : _config.PomodoroLongMinutes);
            return TimeSpan.FromMinutes(minutes);
        }

        private TimeSpan PomodoroRemainingNow()
        {
            if (!_pomodoroRunning) return _pomodoroRemaining;
            TimeSpan value = _pomodoroDeadlineUtc - DateTime.UtcNow;
            return value > TimeSpan.Zero ? value : TimeSpan.Zero;
        }

        private void TickPomodoro()
        {
            if (_pomodoroRunning && DateTime.UtcNow >= _pomodoroDeadlineUtc)
            {
                bool workFinished = _pomodoroPhase == 0;
                _pomodoroRunning = false;
                _pomodoroPaused = false;
                if (workFinished)
                {
                    _pomodoroBreakInterval = _completedPomodoros % 4 + 1;
                    _completedPomodoros++;
                    _pomodoroPhase = _completedPomodoros % 4 == 0 ? 2 : 1;
                }
                else _pomodoroPhase = 0;
                _pomodoroRemaining = PomodoroPhaseDuration();
                string message = workFinished ? UiLanguage.T("Работа закончена. Пора сделать перерыв.", "Work is complete. Time for a break.") :
                    UiLanguage.T("Перерыв закончился. Можно начинать работу.", "Break is over. Time to start working.");
                PlayNotificationSound(NotificationKind.Pomodoro);
                try { DeliverNotification(new NotificationRequest(NotificationKind.Pomodoro, 6000,
                    UiLanguage.T("AppShelf · Помодоро", "AppShelf · Pomodoro"), message), false); }
                catch (Exception ex) { ConfigStore.Log(ex); }
                ShowStatusMessage(message + UiLanguage.T(" Следующий этап запускается вручную.", " Start the next phase manually."));
            }
            UpdatePomodoroUi();
        }

        private void UpdatePomodoroUi()
        {
            TimeSpan left = PomodoroRemainingNow();
            int seconds = Math.Max(0, (int)Math.Ceiling(left.TotalSeconds));
            string clock = (seconds / 60).ToString("00") + ":" + (seconds % 60).ToString("00");
            if (_pomodoro != null)
                _pomodoro.Text = UiLanguage.T("Помодоро: ", "Pomodoro: ") + PomodoroPhaseName() + " " + clock +
                    (_pomodoroRunning ? " ▶" : _pomodoroPaused ? " ⏸" : "");
            if (_pomodoroFace != null)
            {
                _pomodoroClock.Text = clock;
                _pomodoroFace.Ring.ShowRemaining(left,
                    (_pomodoroRunning || _pomodoroPaused ? _pomodoroPhaseTotal : PomodoroPhaseDuration()).TotalSeconds);
                _pomodoroStage.Text = PomodoroPhaseName() + (_pomodoroPaused ? UiLanguage.T(" · на паузе", " · paused") : "");
                int interval = _pomodoroPhase == 0 ? _completedPomodoros % 4 + 1 : _pomodoroBreakInterval;
                _pomodoroFace.Count.Text = UiLanguage.T("Интервал ", "Interval ") + interval + UiLanguage.T(" из 4", " of 4");
                _pomodoroFace.Count.ToolTip = UiLanguage.T("Завершено: ", "Completed: ") + _completedPomodoros;
                bool longBreak = _completedPomodoros % 4 == 3;
                string next = _pomodoroPhase != 0 ? UiLanguage.T("Работа", "Work") :
                    longBreak ? UiLanguage.T("Длинный перерыв", "Long break") : UiLanguage.T("Короткий перерыв", "Short break");
                int minutes = _pomodoroPhase != 0 ? _config.PomodoroWorkMinutes :
                    longBreak ? _config.PomodoroLongMinutes : _config.PomodoroShortMinutes;
                _pomodoroFace.SetDetails(UiLanguage.T("Следующий этап", "Next phase"), next,
                    minutes.ToString("00", CultureInfo.InvariantCulture) + ":00");
                _pomodoroToggle.Content = _pomodoroRunning ? UiLanguage.T("Пауза", "Pause") :
                    _pomodoroPaused ? UiLanguage.T("Продолжить", "Resume") : UiLanguage.T("Старт", "Start");
            }
            if (_pluginWidgets != null) _pluginWidgets.RefreshCoreWidget(CoreWidgetSource.Pomodoro);
            UpdateTimersIndicator();
        }

        private void TogglePomodoro()
        {
            if (!_config.ShowPomodoro) return;
            if (_pomodoroRunning)
            {
                if (DateTime.UtcNow >= _pomodoroDeadlineUtc)
                {
                    TickPomodoro();
                    return;
                }
                _pomodoroRemaining = PomodoroRemainingNow();
                _pomodoroRunning = false;
                _pomodoroPaused = true;
            }
            else
            {
                if (_pomodoroRemaining <= TimeSpan.Zero) _pomodoroRemaining = PomodoroPhaseDuration();
                if (!_pomodoroPaused) _pomodoroPhaseTotal = _pomodoroRemaining;
                _pomodoroDeadlineUtc = DateTime.UtcNow + _pomodoroRemaining;
                _pomodoroRunning = true;
                _pomodoroPaused = false;
            }
            UpdatePomodoroUi();
        }

        private void ResetPomodoro(bool skip)
        {
            _pomodoroRunning = false;
            _pomodoroPaused = false;
            // Skipping work does not count as a completed work phase.
            if (skip && _pomodoroPhase == 0) _pomodoroBreakInterval = _completedPomodoros % 4 + 1;
            if (skip) _pomodoroPhase = _pomodoroPhase == 0 ? 1 : 0;
            _pomodoroRemaining = PomodoroPhaseDuration();
            UpdatePomodoroUi();
        }

        private void RestartPomodoroCycle()
        {
            _pomodoroPhase = 0;
            _completedPomodoros = 0;
            ResetPomodoro(false);
        }

        private void ApplyPomodoroIntervalsToIdlePhase()
        {
            if (!_pomodoroRunning && !_pomodoroPaused)
                _pomodoroRemaining = PomodoroPhaseDuration();
            UpdatePomodoroUi();
        }

        private void ShowPomodoroWindow()
        {
            if (_config.ShowPomodoro) ShowTimersWindow("pomodoro");
        }

        private FrameworkElement BuildPomodoroPage(Window dialog)
        {
            _pomodoroFace = new IntervalTimerFace("Pomodoro", AccentBrush);
            _pomodoroClock = _pomodoroFace.Clock;
            _pomodoroStage = _pomodoroFace.Stage;
            _pomodoroToggle = ActionButton(UiLanguage.T("Старт", "Start"), true);
            _pomodoroToggle.Tag = "PomodoroToggle";
            _pomodoroToggle.Click += delegate { TogglePomodoro(); };
            Button reset = ActionButton(UiLanguage.T("Сброс", "Reset"), false);
            reset.Tag = "PomodoroReset";
            reset.ToolTip = UiLanguage.T("Остановить и вернуть текущий этап к полной длительности.", "Stop and restore the full duration of the current phase.");
            reset.Click += delegate { ResetPomodoro(false); };
            Button settings = ActionButton(UiLanguage.T("Настройки", "Settings"), false);
            settings.Tag = "PomodoroSettings";
            _pomodoroFace.SetActions(reset, _pomodoroToggle, settings);
            Button skip = ActionButton(UiLanguage.T("Следующий этап", "Next phase"), false);
            skip.ToolTip = UiLanguage.T("Пропустить этап без зачёта работы. Следующий этап запускается вручную.", "Skip without counting work. Start the next phase manually.");
            skip.Click += delegate { ResetPomodoro(true); };
            Button restart = ActionButton(UiLanguage.T("Начать заново", "Restart cycle"), false);
            restart.ToolTip = UiLanguage.T("Остановить отсчёт, вернуться к работе и обнулить число завершённых этапов.", "Stop, return to work and clear completed phases.");
            restart.Click += delegate { RestartPomodoroCycle(); };
            // The intervals card visually separates phase control from interval settings.
            Border intervalsCard = new Border
            {
                Background = TileBrush, BorderBrush = StrokeBrush, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 10, 12, 11),
                Margin = new Thickness(0, 16, 0, 0)
            };
            intervalsCard.Tag = "PomodoroIntervalsCard";
            intervalsCard.VerticalAlignment = VerticalAlignment.Top;
            settings.Click += delegate { ShowTimerEditor(_pomodoroFace, intervalsCard, !_pomodoroFace.Editing); };
            StackPanel intervals = new StackPanel();
            intervalsCard.Child = intervals;
            TextBlock intervalsCaption = Text(UiLanguage.T("ИНТЕРВАЛЫ, МИНУТЫ", "INTERVALS, MINUTES"), 11, AccentBrush);
            intervalsCaption.FontWeight = FontWeights.SemiBold;
            intervalsCaption.Margin = new Thickness(1, 0, 1, 4);
            intervals.Children.Add(intervalsCaption);
            TextBlock intervalHint = Text(UiLanguage.T("Сохранение применяется к незапущенному этапу; идущий отсчёт не прерывается.", "Saving applies to a phase that has not started; a running countdown is not interrupted."), 11, MutedBrush);
            intervalHint.TextWrapping = TextWrapping.Wrap;
            intervalHint.Margin = new Thickness(1, 0, 1, 9);
            intervals.Children.Add(intervalHint);
            WrapPanel settingRow = new WrapPanel();
            intervals.Children.Add(settingRow);
            TextBox work = PomodoroNumberBox(settingRow, UiLanguage.T("Работа", "Work"), _config.PomodoroWorkMinutes, 240, "PomodoroWork");
            TextBox shortBreak = PomodoroNumberBox(settingRow, UiLanguage.T("Короткий", "Short"), _config.PomodoroShortMinutes, 120, "PomodoroShort");
            TextBox longBreak = PomodoroNumberBox(settingRow, UiLanguage.T("Длинный", "Long"), _config.PomodoroLongMinutes, 120, "PomodoroLong");
            WrapPanel presets = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            foreach (int[] preset in new[] { new[] { 25, 5, 15 }, new[] { 50, 10, 30 }, new[] { 15, 3, 10 } })
            {
                int[] selected = preset;
                string label = String.Join(" / ", Array.ConvertAll(selected, x => x.ToString(CultureInfo.InvariantCulture)));
                presets.Children.Add(TimerPresetButton(label, "PomodoroPreset" + selected[0], delegate
                {
                    work.Text = selected[0].ToString(CultureInfo.InvariantCulture);
                    shortBreak.Text = selected[1].ToString(CultureInfo.InvariantCulture);
                    longBreak.Text = selected[2].ToString(CultureInfo.InvariantCulture);
                }));
            }
            intervals.Children.Add(presets);
            Button apply = ActionButton(UiLanguage.T("Сохранить интервалы", "Save intervals"), false);
            apply.Tag = "PomodoroSaveIntervals";
            apply.IsEnabled = _canSave;
            apply.Margin = new Thickness(0, 0, 9, 6);
            apply.Click += delegate
            {
                int w, sb, lb;
                if (!Int32.TryParse(work.Text, out w) || w < 1 || w > 240 ||
                    !Int32.TryParse(shortBreak.Text, out sb) || sb < 1 || sb > 120 ||
                    !Int32.TryParse(longBreak.Text, out lb) || lb < 1 || lb > 120)
                {
                    MessageBox.Show(dialog, UiLanguage.T("Работа: 1–240 минут, перерывы: 1–120 минут.", "Work: 1–240 minutes; breaks: 1–120 minutes."),
                        UiLanguage.T("Помодоро", "Pomodoro"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                AppConfig pending = _config.Copy();
                pending.PomodoroWorkMinutes = w;
                pending.PomodoroShortMinutes = sb;
                pending.PomodoroLongMinutes = lb;
                if (!SaveConfigChanges(pending)) return;
                ApplyPomodoroIntervalsToIdlePhase();
                ShowStatusMessage(UiLanguage.T("Интервалы Помодоро сохранены.", "Pomodoro intervals saved."));
            };
            WrapPanel actions = new WrapPanel { Margin = new Thickness(0, 7, 0, 0) };
            actions.Children.Add(apply);
            actions.Children.Add(skip);
            actions.Children.Add(restart);
            intervals.Children.Add(actions);
            return IntervalPage(_pomodoroFace, intervalsCard);
        }

        private static bool TryTimerPart(string text, int minimum, int maximum, out int value)
        {
            return Int32.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) &&
                value >= minimum && value <= maximum;
        }

        private static void StepTimerPart(TextBox input, int minimum, int maximum, int delta, bool pad)
        {
            int number;
            if (!input.IsEnabled || !TryTimerPart(input.Text, minimum, maximum, out number)) return;
            input.Focus();
            input.Text = Math.Max(minimum, Math.Min(maximum, number + delta)).ToString(pad ? "D2" : "D", CultureInfo.InvariantCulture);
            input.SelectAll();
        }

        // Vector chevrons avoid font-dependent triangle glyphs and stay crisp at any DPI.
        private static FrameworkElement StepChevron(bool up)
        {
            return new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(up ? "M 2.5,10.5 L 8,5 L 13.5,10.5" : "M 2.5,5 L 8,10.5 L 13.5,5"),
                Width = 13, Height = 13, Stretch = Stretch.Uniform,
                Stroke = MutedBrush, StrokeThickness = 1.7,
                StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
            };
        }

        // Compact stepper chrome mirroring the shared button palette: a 6 DIP radius
        // fits the small plate; hover/press use translucent overlays, disable fades.
        private static ControlTemplate StepButtonTemplate()
        {
            return FluentUi.ButtonTemplate(false, 6);
        }

        // Keyboard control stays in the text input; the accent border marks which
        // input the steppers currently affect whenever that input holds focus.
        private static void HighlightStepPair(bool active, params Button[] steps)
        {
            foreach (Button step in steps)
                step.BorderBrush = active ? AccentBrush : StrokeBrush;
        }

        private static Button TimerStepButton(bool up, string description, Action step)
        {
            Button button = new Button
            {
                Content = StepChevron(up), Template = StepButtonTemplate(),
                MinHeight = 17, MinWidth = 0, Width = 22,
                Padding = new Thickness(0), Margin = new Thickness(0),
                Focusable = false, ToolTip = description, Cursor = Cursors.Hand,
                Background = TileBrush, BorderBrush = StrokeBrush, BorderThickness = new Thickness(1)
            };
            System.Windows.Automation.AutomationProperties.SetName(button, description);
            button.Click += delegate { step(); };
            return button;
        }

        private static Button TimerPresetButton(string label, string tag, Action select)
        {
            Button button = ActionButton(label, false);
            button.Tag = tag; button.MinHeight = 28; button.MinWidth = 0;
            button.FontSize = 12; button.Padding = new Thickness(8, 3, 8, 3);
            button.Click += delegate { select(); };
            return button;
        }

        private static TextBox TimerPartInput(string label, int value, int minimum, int maximum, bool pad)
        {
            TextBox input = new TextBox { Text = value.ToString(pad ? "D2" : "D", CultureInfo.InvariantCulture),
                MinWidth = 0, MaxLength = maximum.ToString(CultureInfo.InvariantCulture).Length,
                TextAlignment = TextAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(4, 3, 4, 3), ToolTip = label };
            System.Windows.Automation.AutomationProperties.SetName(input, label);
            input.GotKeyboardFocus += delegate { input.SelectAll(); };
            input.LostKeyboardFocus += delegate
            {
                int number;
                if (pad && TryTimerPart(input.Text, minimum, maximum, out number))
                    input.Text = number.ToString("D2", CultureInfo.InvariantCulture);
            };
            input.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key != Key.Up && e.Key != Key.Down) return;
                StepTimerPart(input, minimum, maximum, e.Key == Key.Up ? 1 : -1, pad); e.Handled = true;
            };
            input.PreviewMouseWheel += delegate(object sender, MouseWheelEventArgs e)
            {
                if (e.Delta == 0) return;
                StepTimerPart(input, minimum, maximum, e.Delta > 0 ? 1 : -1, pad); e.Handled = true;
            };
            return input;
        }

        private void SetCountdownDraft(int duration)
        {
            if (_countdownHours == null || _countdownMinutes == null || _countdownSeconds == null ||
                _countdownEngine.Running || _countdownEngine.Paused) return;
            _countdownHours.Text = (duration / 3600).ToString("D2", CultureInfo.InvariantCulture);
            _countdownMinutes.Text = (duration / 60 % 60).ToString("D2", CultureInfo.InvariantCulture);
            _countdownSeconds.Text = (duration % 60).ToString("D2", CultureInfo.InvariantCulture);
        }

        private bool TryPasteCountdownDuration(string text)
        {
            if (String.IsNullOrWhiteSpace(text) || _countdownEngine.Running || _countdownEngine.Paused) return false;
            string[] parts = text.Trim().Split(':');
            int h, m, sec;
            if (parts.Length != 3 || !TryTimerPart(parts[0], 0, 23, out h) ||
                !TryTimerPart(parts[1], 0, 59, out m) || !TryTimerPart(parts[2], 0, 59, out sec) ||
                h + m + sec == 0) return false;
            SetCountdownDraft(h * 3600 + m * 60 + sec);
            return true;
        }

        private FrameworkElement CreateCountdownDurationPicker(int duration)
        {
            Border frame = new Border { HorizontalAlignment = HorizontalAlignment.Left,
                Background = TileBrush, BorderBrush = StrokeBrush, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8), Padding = new Thickness(5, 2, 4, 2), MinHeight = 40 };
            Grid row = new Grid();
            frame.Child = row;
            for (int i = 0; i < 6; i++)
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(i == 5 ? 24 : i % 2 == 0 ? 52 : 11) });
            string[] labels = { UiLanguage.T("Часы", "Hours"), UiLanguage.T("Минуты", "Minutes"), UiLanguage.T("Секунды", "Seconds") };
            int[] limits = { 23, 59, 59 };
            TextBox[] parts = new TextBox[3];
            int active = 2;
            for (int i = 0; i < 3; i++)
            {
                int index = i;
                TextBox input = TimerPartInput(labels[i], i == 0 ? duration / 3600 : i == 1 ? duration / 60 % 60 : duration % 60, 0, limits[i], true);
                input.Tag = "CountdownPart" + i;
                input.FontSize = 19; input.Background = Brushes.Transparent; input.BorderThickness = new Thickness(0);
                input.ToolTip = labels[i] + UiLanguage.T(". Стрелки и колесо меняют значение, Enter запускает. Вставьте ЧЧ:ММ:СС целиком.", ". Use arrows or wheel, Enter starts. Paste full HH:MM:SS.");
                parts[i] = input;
                Grid.SetColumn(input, i * 2); row.Children.Add(input);
                if (i < 2)
                {
                    TextBlock colon = Text(":", 19, WhiteBrush);
                    colon.VerticalAlignment = VerticalAlignment.Center; colon.HorizontalAlignment = HorizontalAlignment.Center;
                    Grid.SetColumn(colon, i * 2 + 1); row.Children.Add(colon);
                }
                input.GotKeyboardFocus += delegate { active = index; };
                input.PreviewTextInput += delegate(object sender, TextCompositionEventArgs e)
                {
                    if (e.Text != null && e.Text.IndexOf(':') >= 0)
                    {
                        if (e.Text == ":" && index < 2) { parts[index + 1].Focus(); parts[index + 1].SelectAll(); }
                        else TryPasteCountdownDuration(e.Text);
                        e.Handled = true;
                    }
                };
                DataObject.AddPastingHandler(input, delegate(object sender, DataObjectPastingEventArgs e)
                {
                    string pasted = e.DataObject.GetDataPresent(DataFormats.UnicodeText) ?
                        e.DataObject.GetData(DataFormats.UnicodeText) as string : null;
                    if (pasted != null && pasted.IndexOf(':') >= 0)
                    { TryPasteCountdownDuration(pasted); e.CancelCommand(); }
                });
                input.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
                {
                    if (e.Key == Key.Enter) { ToggleCountdown(); e.Handled = true; return; }
                    if (Keyboard.Modifiers != ModifierKeys.None) return;
                    int next = index;
                    if (e.Key == Key.Left && (input.SelectionLength == input.Text.Length || input.CaretIndex == 0)) next--;
                    if (e.Key == Key.Right && (input.SelectionLength == input.Text.Length || input.CaretIndex == input.Text.Length)) next++;
                    if (next >= 0 && next < 3 && next != index) { parts[next].Focus(); parts[next].SelectAll(); e.Handled = true; }
                };
            }
            _countdownHours = parts[0]; _countdownMinutes = parts[1]; _countdownSeconds = parts[2];
            Grid arrows = new Grid();
            arrows.RowDefinitions.Add(new RowDefinition()); arrows.RowDefinitions.Add(new RowDefinition());
            Button up = TimerStepButton(true, UiLanguage.T("Увеличить выбранный разряд", "Increase selected part"),
                delegate { StepTimerPart(parts[active], 0, limits[active], 1, true); });
            Button down = TimerStepButton(false, UiLanguage.T("Уменьшить выбранный разряд", "Decrease selected part"),
                delegate { StepTimerPart(parts[active], 0, limits[active], -1, true); });
            up.Tag = "CountdownPartUp"; down.Tag = "CountdownPartDown";
            up.Margin = new Thickness(1, 0, 1, 1); down.Margin = new Thickness(1, 1, 1, 0);
            Grid.SetRow(down, 1); arrows.Children.Add(up); arrows.Children.Add(down);
            Grid.SetColumn(arrows, 5); row.Children.Add(arrows);
            // One stepper pair serves all three inputs: mark it active while any
            // part holds the keyboard focus, mirroring the tracked active part.
            frame.GotKeyboardFocus += delegate { HighlightStepPair(true, up, down); };
            frame.LostKeyboardFocus += delegate { if (!frame.IsKeyboardFocusWithin) HighlightStepPair(false, up, down); };
            return frame;
        }

        private static TextBox PomodoroNumberBox(WrapPanel parent, string name, int value, int maximum, string tag)
        {
            return TimerNumberBox(parent, name, value, 1, maximum, tag, UiLanguage.T(" (минуты)", " (minutes)"));
        }

        private static TextBox TimerNumberBox(WrapPanel parent, string name, int value, int minimum, int maximum, string tag, string unit = "")
        {
            StackPanel column = new StackPanel { Margin = new Thickness(0, 0, 16, 0) };
            // A clear gap between the caption and the field keeps the three columns readable.
            TextBlock caption = Text(name, 12, MutedBrush);
            caption.Margin = new Thickness(1, 0, 1, 6);
            column.Children.Add(caption);
            Grid part = new Grid { Width = 108, Height = 36 };
            part.ColumnDefinitions.Add(new ColumnDefinition()); part.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            part.RowDefinitions.Add(new RowDefinition()); part.RowDefinitions.Add(new RowDefinition());
            TextBox input = TimerPartInput(name + unit, value, minimum, maximum, false);
            input.Tag = tag;
            Grid.SetRowSpan(input, 2); part.Children.Add(input);
            Button up = TimerStepButton(true, UiLanguage.T("Увеличить: ", "Increase: ") + name,
                delegate { StepTimerPart(input, minimum, maximum, 1, false); });
            Button down = TimerStepButton(false, UiLanguage.T("Уменьшить: ", "Decrease: ") + name,
                delegate { StepTimerPart(input, minimum, maximum, -1, false); });
            up.Tag = tag + "Up"; down.Tag = tag + "Down";
            up.Margin = new Thickness(1, 0, 1, 1); down.Margin = new Thickness(1, 1, 1, 0);
            Grid.SetColumn(up, 1); Grid.SetColumn(down, 1); Grid.SetRow(down, 1);
            part.Children.Add(up); part.Children.Add(down);
            // Accent border while this field holds keyboard focus.
            input.GotKeyboardFocus += delegate { HighlightStepPair(true, up, down); };
            input.LostKeyboardFocus += delegate { HighlightStepPair(false, up, down); };
            column.Children.Add(part);
            parent.Children.Add(column);
            return input;
        }

        private static string AntiIdleScopeLabel(string scope)
        {
            switch (RdpKeepAwake.NormalizeScope(scope))
            {
                case "local": return UiLanguage.T("Локальный компьютер", "Local computer");
                case "both": return UiLanguage.T("Локальный компьютер и RDP", "Local computer and RDP");
                default: return UiLanguage.T("Только RDP", "RDP only");
            }
        }

        private bool ConfirmAntiIdle(string scope, int key, int seconds)
        {
            string message = String.Format(UiLanguage.T(
                "AppShelf будет нажимать F{0} при бездействии от {1} с. Область: {2}. Это может влиять на открытое приложение. Системные блокировки и политики остаются в силе.",
                "AppShelf sends F{0} after {1} seconds of inactivity. Scope: {2}. This may affect the foreground application. System locks and policies remain in force."),
                RdpKeepAwake.NormalizeKey(key), RdpKeepAwake.NormalizeSeconds(seconds), AntiIdleScopeLabel(scope));
            return ConfirmCompactAction(this, UiLanguage.T("Антипростой", "Keep awake"), "monitor-check", message, UiLanguage.T("Включить", "Enable"));
        }

        private void ResetAntiIdleTimer()
        {
            _antiIdleGate.Reset(unchecked((uint)Environment.TickCount));
            if (_rdpTimer == null) return;
            if (_config.RdpKeepAwake && _canSave) _rdpTimer.Start();
            else _rdpTimer.Stop();
        }

        private static void FormatAntiIdleIndicator(TextBlock label, Run value)
        {
            label.Inlines.Add(new Run(UiLanguage.T("Антипростой: ", "Keep awake: "))
                { Foreground = WhiteBrush, FontWeight = FontWeights.SemiBold });
            value.Foreground = MutedBrush;
            value.FontWeight = FontWeights.Normal;
            label.Inlines.Add(value);
        }

        private void UpdateRdpStatus()
        {
            if (_rdpStatusValue == null) return;
            string status;
            if (!_config.RdpKeepAwake) status = UiLanguage.T("выключен", "off");
            else
            {
                bool remote;
                bool available = false;
                try { available = RdpKeepAwake.TryGetSession(out remote) && RdpKeepAwake.IsEligibleDesktop(remote); }
                catch (Exception) { remote = false; }
                if (!_canSave || !available) status = UiLanguage.T("недоступен", "unavailable");
                else if (!RdpKeepAwake.ScopeAllows(_config.AntiIdleScope, remote))
                    status = UiLanguage.T("пауза", "paused");
                else status = remote ? "RDP"
                    : UiLanguage.T("локальный", "local");
            }
            if (_rdpStatusValue.Text != status) _rdpStatusValue.Text = status;
        }

        private void TickRdpKeepAwake()
        {
            if (!_config.RdpKeepAwake || !_canSave) return;
            try { RdpKeepAwake.KeepSessionActiveIfIdle(_config, _antiIdleGate); }
            catch (Exception ex) { ConfigStore.Log(ex); }
            UpdateRdpStatus();
        }

        private static List<UIElement> SettingsRange(List<UIElement> controls, UIElement first, UIElement last)
        {
            int start = controls.IndexOf(first);
            int end = controls.IndexOf(last);
            if (start < 0 || end < start)
                throw new InvalidOperationException(UiLanguage.T("Не удалось собрать раздел настроек.", "Could not assemble settings section."));
            return controls.GetRange(start, end - start + 1);
        }

        // A vector chevron avoids font-dependent triangle glyphs and stays thin at high DPI.
        private static void SetSettingsArrow(System.Windows.Shapes.Path arrow, bool expanded)
        {
            arrow.Data = Geometry.Parse(expanded
                ? "M 1,2 L 5,7 L 9,2"
                : "M 2,1 L 7,5 L 2,9");
        }

        private static void AddSettingsSection(StackPanel layout, string key, string title,
            IEnumerable<UIElement> elements, Dictionary<string, Border> bodies,
            Dictionary<string, System.Windows.Shapes.Path> arrows, Dictionary<string, Border> headers,
            Action<string> toggle)
        {
            // One enclosing panel owns the edges; sections are rows separated by thin lines.
            if (layout.Children.Count > 0)
                layout.Children.Add(new Border
                {
                    Tag = "SettingsAccordionDivider",
                    Height = 1, Background = FluentUi.Brush("#334153"),
                    Margin = new Thickness(10, 0, 10, 0)
                });
            StackPanel section = new StackPanel();
            Button header = ActionButton("", false);
            header.Style = FluentUi.BottomCategoryButtonStyle();
            header.Background = Brushes.Transparent;
            header.BorderBrush = Brushes.Transparent;
            header.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            header.Margin = new Thickness(0);
            header.Padding = new Thickness(10, 6, 10, 6);
            header.MinHeight = 36;
            StackPanel caption = new StackPanel { Orientation = Orientation.Horizontal };
            System.Windows.Shapes.Path arrow = new System.Windows.Shapes.Path
            {
                Width = 10, Height = 10,
                Stroke = FluentUi.Secondary, StrokeThickness = 1.6,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            };
            SetSettingsArrow(arrow, false);
            caption.Children.Add(arrow);
            TextBlock label = Text(title, 12.5, WhiteBrush);
            label.FontWeight = FontWeights.Medium;
            caption.Children.Add(label);
            header.Content = caption;
            header.Tag = key;
            System.Windows.Automation.AutomationProperties.SetName(header, title);
            header.ToolTip = UiLanguage.T("Развернуть или свернуть раздел ", "Expand or collapse section ") + title;
            header.Click += delegate { toggle(key); };
            Border heading = new Border
            {
                Tag = "SettingsAccordionHeader:" + key,
                CornerRadius = new CornerRadius(9),
                Background = Brushes.Transparent, Child = header
            };
            section.Children.Add(heading);

            StackPanel contents = new StackPanel();
            foreach (UIElement control in elements) contents.Children.Add(control);
            Border body = new Border
            {
                // No separate filled card: the single container stays visible behind contents.
                Background = Brushes.Transparent,
                Padding = new Thickness(14, 8, 14, 10),
                Child = contents, Visibility = Visibility.Collapsed
            };
            section.Children.Add(body);
            bodies[key] = body;
            arrows[key] = arrow;
            headers[key] = heading;
            layout.Children.Add(section);
        }

        // Limit decoding across gallery instances, including a quickly closed/reopened
        // dialog. Only frozen WPF brushes cross the worker/UI thread boundary.
        private static readonly SemaphoreSlim BackgroundGalleryDecodeGate = new SemaphoreSlim(1, 1);

        private static Brush BackgroundGalleryThumbnail(string preset)
        {
            if (!CustomBackgroundStore.IsCustomPreset(preset))
                return FluentUi.MainWindowBackground(preset, 190, 108);
            string path = CustomBackgroundStore.FilePath(preset);
            if (path == null || !File.Exists(path)) return null;
            try
            {
                BitmapImage image = new BitmapImage();
                using (FileStream input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                {
                    BitmapDecoder decoder = BitmapDecoder.Create(input,
                        BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                    BitmapFrame frame = decoder.Frames[0];
                    int width = frame.PixelWidth;
                    int height = frame.PixelHeight;
                    input.Position = 0;
                    image.BeginInit();
                    image.StreamSource = input;
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    // Bound both landscape and portrait thumbnails; never upscale
                    // a narrow source into a bitmap hundreds of thousands of pixels tall.
                    if (width >= height) image.DecodePixelWidth = Math.Min(320, width);
                    else image.DecodePixelHeight = Math.Min(320, height);
                    image.EndInit();
                    image.Freeze();
                }
                ImageBrush brush = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
                brush.Freeze();
                return brush;
            }
            catch (Exception error)
            {
                ConfigStore.Log(error);
                return null;
            }
        }

        private static bool ConfirmGalleryBackgroundDeletion(Window dialog, string preset)
        {
            return MessageBox.Show(dialog,
                UiLanguage.T("Удалить пользовательский фон «", "Delete custom background «") + CustomBackgroundStore.DisplayName(preset) +
                UiLanguage.T("»? Исходное изображение не будет удалено.", "»? The original image will not be deleted."),
                UiLanguage.T("AppShelf — удалить фон", "AppShelf — Delete background"), MessageBoxButton.YesNo,
                MessageBoxImage.Question) == MessageBoxResult.Yes;
        }

        private bool DeleteGalleryBackground(string preset, Func<string, bool> select)
        {
            if (!_canSave || !CustomBackgroundStore.IsCustomPreset(preset)) return false;
            string path = CustomBackgroundStore.FilePath(preset);
            try
            {
                // Never follow a redirected gallery directory or a file reparse point.
                // File.Delete itself tolerates a file already removed outside AppShelf.
                if (Directory.Exists(CustomBackgroundStore.DirectoryPath) &&
                    (File.GetAttributes(CustomBackgroundStore.DirectoryPath) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException(UiLanguage.T("Папка фонов перенаправлена.", "Background directory is redirected."));
                if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException(UiLanguage.T("Файл фона является ссылкой.", "Background file is a link."));
                // Commit a valid fallback before deleting an active image. If saving
                // fails, do not touch the file. If deletion fails, keep the safe fallback
                // and keep the gallery tile so the user can retry.
                if (String.Equals(_config.MainBackgroundPreset, preset, StringComparison.Ordinal) &&
                    !select("blue-arcs")) return false;
                if (Directory.Exists(CustomBackgroundStore.DirectoryPath)) File.Delete(path);
                FluentUi.ForgetCustomBackground(preset);
                return true;
            }
            catch (Exception ex)
            {
                ShowError(UiLanguage.T("Не удалось удалить фон.", "Could not delete background."), ex);
                return false;
            }
        }

        private ComboBox WallpaperImportChoice()
        {
            var choice = new ComboBox {
                Tag = "WallpaperImportResolution", MinHeight = 33, IsEnabled = _canSave,
                ToolTip = UiLanguage.T(
                    "Только для новых фонов. Исходное разрешение — до 8192 пикселей по каждой стороне, 36 Мп и 20 МБ.",
                    "New backgrounds only. Original resolution supports up to 8192 pixels per side, 36 MP and 20 MB.")
            };
            choice.Items.Add(UiLanguage.T("До 4K", "Up to 4K"));
            choice.Items.Add(UiLanguage.T("Исходное разрешение", "Original resolution"));
            choice.SelectedIndex = _config.KeepWallpaperResolution ? 1 : 0;
            System.Windows.Automation.AutomationProperties.SetName(choice,
                UiLanguage.T("Разрешение при импорте фона", "Background import resolution"));
            FluentUi.StyleComboBox(choice);
            return choice;
        }

        private void ShowBackgroundGallery()
        {
            if (!_canSave) { ShowSaveDisabled(); return; }
            Window dialog = new Window
            {
                Title = UiLanguage.T("AppShelf — галерея фонов", "AppShelf — Background gallery"), Owner = this,
                Width = 745, Height = 535, MinWidth = 495, MinHeight = 385,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            FluentUi.PrepareWindow(dialog);
            DockPanel root = new DockPanel { Margin = new Thickness(18) };
            dialog.Content = root;

            StackPanel header = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);
            StackPanel title = new StackPanel { Orientation = Orientation.Horizontal };
            var imageIcon = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 2,2 H 18 V 18 H 2 Z M 2,14 L 7,9 L 11,13 L 14,10 L 18,14 M 8,6 H 9"),
                Width = 20, Height = 20, Stroke = AccentBrush, StrokeThickness = 1.5, Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 9, 0)
            };
            title.Children.Add(imageIcon);
            TextBlock heading = Text(UiLanguage.T("Галерея фонов", "Background gallery"), 23, WhiteBrush);
            heading.FontWeight = FontWeights.Bold;
            title.Children.Add(heading);
            header.Children.Add(title);
            TextBlock explanation = Text(
                BackgroundRotationSettings.Active(_config.BackgroundRotation) ?
                    UiLanguage.T("Выбор изображения переключит оформление в статический режим. Правый клик — удалить пользовательский фон.", "Choosing an image switches to static mode. Right-click to delete a custom background.") :
                    UiLanguage.T("Нажми на изображение, чтобы сразу применить его. Правый клик — удалить пользовательский фон.", "Click an image to apply it immediately. Right-click a custom background to delete it."),
                12, MutedBrush);
            explanation.TextWrapping = TextWrapping.Wrap;
            explanation.Margin = new Thickness(0, 5, 0, 0);
            header.Children.Add(explanation);
            WrapPanel actions = new WrapPanel { Margin = new Thickness(0, 9, 0, 0) };
            header.Children.Add(actions);
            var galleryFilters = new List<Button>();
            string[] filterNames = { UiLanguage.T("Все", "All"), UiLanguage.T("Встроенные", "Built-in"), UiLanguage.T("Мои фоны", "My backgrounds") };
            for (int i = 0; i < filterNames.Length; i++)
            {
                Button filter = ActionButton(filterNames[i], i == 0);
                filter.Tag = "BackgroundGalleryFilter:" + i;
                filter.Margin = new Thickness(0, 0, 6, 4);
                galleryFilters.Add(filter); actions.Children.Add(filter);
            }
            Button import = ActionButton("", true);
            import.Tag = "BackgroundGalleryImport";
            StackPanel importLabel = new StackPanel { Orientation = Orientation.Horizontal };
            importLabel.Children.Add(new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 1,6 H 11 M 6,1 V 11"), Width = 12, Height = 12,
                Stroke = FluentUi.Foreground, StrokeThickness = 1.5, Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0)
            });
            string addName = UiLanguage.T("Добавить", "Add");
            importLabel.Children.Add(Text(addName, 12, FluentUi.Foreground));
            import.Content = importLabel;
            System.Windows.Automation.AutomationProperties.SetName(import, addName);
            actions.Children.Add(import);
            ComboBox resolution = WallpaperImportChoice();
            resolution.Width = 215;
            resolution.Margin = new Thickness(6, 0, 0, 4);
            actions.Children.Add(resolution);
            resolution.SelectionChanged += delegate
            {
                bool keep = resolution.SelectedIndex == 1;
                if (keep == _config.KeepWallpaperResolution) return;
                AppConfig pending = _config.Copy();
                pending.KeepWallpaperResolution = keep;
                if (!SaveConfigChanges(pending))
                    resolution.SelectedIndex = _config.KeepWallpaperResolution ? 1 : 0;
            };
            TextBlock loading = Text(UiLanguage.T("Загрузка пользовательских фонов…", "Loading custom backgrounds…"), 12, MutedBrush);
            loading.Tag = "BackgroundGalleryLoading";
            loading.Margin = new Thickness(0, 5, 0, 0);
            header.Children.Add(loading);

            Button close = ActionButton(UiLanguage.T("Закрыть", "Close"), false);
            close.HorizontalAlignment = HorizontalAlignment.Right;
            close.Margin = new Thickness(0, 10, 0, 0);
            close.Click += delegate { dialog.Close(); };
            DockPanel.SetDock(close, Dock.Bottom);
            root.Children.Add(close);

            ScrollViewer scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            FluentUi.StyleSettingsScroll(scroll);
            root.Children.Add(scroll);
            WrapPanel tiles = new WrapPanel();
            scroll.Content = tiles;
            Dictionary<string, Button> choices =
                new Dictionary<string, Button>(StringComparer.Ordinal);

            int currentFilter = 0;
            Dictionary<string, FrameworkElement> checks = new Dictionary<string, FrameworkElement>(StringComparer.Ordinal);
            Action refreshSelection = delegate
            {
                foreach (KeyValuePair<string, Button> item in choices)
                {
                    bool active = item.Key == _config.MainBackgroundPreset;
                    bool custom = CustomBackgroundStore.IsCustomPreset(item.Key);
                    item.Value.BorderBrush = active ? AccentBrush : StrokeBrush;
                    item.Value.Visibility = currentFilter == 0 || custom == (currentFilter == 2) ? Visibility.Visible : Visibility.Collapsed;
                    checks[item.Key].Visibility = active ? Visibility.Visible : Visibility.Collapsed;
                }
                for (int n = 0; n < galleryFilters.Count; n++)
                    galleryFilters[n].BorderBrush = n == currentFilter ? AccentBrush : StrokeBrush;
            };
            for (int n = 0; n < galleryFilters.Count; n++)
            {
                int index = n;
                galleryFilters[n].Click += delegate { currentFilter = index; refreshSelection(); };
            }
            scroll.SizeChanged += delegate
            {
                double width = Math.Max(128, scroll.ViewportWidth);
                int columns = Math.Max(1, (int)(width / 170));
                tiles.ItemWidth = Math.Floor(width / columns);
            };
            Func<string, bool> select = delegate(string selectedPreset)
            {
                BackgroundRotationSettings before = _config.BackgroundRotation;
                if (!BackgroundRotationSettings.Active(before) &&
                    String.Equals(_config.MainBackgroundPreset, selectedPreset, StringComparison.Ordinal)) return true;
                AppConfig pending = _config.Copy();
                pending.MainBackgroundPreset = selectedPreset;
                if (pending.BackgroundRotation != null) pending.BackgroundRotation.Mode = null;
                if (!SaveConfigChanges(pending)) return false;
                CancelBackgroundRequest();
                RestoreBackgroundAfterSettings(before, true);
                ApplyGroupAppearancePreview(selectedPreset, FluentUi.NormalizeGroupOpacity(_config.GroupOpacity));
                RenderTiles();
                refreshSelection();
                return true;
            };
            // A brush has no desired size. Stretch the presenter so the preview
            // fills the tile even when the selection mark is collapsed.
            ControlTemplate previewTemplate = FluentUi.ButtonTemplate(stretchContent: true, stretchVertically: true);
            Action<string, Brush> addChoice = delegate(string preset, Brush thumbnail)
            {
                string selectedPreset = preset;
                string label = preset == "blue-arcs" ? UiLanguage.T("Синие дуги", "Blue arcs") :
                    preset == "graphite" ? UiLanguage.T("Графит", "Graphite") :
                    CustomBackgroundStore.DisplayName(preset);
                Button choice = ActionButton("", false);
                choice.Height = 118;
                choice.Padding = new Thickness(3);
                choice.Margin = new Thickness(0, 0, 8, 8);
                choice.Template = previewTemplate;
                System.Windows.Automation.AutomationProperties.SetName(choice, label);
                choice.ToolTip = label;
                choice.Tag = preset;
                choice.IsEnabled = thumbnail != null;
                Grid content = new Grid();
                Border picture = new Border
                {
                    Background = thumbnail ?? FluentUi.MainWindowBackground("graphite"),
                    CornerRadius = new CornerRadius(6)
                };
                content.Children.Add(picture);
                var checkMark = new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse("M 2,7 L 6,11 L 12,3"), Width = 14, Height = 14,
                    Stroke = Brushes.White, StrokeThickness = 2, Stretch = Stretch.Uniform
                };
                Border check = new Border
                {
                    Child = checkMark, CornerRadius = new CornerRadius(11), Padding = new Thickness(4),
                    Background = AccentBrush, Margin = new Thickness(4),
                    HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top
                };
                content.Children.Add(check); checks.Add(preset, check);
                TextBlock unavailable = Text(UiLanguage.T("Не удалось прочитать", "Could not read image"), 12, FluentUi.Foreground);
                unavailable.VerticalAlignment = VerticalAlignment.Center;
                unavailable.HorizontalAlignment = HorizontalAlignment.Center;
                unavailable.TextWrapping = TextWrapping.Wrap;
                unavailable.Visibility = thumbnail == null ? Visibility.Visible : Visibility.Collapsed;
                content.Children.Add(unavailable);
                choice.Content = content;
                choices.Add(preset, choice);
                tiles.Children.Add(choice);
                refreshSelection();
                choice.Click += delegate
                {
                    if (!choice.IsEnabled || !choices.ContainsKey(selectedPreset)) return;
                    if (CustomBackgroundStore.IsCustomPreset(selectedPreset) &&
                        !File.Exists(CustomBackgroundStore.FilePath(selectedPreset)))
                    {
                        choice.IsEnabled = false;
                        unavailable.Visibility = Visibility.Visible;
                        return;
                    }
                    select(selectedPreset);
                };
                if (CustomBackgroundStore.IsCustomPreset(selectedPreset))
                {
                    ContextMenu menu = new ContextMenu();
                    menu.Items.Add(MenuAction(UiLanguage.T("Удалить фон…", "Delete background…"), delegate
                    {
                        if (!choices.ContainsKey(selectedPreset) ||
                            !ConfirmGalleryBackgroundDeletion(dialog, selectedPreset)) return;
                        if (!DeleteGalleryBackground(selectedPreset, delegate(string fallback)
                        {
                            if (!BackgroundRotationSettings.Active(_config.BackgroundRotation)) return select(fallback);
                            AppConfig pending = _config.Copy();
                            pending.MainBackgroundPreset = fallback;
                            if (!SaveConfigChanges(pending)) return false;
                            ApplyRestingBackground();
                            return true;
                        })) return;
                        choices.Remove(selectedPreset); checks.Remove(selectedPreset);
                        tiles.Children.Remove(choice);
                        refreshSelection();
                    }));
                    choice.ContextMenu = menu;
                    ContextMenuService.SetShowOnDisabled(choice, true);
                }
            };

            // The two built-ins are cheap vector brushes. No file enumeration or
            // custom decoding takes place on the UI thread before the first render.
            foreach (string preset in new string[] { "blue-arcs", "graphite" })
                addChoice(preset, BackgroundGalleryThumbnail(preset));

            CancellationTokenSource cancellation = new CancellationTokenSource();
            CancellationToken token = cancellation.Token;
            bool started = false, finished = false, closed = false;
            import.Click += async delegate
            {
                OpenFileDialog galleryPicker = new OpenFileDialog
                {
                    Title = UiLanguage.T("Добавить собственный фон AppShelf", "Add custom AppShelf background"),
                    Filter = UiLanguage.T("Изображения (*.jpg;*.jpeg;*.png)|*.jpg;*.jpeg;*.png", "Images (*.jpg;*.jpeg;*.png)|*.jpg;*.jpeg;*.png"),
                    CheckFileExists = true, Multiselect = false
                };
                if (galleryPicker.ShowDialog(dialog) != true) return;
                import.IsEnabled = false;
                try
                {
                    string file = galleryPicker.FileName;
                    bool keep = _config.KeepWallpaperResolution;
                    string preset = await Task.Run(delegate { return CustomBackgroundStore.ImportWithResolution(file, keep); });
                    if (closed) return;
                    Brush preview;
                    await BackgroundGalleryDecodeGate.WaitAsync();
                    try { preview = await Task.Run(delegate { return BackgroundGalleryThumbnail(preset); }); }
                    finally { BackgroundGalleryDecodeGate.Release(); }
                    if (closed) return;
                    if (!choices.ContainsKey(preset)) addChoice(preset, preview);
                    currentFilter = 2;
                    refreshSelection();
                }
                catch (Exception ex)
                {
                    if (!closed) ShowError(UiLanguage.T("Не удалось добавить фон.", "Could not add background."), ex);
                    else ConfigStore.Log(ex);
                }
                finally { if (!closed) import.IsEnabled = true; }
            };
            dialog.Closed += delegate { closed = true; cancellation.Cancel(); if (!started || finished) cancellation.Dispose(); };
            dialog.ContentRendered += async delegate
            {
                if (started || token.IsCancellationRequested) return;
                started = true;
                try
                {
                    List<string> presets = await Task.Run(delegate { return CustomBackgroundStore.ListPresets(); }, token);
                    foreach (string preset in presets)
                    {
                        token.ThrowIfCancellationRequested();
                        Brush thumbnail;
                        await BackgroundGalleryDecodeGate.WaitAsync(token);
                        try
                        {
                            thumbnail = await Task.Run(delegate { return BackgroundGalleryThumbnail(preset); }, token);
                        }
                        finally { BackgroundGalleryDecodeGate.Release(); }
                        token.ThrowIfCancellationRequested();
                        if (!choices.ContainsKey(preset)) addChoice(preset, thumbnail);
                        // Let input and rendering run between tiles even if a task
                        // completed synchronously before the dispatcher resumed.
                        await dialog.Dispatcher.InvokeAsync(new Action(delegate { }), DispatcherPriority.Background);
                    }
                    loading.Visibility = Visibility.Collapsed;
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    ConfigStore.Log(ex);
                    if (!token.IsCancellationRequested)
                    {
                        loading.Text = UiLanguage.T("Не удалось загрузить все фоны.", "Could not load all backgrounds.");
                        loading.Tag = "BackgroundGalleryLoadFailed";
                    }
                }
                finally
                {
                    // Closed cancels the next step; the current decode may complete,
                    // but its result is discarded and no more controls are created.
                    finished = true;
                    if (token.IsCancellationRequested) cancellation.Dispose();
                }
            };
            dialog.ShowDialog();
        }

        private static string SettingsDestination(string key)
        {
            switch (key)
            {
                case "network": case "plugins": return "collections";
                case "language": return "windows";
                case "panel": return "appearance-panel";
                default: return key;
            }
        }

        private static Expander AdvancedSettings(IEnumerable<UIElement> items, bool expanded)
        {
            StackPanel content = new StackPanel { Margin = new Thickness(4, 10, 4, 0) };
            foreach (UIElement item in items) content.Children.Add(item);
            return SettingsDisclosure(UiLanguage.T("Расширенные настройки", "Advanced settings"), content, expanded);
        }

        private static Expander SettingsDisclosure(string title, UIElement content, bool expanded)
        {
            var row = new Expander { Header = title, Template = FluentUi.SettingsDisclosureTemplate.Value,
                IsExpanded = expanded, Content = content, Margin = new Thickness(0, 8, 0, 4),
                Foreground = AccentBrush, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            System.Windows.Automation.AutomationProperties.SetName(row, title);
            return row;
        }

        private static Border BackupSettingsCard(string title, params UIElement[] controls)
        {
            var body = new StackPanel();
            TextBlock heading = Text(title, 15, WhiteBrush);
            heading.TextWrapping = TextWrapping.Wrap;
            heading.FontWeight = FontWeights.SemiBold;
            heading.Margin = new Thickness(0, 0, 0, 8);
            body.Children.Add(heading);
            foreach (UIElement control in controls) body.Children.Add(control);
            var card = UpdateCard(body);
            System.Windows.Automation.AutomationProperties.SetName(card, title);
            return card;
        }

        // The rail and the compact accordion navigate the same controls and draft.
        private static Action SettingsNavigation(Grid host, ScrollViewer scroll, StackPanel rows,
            Dictionary<string, Border> sections, Dictionary<string, Border> headers,
            Action<string> select, TextBlock title, TextBlock hint, Button expandAll, Button collapseAll)
        {
            string[] keys = { "windows", "appearance", "weather", "time", "sync", "devices", "collections", "updates", "data" };
            string[] icons = { "app-window", "layout-dashboard", "cloud-sun", "timer", "cloud", "link", "puzzle", "refresh-cw", "archive" };
            StackPanel rail = new StackPanel { Width = 225, HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(14, 20, 0, 0), Tag = "SettingsNavigation" };
            TextBlock caption = Text(UiLanguage.T("Настройки", "Settings"), 20, WhiteBrush);
            caption.FontWeight = FontWeights.SemiBold;
            caption.Margin = new Thickness(10, 0, 0, 18);
            rail.Children.Add(caption);
            host.Children.Add(rail);
            Dictionary<string, Button> links = new Dictionary<string, Button>();
            for (int i = 0; i < keys.Length; i++)
            {
                string key = keys[i];
                string label = System.Windows.Automation.AutomationProperties.GetName(headers[key].Child);
                Button link = ActionButton("", false);
                link.Tag = "SettingsNav:" + key;
                link.Style = FluentUi.BottomCategoryButtonStyle();
                link.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                link.Padding = new Thickness(10, 9, 8, 9);
                link.Margin = new Thickness(0, 0, 0, 4);
                link.MinHeight = 40;
                link.BorderBrush = Brushes.Transparent;
                System.Windows.Automation.AutomationProperties.SetName(link, label);
                DockPanel row = new DockPanel();
                FrameworkElement icon = LucideIcons.Icon(icons[i], 17, AccentBrush);
                icon.Margin = new Thickness(0, 0, 10, 0);
                row.Children.Add(icon);
                TextBlock text = Text(label, 13, WhiteBrush);
                text.TextWrapping = TextWrapping.Wrap;
                text.VerticalAlignment = VerticalAlignment.Center;
                row.Children.Add(text);
                link.Content = row;
                link.Click += delegate
                {
                    if (sections[key].Visibility != Visibility.Visible) select(key);
                    scroll.ScrollToHome();
                };
                links.Add(key, link);
                rail.Children.Add(link);
            }
            bool wasWide = false;
            Action update = delegate
            {
                int open = 0;
                string current = null;
                foreach (string key in keys)
                    if (sections[key].Visibility == Visibility.Visible) { open++; current = key; }
                bool wide = host.ActualWidth >= 760 && host.ActualHeight >= 480 && open == 1;
                rail.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
                scroll.Margin = new Thickness(wide ? 239 : 0, 0, 0, 0);
                title.Text = wide ? System.Windows.Automation.AutomationProperties.GetName(links[current])
                    : UiLanguage.T("Настройки", "Settings");
                title.TextWrapping = TextWrapping.Wrap;
                hint.Visibility = wide ? Visibility.Collapsed : Visibility.Visible;
                collapseAll.Visibility = wide ? Visibility.Collapsed : Visibility.Visible;
                expandAll.Visibility = wide ? Visibility.Collapsed : Visibility.Visible;
                foreach (string key in keys)
                {
                    headers[key].Visibility = wide ? Visibility.Collapsed : Visibility.Visible;
                    links[key].Background = current == key ? (Brush)TileBrush : Brushes.Transparent;
                    System.Windows.Automation.AutomationProperties.SetItemStatus(links[key],
                        current == key ? UiLanguage.T("Выбрано", "Selected") : "");
                }
                foreach (UIElement item in rows.Children)
                    if (item is Border) item.Visibility = wide ? Visibility.Collapsed : Visibility.Visible;
                if (wide != wasWide)
                {
                    wasWide = wide;
                    if (wide) scroll.ScrollToHome();
                    else if (open == 1) scroll.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(delegate
                    {
                        if (!wasWide && headers[current].IsVisible && sections[current].IsVisible)
                            scroll.ScrollToVerticalOffset(Math.Max(0, headers[current].TranslatePoint(new Point(),
                                (UIElement)scroll.Content).Y - 5));
                    }));
                }
            };
            host.SizeChanged += delegate { update(); };
            update();
            return update;
        }

        private void ShowSettings()
        {
            ShowSettingsSection(null);
        }

        // Direct entry points open a specific section without changing the user's
        // normal entry point from the main Settings menu.
        private void ShowSettingsSection(string requestedSection)
        {
            WindowsStartup.State startupState;
            try { startupState = WindowsStartup.Read(); }
            catch (Exception ex)
            {
                ShowError(UiLanguage.T("Не удалось прочитать автозапуск Windows.", "Could not read Windows startup settings."), ex);
                return;
            }
            Window dialog = new Window
            {
                Title = UiLanguage.T("AppShelf — настройки", "AppShelf — settings"), Owner = this, Tag = "AppShelfSettings",
                Width = Math.Min(850, SystemParameters.WorkArea.Width - 32),
                Height = Math.Min(670, SystemParameters.WorkArea.Height - 32),
                MinWidth = 490, MinHeight = 430,
                ResizeMode = ResizeMode.CanResize, WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            FluentUi.PrepareWindow(dialog);
            DockPanel settingsRoot = new DockPanel();
            dialog.Content = settingsRoot;
            ScrollViewer settingsScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            FluentUi.StyleSettingsScroll(settingsScroll);
            StackPanel layout = new StackPanel { Margin = new Thickness(22, 19, 22, 12) };
            settingsScroll.Content = layout;
            Grid settingsHost = new Grid();
            settingsHost.Children.Add(settingsScroll);
            settingsRoot.Children.Add(settingsHost);
            TextBlock settingsTitle = Text(UiLanguage.T("Настройки", "Settings"), 24, WhiteBrush);
            settingsTitle.FontWeight = FontWeights.Bold;
            settingsTitle.Margin = new Thickness(0, 0, 0, 2);
            layout.Children.Add(settingsTitle);
            TextBlock settingsHint = Text(UiLanguage.T("Настрой панель под свой рабочий процесс.", "Customize the launcher for your workflow."), 12, MutedBrush);
            settingsHint.Margin = new Thickness(0, 0, 0, 19);
            layout.Children.Add(settingsHint);
            TextBlock panelTitle = Text(UiLanguage.T("НИЖНЯЯ ПАНЕЛЬ", "BOTTOM PANEL"), 11, AccentBrush);
            panelTitle.FontWeight = FontWeights.SemiBold;
            panelTitle.Margin = new Thickness(0, 0, 0, 12);
            layout.Children.Add(panelTitle);
            CheckBox musicModule = new CheckBox {
                Content = UiLanguage.T("Управление музыкой Windows", "Windows media controls"),
                Tag = "MusicModule", IsChecked = _config.MusicEnabled, Foreground = WhiteBrush,
                Margin = new Thickness(0, 0, 0, 8),
                ToolTip = UiLanguage.T("Текущий источник Windows. Виджет можно добавить отдельно, даже если индикатор скрыт.",
                    "The current Windows source. You can add the widget separately even with the indicator hidden.")
            };
            layout.Children.Add(musicModule);
            Button remoteMedia = ActionButton(UiLanguage.T("Медиа ПК с часов", "PC media from watch"), false);
            remoteMedia.Tag = "MediaPcSettingsEntry";
            remoteMedia.HorizontalAlignment = HorizontalAlignment.Left;
            remoteMedia.Margin = new Thickness(0, 0, 0, 8);
            remoteMedia.Click += delegate { ShowMediaPcSettings(dialog); };
            // Retain a style donor for the other settings selectors, not a visible mode selector.
            ComboBox panelMode = new ComboBox();
            TextBlock favoritesLabel = Text(UiLanguage.T("Индикаторы (галочка — показывать):", "Indicators (checked — visible):"), 12, MutedBrush);
            layout.Children.Add(favoritesLabel);
            ListBox favoriteList = new ListBox
            {
                Tag = "BottomPanelIndicatorSettings",
                Height = 120, Background = TileBrush, Foreground = WhiteBrush,
                BorderBrush = StrokeBrush, BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 6, 0, 5)
            };
            FluentUi.StyleBottomPanelInputs(panelMode, favoriteList);
            List<string> configuredFavorites = BottomPanelFavorites(_config);
            List<string> settingsOrder = MergeBottomOrder(_config.BottomIndicatorOrder, KnownBottomOrder(true));
            if (!settingsOrder.Contains("music")) settingsOrder.Add("music");
            List<string> originalRows = new List<string>();
            List<string> originalChecked = new List<string>();
            foreach (string key in settingsOrder)
            {
                if (Array.IndexOf(BottomPanelKeys, key) < 0 || IsLegacyNetworkKey(key)) continue;
                CheckBox check = new CheckBox
                {
                    Content = BottomIndicatorName(key), Tag = key,
                    IsChecked = configuredFavorites.Contains(key),
                    Padding = new Thickness(2, 3, 0, 3)
                };
                ListBoxItem row = new ListBoxItem { Content = check };
                check.Click += delegate { favoriteList.SelectedItem = row; };
                if (key == "music")
                {
                    int slot = favoriteList.Items.Count;
                    bool firstEnable = musicModule.IsChecked != true;
                    musicModule.Checked += delegate
                    {
                        if (firstEnable) check.IsChecked = true;
                        firstEnable = false;
                        if (!favoriteList.Items.Contains(row)) favoriteList.Items.Insert(Math.Min(slot, favoriteList.Items.Count), row);
                    };
                    musicModule.Unchecked += delegate
                    {
                        slot = favoriteList.Items.IndexOf(row);
                        favoriteList.Items.Remove(row);
                    };
                    if (musicModule.IsChecked != true) continue;
                }
                originalRows.Add(key);
                if (check.IsChecked == true) originalChecked.Add(key);
                favoriteList.Items.Add(row);
            }
            layout.Children.Add(favoriteList);
            WrapPanel favoriteActions = new WrapPanel { Margin = new Thickness(0, 0, 0, 9) };
            Button favoriteUp = ActionButton(UiLanguage.T("↑ Выше", "↑ Up"), false);
            favoriteUp.Click += delegate
            {
                int i = favoriteList.SelectedIndex;
                if (i < 1) return;
                object row = favoriteList.Items[i];
                favoriteList.Items.RemoveAt(i);
                favoriteList.Items.Insert(i - 1, row);
                favoriteList.SelectedIndex = i - 1;
                favoriteList.ScrollIntoView(row);
            };
            favoriteActions.Children.Add(favoriteUp);
            Button favoriteDown = ActionButton(UiLanguage.T("↓ Ниже", "↓ Down"), false);
            favoriteDown.Click += delegate
            {
                int i = favoriteList.SelectedIndex;
                if (i < 0 || i >= favoriteList.Items.Count - 1) return;
                object row = favoriteList.Items[i];
                favoriteList.Items.RemoveAt(i);
                favoriteList.Items.Insert(i + 1, row);
                favoriteList.SelectedIndex = i + 1;
                favoriteList.ScrollIntoView(row);
            };
            favoriteActions.Children.Add(favoriteDown);
            layout.Children.Add(favoriteActions);
            CheckBox weather = new CheckBox
            {
                Content = UiLanguage.T("Показывать погоду", "Show weather"), IsChecked = _config.ShowWeather,
                Foreground = WhiteBrush, Margin = new Thickness(0, 0, 0, 10)
            };
            layout.Children.Add(weather);
            CheckBox pomodoro = new CheckBox
            {
                Content = UiLanguage.T("Показывать таймер Помодоро", "Show Pomodoro timer"), IsChecked = _config.ShowPomodoro,
                Foreground = WhiteBrush, Margin = new Thickness(0, 0, 0, 11)
            };
            layout.Children.Add(pomodoro);
            CheckBox countdown = new CheckBox
            {
                Content = UiLanguage.T("Показывать обычный таймер", "Show countdown timer"), IsChecked = _config.ShowCountdownTimer != false,
                Foreground = WhiteBrush, Margin = new Thickness(0, 0, 0, 11)
            };
            layout.Children.Add(countdown);
            TextBlock sessionTitle = Text(UiLanguage.T("АНТИПРОСТОЙ", "KEEP AWAKE"), 11, AccentBrush);
            sessionTitle.FontWeight = FontWeights.SemiBold;
            sessionTitle.Margin = new Thickness(0, 7, 0, 10);
            layout.Children.Add(sessionTitle);
            CheckBox rdp = new CheckBox
            {
                Content = UiLanguage.T("Включить антипростой", "Enable keep awake"),
                Tag = "AntiIdleEnabled",
                IsChecked = _config.RdpKeepAwake, Foreground = WhiteBrush,
                Margin = new Thickness(0, 0, 0, 8)
            };
            layout.Children.Add(rdp);
            TextBlock idleScopeLabel = Text(UiLanguage.T("Где применять", "Scope"), 12, MutedBrush);
            layout.Children.Add(idleScopeLabel);
            ComboBox idleScope = new ComboBox { Tag = "AntiIdleScope", MinHeight = 33, Margin = new Thickness(0, 4, 0, 10) };
            foreach (string scope in new string[] { "rdp", "local", "both" })
            {
                ComboBoxItem item = new ComboBoxItem { Tag = scope, Content = AntiIdleScopeLabel(scope) };
                idleScope.Items.Add(item);
                if (scope == RdpKeepAwake.NormalizeScope(_config.AntiIdleScope)) idleScope.SelectedItem = item;
            }
            FluentUi.StyleComboBox(idleScope);
            System.Windows.Automation.AutomationProperties.SetLabeledBy(idleScope, idleScopeLabel);
            layout.Children.Add(idleScope);
            Grid idleParameters = new Grid { Margin = new Thickness(0, 0, 0, 9) };
            idleParameters.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            idleParameters.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            StackPanel idleKeyColumn = new StackPanel { Margin = new Thickness(0, 0, 5, 0) };
            StackPanel idleSecondsColumn = new StackPanel { Margin = new Thickness(5, 0, 0, 0) };
            TextBlock idleKeyLabel = Text(UiLanguage.T("Клавиша", "Key"), 12, MutedBrush);
            TextBlock idleSecondsLabel = Text(UiLanguage.T("Интервал бездействия", "Idle interval"), 12, MutedBrush);
            idleKeyLabel.TextWrapping = idleSecondsLabel.TextWrapping = TextWrapping.Wrap;
            ComboBox idleKey = new ComboBox { Tag = "AntiIdleKey", MinHeight = 33, Margin = new Thickness(0, 4, 0, 0) };
            for (int key = 13; key <= 24; key++)
            {
                string label = "F" + key + (key == RdpKeepAwake.DefaultKey ? UiLanguage.T(" (по умолчанию)", " (default)") : "");
                ComboBoxItem item = new ComboBoxItem { Tag = key, Content = label };
                idleKey.Items.Add(item);
                if (key == RdpKeepAwake.NormalizeKey(_config.AntiIdleKey)) idleKey.SelectedItem = item;
            }
            ComboBox idleSeconds = new ComboBox { Tag = "AntiIdleSeconds", MinHeight = 33, Margin = new Thickness(0, 4, 0, 0) };
            foreach (int seconds in RdpKeepAwake.AllowedSeconds)
            {
                ComboBoxItem item = new ComboBoxItem { Tag = seconds, Content = seconds + UiLanguage.T(" сек", " sec") };
                idleSeconds.Items.Add(item);
                if (seconds == RdpKeepAwake.NormalizeSeconds(_config.AntiIdleSeconds)) idleSeconds.SelectedItem = item;
            }
            FluentUi.StyleComboBox(idleKey);
            FluentUi.StyleComboBox(idleSeconds);
            System.Windows.Automation.AutomationProperties.SetLabeledBy(idleKey, idleKeyLabel);
            System.Windows.Automation.AutomationProperties.SetLabeledBy(idleSeconds, idleSecondsLabel);
            idleKeyColumn.Children.Add(idleKeyLabel); idleKeyColumn.Children.Add(idleKey);
            idleSecondsColumn.Children.Add(idleSecondsLabel); idleSecondsColumn.Children.Add(idleSeconds);
            Grid.SetColumn(idleSecondsColumn, 1);
            idleParameters.Children.Add(idleKeyColumn); idleParameters.Children.Add(idleSecondsColumn);
            layout.Children.Add(idleParameters);
            TextBlock rdpNote = Text(UiLanguage.T("Нажатие только при бездействии. Не переключает окна. Системные блокировки и политики остаются в силе.",
                "Sends input only when idle. Does not switch windows. System locks and policies remain in force."), 11, MutedBrush);
            rdpNote.TextWrapping = TextWrapping.Wrap;
            rdpNote.Margin = new Thickness(0, 0, 0, 10);
            layout.Children.Add(rdpNote);
            TextBlock cityLabel = Text(UiLanguage.T("Город", "City"), 12, MutedBrush);
            layout.Children.Add(cityLabel);
            TextBox city = new TextBox
            {
                Text = _config.WeatherCity ?? "", Height = 29,
                Padding = new Thickness(5, 3, 5, 3), Margin = new Thickness(0, 5, 0, 12)
            };
            System.Windows.Automation.AutomationProperties.SetLabeledBy(city, cityLabel);
            layout.Children.Add(city);
            layout.Children.Add(Text(UiLanguage.T("Источник прогноза:", "Forecast provider:"), 12, MutedBrush));
            ComboBox weatherProvider = new ComboBox { Height = 30, Margin = new Thickness(0, 5, 0, 8) };
            weatherProvider.Style = panelMode.Style;
            foreach (ResourceDictionary styles in panelMode.Resources.MergedDictionaries)
                weatherProvider.Resources.MergedDictionaries.Add(styles);
            weatherProvider.Items.Add(new ComboBoxItem { Content = UiLanguage.T("MET Norway — бесплатно, без ключа", "MET Norway — free, no API key"), Tag = "metno" });
            weatherProvider.Items.Add(new ComboBoxItem { Content = UiLanguage.T("Open-Meteo — бесплатно, без ключа", "Open-Meteo — free, no API key"), Tag = "openmeteo" });
            for (int i = 0; i < weatherProvider.Items.Count; i++)
            {
                if ((string)((ComboBoxItem)weatherProvider.Items[i]).Tag == _config.WeatherProvider)
                    weatherProvider.SelectedIndex = i;
            }
            if (weatherProvider.SelectedIndex < 0) weatherProvider.SelectedIndex = 0;
            layout.Children.Add(weatherProvider);
            CheckBox weatherHighlights = new CheckBox { Content = UiLanguage.T("Выделять значимые изменения погоды", "Highlight notable weather changes"),
                IsChecked = _config.WeatherHighlights != false, Foreground = WhiteBrush, Margin = new Thickness(0, 0, 0, 10) };
            weatherHighlights.Tag = "WeatherHighlights";
            layout.Children.Add(weatherHighlights);
            TextBlock providerNote = Text(UiLanguage.T("MET Norway и Open-Meteo не требуют API-ключа для личного некоммерческого использования. Данные имеют отдельную лицензию CC BY 4.0; источники и ссылки на лицензии указаны в окне прогноза. Для коммерческого использования Open-Meteo нужен соответствующий тариф.", "MET Norway and Open-Meteo do not require an API key for personal non-commercial use. Data is separately licensed under CC BY 4.0; sources and license links are in the forecast window. Commercial use of Open-Meteo requires an appropriate plan."), 11, MutedBrush);
            providerNote.TextWrapping = TextWrapping.Wrap;
            providerNote.Margin = new Thickness(0, 0, 0, 12);
            layout.Children.Add(providerNote);
            CheckBox tray = new CheckBox
            {
                Content = UiLanguage.T("При закрытии окна сворачивать в трей", "Minimize to tray when closing the window"), IsChecked = _config.CloseToTrayEnabled,
                Foreground = WhiteBrush, Margin = new Thickness(0, 0, 0, 12)
            };
            layout.Children.Add(tray);
            TextBlock startupTitle = Text(UiLanguage.T("ЗАПУСК WINDOWS", "WINDOWS STARTUP"), 11, AccentBrush);
            startupTitle.FontWeight = FontWeights.SemiBold;
            startupTitle.Margin = new Thickness(0, 5, 0, 10);
            layout.Children.Add(startupTitle);
            CheckBox launchAtLogin = new CheckBox
            {
                Content = UiLanguage.T("Запускать AppShelf при входе в Windows", "Start AppShelf when signing in to Windows"),
                IsChecked = startupState.Enabled,
                Foreground = WhiteBrush, Margin = new Thickness(0, 0, 0, 9)
            };
            layout.Children.Add(launchAtLogin);
            CheckBox launchHidden = new CheckBox
            {
                Content = UiLanguage.T("При автозапуске сразу скрывать в трей", "Start minimized to tray"),
                IsChecked = startupState.InTray, IsEnabled = startupState.Enabled,
                Foreground = WhiteBrush, Margin = new Thickness(16, 0, 0, 8)
            };
            launchAtLogin.Checked += delegate { launchHidden.IsEnabled = true; };
            launchAtLogin.Unchecked += delegate { launchHidden.IsEnabled = false; };
            layout.Children.Add(launchHidden);
            TextBlock startupNote = Text(
                UiLanguage.T("Автозапуск действует для текущего пользователя Windows и привязан к расположению EXE. ", "Startup applies to the current Windows user and depends on the EXE location. ") +
                UiLanguage.T("После перемещения программы нажми «Сохранить», чтобы обновить путь.", "After moving the program, click Save to update the path."),
                11, MutedBrush);
            startupNote.TextWrapping = TextWrapping.Wrap;
            startupNote.Margin = new Thickness(0, 0, 0, 13);
            layout.Children.Add(startupNote);

            TextBlock soundsTitle = Text(UiLanguage.T("ЗВУКОВЫЕ УВЕДОМЛЕНИЯ", "NOTIFICATION SOUNDS"), 11, AccentBrush);
            soundsTitle.FontWeight = FontWeights.SemiBold;
            soundsTitle.Margin = new Thickness(0, 0, 0, 10);
            layout.Children.Add(soundsTitle);
            CheckBox sounds = new CheckBox
            {
                Content = UiLanguage.T("Включить звуки AppShelf", "Enable AppShelf sounds"),
                IsChecked = _config.SoundsEnabled != false,
                Foreground = WhiteBrush, Margin = new Thickness(0, 0, 0, 9)
            };
            layout.Children.Add(sounds);
            CheckBox pomodoroSound = new CheckBox
            {
                Content = UiLanguage.T("Звук окончания этапа Помодоро", "Pomodoro phase completion sound"),
                IsChecked = _config.PomodoroSoundEnabled != false,
                Foreground = WhiteBrush, Margin = new Thickness(16, 0, 0, 8),
                IsEnabled = sounds.IsChecked == true
            };
            CheckBox reminderSound = new CheckBox
            {
                Content = UiLanguage.T("Звук напоминаний", "Reminder sound"),
                IsChecked = _config.RemindersSoundEnabled == true,
                Foreground = WhiteBrush, Margin = new Thickness(16, 0, 0, 8),
                IsEnabled = sounds.IsChecked == true
            };
            CheckBox countdownSound = new CheckBox
            {
                Content = UiLanguage.T("Звук завершения обычного таймера", "Countdown completion sound"),
                IsChecked = _config.CountdownSoundEnabled != false,
                Foreground = WhiteBrush, Margin = new Thickness(16, 0, 0, 8),
                IsEnabled = sounds.IsChecked == true
            };
            sounds.Checked += delegate { pomodoroSound.IsEnabled = true; reminderSound.IsEnabled = true; countdownSound.IsEnabled = true; };
            sounds.Unchecked += delegate { pomodoroSound.IsEnabled = false; reminderSound.IsEnabled = false; countdownSound.IsEnabled = false; };
            Slider soundVolume = new Slider { Minimum = 0, Maximum = 100, TickFrequency = 5,
                IsSnapToTickEnabled = true, Value = NotificationAudio.NormalizeVolume(_config.NotificationSoundVolume),
                Tag = "NotificationSoundVolume", VerticalAlignment = VerticalAlignment.Center };
            TextBlock volumeValue = Text("", 12, WhiteBrush);
            volumeValue.VerticalAlignment = VerticalAlignment.Center;
            volumeValue.Text = ((int)soundVolume.Value) + "%";
            soundVolume.ValueChanged += delegate { volumeValue.Text = ((int)soundVolume.Value) + "%"; };
            System.Windows.Automation.AutomationProperties.SetName(soundVolume,
                UiLanguage.T("Громкость собственных звуков", "Custom sound volume"));
            string[] profileIds = { "system", "soft", "melody", "timer", "reminder", "none" };
            string[] profileNames = { UiLanguage.T("Системный", "System"), UiLanguage.T("Мягкий", "Soft"),
                UiLanguage.T("Мелодичный", "Melodic"), UiLanguage.T("Таймер", "Timer"),
                UiLanguage.T("Напоминание", "Reminder"), UiLanguage.T("Без звука", "No sound") };
            Func<CheckBox, NotificationKind, string, string, ComboBox> addSoundProfile =
                delegate(CheckBox enabled, NotificationKind kind, string saved, string tag)
            {
                layout.Children.Add(enabled);
                Grid row = new Grid { Margin = new Thickness(32, 0, 0, 10) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                ComboBox selector = new ComboBox { Tag = tag, MinHeight = 32,
                    Margin = new Thickness(0, 0, 8, 0) };
                for (int i = 0; i < profileIds.Length; i++)
                {
                    selector.Items.Add(new ComboBoxItem { Tag = profileIds[i], Content = profileNames[i] });
                    if (profileIds[i] == NotificationAudio.NormalizeProfile(saved)) selector.SelectedIndex = i;
                }
                FluentUi.StyleComboBox(selector);
                System.Windows.Automation.AutomationProperties.SetName(selector,
                    UiLanguage.T("Профиль: ", "Profile: ") + Convert.ToString(enabled.Content));
                Button preview = ActionButton(UiLanguage.T("Прослушать", "Preview"), false);
                preview.Tag = tag + "Preview"; preview.MinHeight = 32; preview.Margin = new Thickness(0);
                preview.ToolTip = UiLanguage.T("Прослушать выбранный звук без сохранения. При Mute звук не воспроизводится.",
                    "Preview the selected sound without saving. Muted mode suppresses playback.");
                Action refreshAudioRow = delegate
                {
                    selector.IsEnabled = sounds.IsChecked == true && enabled.IsChecked == true;
                    ComboBoxItem selected = selector.SelectedItem as ComboBoxItem;
                    preview.IsEnabled = selector.IsEnabled && selected != null &&
                        (string)selected.Tag != "none" && ((string)selected.Tag == "system" || soundVolume.Value > 0);
                };
                sounds.Checked += delegate { refreshAudioRow(); };
                sounds.Unchecked += delegate { refreshAudioRow(); };
                enabled.Checked += delegate { refreshAudioRow(); };
                enabled.Unchecked += delegate { refreshAudioRow(); };
                selector.SelectionChanged += delegate { refreshAudioRow(); };
                soundVolume.ValueChanged += delegate { refreshAudioRow(); };
                preview.Click += delegate
                {
                    if (_notificationsMuted || !preview.IsEnabled || selector.SelectedItem == null) return;
                    NotificationAudio.PreviewProfile(kind, (string)((ComboBoxItem)selector.SelectedItem).Tag,
                        (int)soundVolume.Value);
                };
                refreshAudioRow();
                Grid.SetColumn(preview, 1); row.Children.Add(selector); row.Children.Add(preview);
                layout.Children.Add(row);
                return selector;
            };
            ComboBox pomodoroProfile = addSoundProfile(pomodoroSound, NotificationKind.Pomodoro,
                _config.PomodoroSoundProfile, "PomodoroSoundProfile");
            ComboBox reminderProfile = addSoundProfile(reminderSound, NotificationKind.Reminder,
                _config.ReminderSoundProfile, "ReminderSoundProfile");
            ComboBox countdownProfile = addSoundProfile(countdownSound, NotificationKind.Countdown,
                _config.CountdownSoundProfile, "CountdownSoundProfile");
            TextBlock volumeLabel = Text(UiLanguage.T("Громкость собственных звуков", "Custom sound volume"), 12, MutedBrush);
            volumeLabel.Margin = new Thickness(16, 0, 0, 3); layout.Children.Add(volumeLabel);
            Grid volumeRow = new Grid { Margin = new Thickness(16, 0, 0, 8), Height = 30 };
            volumeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            volumeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
            Grid.SetColumn(volumeValue, 1); volumeRow.Children.Add(soundVolume); volumeRow.Children.Add(volumeValue);
            layout.Children.Add(volumeRow);
            soundVolume.IsEnabled = sounds.IsChecked == true;
            sounds.Checked += delegate { soundVolume.IsEnabled = true; };
            sounds.Unchecked += delegate { soundVolume.IsEnabled = false; NotificationAudio.CancelPendingPreview(); };
            dialog.Closed += delegate { NotificationAudio.CancelPendingPreview(); };
            TextBlock soundNote = Text(
                UiLanguage.T("Громкость влияет только на собственные звуки AppShelf. Системные звуки и звук уведомлений в трее зависят от настроек Windows. Уже начавшийся короткий сигнал может доиграть.", "Volume affects AppShelf custom sounds only. System sounds and tray notification sounds depend on Windows settings. A short sound already playing may finish."),
                11, MutedBrush);
            soundNote.TextWrapping = TextWrapping.Wrap;
            soundNote.Margin = new Thickness(0, 0, 0, 16);
            layout.Children.Add(soundNote);
            TextBlock note = Text(UiLanguage.T("Ctrl+Alt+Space — показать/скрыть окно. Крестик и Alt+F4 действуют согласно настройке сворачивания в трей. Команда «Выход» в трее всегда завершает AppShelf.", "Ctrl+Alt+Space — show or hide the window. Close and Alt+F4 follow the minimize-to-tray setting. Exit in the tray always closes AppShelf."), 11, MutedBrush);
            note.TextWrapping = TextWrapping.Wrap;
            layout.Children.Add(note);
            CheckBox groupingSetting = new CheckBox
            {
                Content = UiLanguage.T("Группировка приложений", "Group applications"), IsChecked = _config.GroupingEnabled,
                Foreground = WhiteBrush, Margin = new Thickness(0, 0, 0, 9)
            };
            TextBlock tileSettingLabel = Text(UiLanguage.T("Режим плиток:", "Tile mode:"), 12, MutedBrush);
            ComboBox tileSetting = new ComboBox { MinHeight = 33, Margin = new Thickness(0, 4, 0, 10) };
            tileSetting.Items.Add(new ComboBoxItem { Content = UiLanguage.T("Компактный", "Compact"), Tag = "compact" });
            tileSetting.Items.Add(new ComboBoxItem { Content = UiLanguage.T("Обычный", "Standard"), Tag = "normal" });
            tileSetting.Items.Add(new ComboBoxItem { Content = UiLanguage.T("Обычный с подписями", "Standard with labels"), Tag = "labeled" });
            string activeTileMode = CurrentTileDisplayMode();
            tileSetting.SelectedIndex = activeTileMode == "compact" ? 0 : activeTileMode == "normal" ? 1 : 2;
            tileSetting.Style = panelMode.Style;
            foreach (ResourceDictionary styles in panelMode.Resources.MergedDictionaries)
                tileSetting.Resources.MergedDictionaries.Add(styles);
            TextBlock tileScaleLabel = Text(UiLanguage.T("Размер плиток:", "Tile size:"), 12, MutedBrush);
            tileScaleLabel.Margin = new Thickness(0, 0, 0, 2);
            Grid tileScaleRow = new Grid { Height = 27, Margin = new Thickness(0, 0, 0, 9) };
            tileScaleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            tileScaleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
            Slider tileScaleSlider = new Slider
            {
                Minimum = 75, Maximum = 125, TickFrequency = 5,
                IsSnapToTickEnabled = true,
                Value = FluentUi.NormalizeTileScale(_config.TileScalePercent),
                Height = 26, Margin = new Thickness(3, 0, 11, 0)
            };
            FluentUi.StyleGroupOpacitySlider(tileScaleSlider);
            tileScaleRow.Children.Add(tileScaleSlider);
            TextBlock tileScaleValue = Text(FluentUi.NormalizeTileScale(_config.TileScalePercent)
                + "%", 12, WhiteBrush);
            tileScaleValue.TextAlignment = TextAlignment.Right;
            Grid.SetColumn(tileScaleValue, 1);
            tileScaleRow.Children.Add(tileScaleValue);
            tileScaleSlider.ValueChanged += delegate
            {
                tileScaleValue.Text = FluentUi.NormalizeTileScale((int)Math.Round(tileScaleSlider.Value)) + "%";
            };
            TextBlock groupModeDescription = Text(UiLanguage.T("Свободное полотно — общая сетка групп и виджетов.", "Free canvas — shared grid for groups and widgets."), 12, MutedBrush);
            groupModeDescription.TextWrapping = TextWrapping.Wrap;
            groupModeDescription.Margin = new Thickness(0, 4, 0, 10);
            TextBlock canvasStepLabel = Text(UiLanguage.T("Шаг сетки:", "Grid spacing:"), 12, MutedBrush);
            ComboBox canvasStepSetting = new ComboBox { MinHeight = 33, Margin = new Thickness(0, 4, 0, 10),
                Style = tileSetting.Style };
            foreach (ResourceDictionary styles in tileSetting.Resources.MergedDictionaries)
                canvasStepSetting.Resources.MergedDictionaries.Add(styles);
            foreach (int step in new[] { 10, 20, 30, 40 })
                canvasStepSetting.Items.Add(new ComboBoxItem { Content = step + " DIP", Tag = step,
                    IsSelected = step == FreeCanvasLayout.NormalizeStep(_config.CanvasGridStep) });
            TextBlock canvasViewportLabel = Text(UiLanguage.T("При уменьшении окна:", "When shrinking the window:"), 12, MutedBrush);
            ComboBox canvasViewportSetting = new ComboBox { MinHeight = 33, Margin = new Thickness(0, 4, 0, 10),
                Style = tileSetting.Style };
            foreach (ResourceDictionary styles in tileSetting.Resources.MergedDictionaries)
                canvasViewportSetting.Resources.MergedDictionaries.Add(styles);
            string viewportMode = FreeCanvasLayout.NormalizeViewportMode(_config.CanvasViewportMode);
            string[] viewportKeys = { "adaptive", "scale", "collapse", "scroll" };
            string[] viewportTitles = { UiLanguage.T("Адаптивная расстановка", "Adaptive layout"), UiLanguage.T("Масштабирование (не ниже 75%)", "Scaling (minimum 75%)"), UiLanguage.T("Сворачивание групп", "Collapse groups"), UiLanguage.T("Прокрутка полотна", "Scroll canvas") };
            for (int i = 0; i < viewportKeys.Length; i++)
                canvasViewportSetting.Items.Add(new ComboBoxItem { Content = viewportTitles[i], Tag = viewportKeys[i], IsSelected = viewportMode == viewportKeys[i] });

            Action refreshGroupLayoutControls = delegate
            {
                Visibility visible = groupingSetting.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
                groupModeDescription.Visibility = canvasStepLabel.Visibility = canvasStepSetting.Visibility =
                    canvasViewportLabel.Visibility = canvasViewportSetting.Visibility = visible;
            };
            groupingSetting.Checked += delegate { refreshGroupLayoutControls(); };
            groupingSetting.Unchecked += delegate { refreshGroupLayoutControls(); };
            refreshGroupLayoutControls();

            TextBlock backgroundSettingLabel = Text(UiLanguage.T("Фон главного окна:", "Main window background:"), 12, MutedBrush);
            ComboBox backgroundSetting = new ComboBox { MinHeight = 33, Margin = new Thickness(0, 4, 0, 10) };
            backgroundSetting.Items.Add(new ComboBoxItem { Content = UiLanguage.T("Синие дуги", "Blue arcs"), Tag = "blue-arcs" });
            backgroundSetting.Items.Add(new ComboBoxItem { Content = UiLanguage.T("Графит", "Graphite"), Tag = "graphite" });
            foreach (string customPreset in CustomBackgroundStore.ListPresets())
                backgroundSetting.Items.Add(new ComboBoxItem
                {
                    Content = CustomBackgroundStore.DisplayName(customPreset),
                    Tag = customPreset
                });
            string activeBackgroundPreset = FluentUi.NormalizeMainBackground(_config.MainBackgroundPreset);
            backgroundSetting.SelectedIndex = 0;
            for (int option = 0; option < backgroundSetting.Items.Count; option++)
            {
                ComboBoxItem backgroundOption = backgroundSetting.Items[option] as ComboBoxItem;
                if (backgroundOption != null &&
                    String.Equals(backgroundOption.Tag as string, activeBackgroundPreset, StringComparison.Ordinal))
                {
                    backgroundSetting.SelectedIndex = option;
                    break;
                }
            }
            backgroundSetting.Style = panelMode.Style;
            foreach (ResourceDictionary styles in panelMode.Resources.MergedDictionaries)
                backgroundSetting.Resources.MergedDictionaries.Add(styles);
            // Match the subdued controls in the selected design B, scoped to this section.
            foreach (ComboBox field in new ComboBox[] { tileSetting, backgroundSetting })
            {
                field.Background = FluentUi.Brush("#101A2A");
                field.BorderBrush = FluentUi.Brush("#34465F");
                field.FontWeight = FontWeights.Normal;
            }
            // Imported images are kept outside the EXE. Until Save succeeds, all
            // additions/deletions are staged so Cancel cannot change the library.
            List<string> addedBackgrounds = new List<string>();
            List<string> removedBackgrounds = new List<string>();
            StackPanel backgroundActions = new StackPanel
            {
                Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10)
            };
            ComboBox importChoice = WallpaperImportChoice();
            importChoice.Margin = new Thickness(0, 4, 0, 10);
            Button addBackgroundButton = ActionButton(UiLanguage.T("Добавить фон…", "Add background…"), false);
            Button removeBackgroundButton = ActionButton(UiLanguage.T("Удалить фон", "Remove background"), false);
            addBackgroundButton.IsEnabled = _canSave;
            removeBackgroundButton.IsEnabled = _canSave &&
                CustomBackgroundStore.IsCustomPreset(activeBackgroundPreset);
            removeBackgroundButton.Margin = new Thickness(9, 0, 0, 0);
            backgroundActions.Children.Add(addBackgroundButton);
            backgroundActions.Children.Add(removeBackgroundButton);
            Action refreshBackgroundActions = delegate
            {
                ComboBoxItem selected = backgroundSetting.SelectedItem as ComboBoxItem;
                removeBackgroundButton.IsEnabled = _canSave && selected != null &&
                    CustomBackgroundStore.IsCustomPreset(selected.Tag as string);
            };
            addBackgroundButton.Click += delegate
            {
                OpenFileDialog picker = new OpenFileDialog
                {
                    Title = UiLanguage.T("Добавить собственный фон AppShelf", "Add custom AppShelf background"),
                    Filter = UiLanguage.T("Изображения (*.jpg;*.jpeg;*.png)|*.jpg;*.jpeg;*.png", "Images (*.jpg;*.jpeg;*.png)|*.jpg;*.jpeg;*.png"),
                    Multiselect = false, CheckFileExists = true
                };
                if (picker.ShowDialog(dialog) != true) return;
                try
                {
                    string preset = CustomBackgroundStore.ImportWithResolution(picker.FileName, importChoice.SelectedIndex == 1);
                    addedBackgrounds.Add(preset);
                    ComboBoxItem choice = new ComboBoxItem
                    {
                        Content = CustomBackgroundStore.DisplayName(preset),
                        Tag = preset
                    };
                    backgroundSetting.Items.Add(choice);
                    backgroundSetting.SelectedItem = choice;
                    refreshBackgroundActions();
                }
                catch (Exception ex) { ShowError(UiLanguage.T("Не удалось добавить фон.", "Could not add background."), ex); }
            };
            removeBackgroundButton.Click += delegate
            {
                ComboBoxItem selected = backgroundSetting.SelectedItem as ComboBoxItem;
                if (selected == null) return;
                string preset = selected.Tag as string;
                if (!CustomBackgroundStore.IsCustomPreset(preset)) return;
                if (MessageBox.Show(dialog,
                    UiLanguage.T("Удалить пользовательский фон «", "Remove custom background «") + CustomBackgroundStore.DisplayName(preset) +
                    UiLanguage.T("»? Изменение вступит в силу после сохранения настроек.", "»? Changes take effect after saving settings."),
                    UiLanguage.T("AppShelf — удалить фон", "AppShelf — Remove background"), MessageBoxButton.YesNo,
                    MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                if (addedBackgrounds.Contains(preset))
                {
                    try
                    {
                        CustomBackgroundStore.Delete(preset);
                        addedBackgrounds.Remove(preset);
                    }
                    catch (Exception ex)
                    {
                        ShowError(UiLanguage.T("Не удалось удалить фон.", "Could not remove background."), ex);
                        return;
                    }
                }
                else removedBackgrounds.Add(preset);
                backgroundSetting.Items.Remove(selected);
                backgroundSetting.SelectedIndex = 0;
                refreshBackgroundActions();
            };
            backgroundSetting.SelectionChanged += delegate { refreshBackgroundActions(); };
            refreshBackgroundActions();

            StackPanel staticBackgroundFields = new StackPanel();
            staticBackgroundFields.Children.Add(backgroundSettingLabel);
            staticBackgroundFields.Children.Add(backgroundSetting);
            staticBackgroundFields.Children.Add(Text(UiLanguage.T("Разрешение при импорте", "Import resolution"), 12, MutedBrush));
            staticBackgroundFields.Children.Add(importChoice);
            staticBackgroundFields.Children.Add(backgroundActions);
            BackgroundRotationEditor rotationEditor = new BackgroundRotationEditor(this, dialog,
                staticBackgroundFields, _config.BackgroundRotation);

            TextBlock panelOpacityLabel = Text(UiLanguage.T("Непрозрачность панелей, поиска, кнопок и виджетов:", "Panel, search, button and widget opacity:"), 12, MutedBrush);
            panelOpacityLabel.Margin = new Thickness(0, 0, 0, 2);
            Grid panelOpacityRow = new Grid { Height = 27, Margin = new Thickness(0, 0, 0, 11) };
            panelOpacityRow.ColumnDefinitions.Add(
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            panelOpacityRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
            Slider panelOpacitySlider = new Slider
            {
                Name = "PanelOpacitySlider",
                Minimum = 0, Maximum = 100, TickFrequency = 1,
                IsSnapToTickEnabled = true,
                Value = NormalizeBottomPanelOpacity(_config.BottomPanelOpacity),
                Height = 26, Margin = new Thickness(3, 0, 11, 0)
            };
            FluentUi.StyleGroupOpacitySlider(panelOpacitySlider);
            panelOpacityRow.Children.Add(panelOpacitySlider);
            TextBlock panelOpacityValue = Text(
                NormalizeBottomPanelOpacity(_config.BottomPanelOpacity) + "%", 12, WhiteBrush);
            panelOpacityValue.TextAlignment = TextAlignment.Right;
            Grid.SetColumn(panelOpacityValue, 1);
            panelOpacityRow.Children.Add(panelOpacityValue);
            panelOpacitySlider.ValueChanged += delegate
            {
                int value = (int)Math.Round(panelOpacitySlider.Value);
                panelOpacityValue.Text = value + "%";
                if (dialog.IsVisible) ApplyPanelOpacity(value);
            };

            TextBlock groupOpacityLabel = Text(UiLanguage.T("Непрозрачность групп:", "Group opacity:"), 12, MutedBrush);
            groupOpacityLabel.Margin = new Thickness(0, 0, 0, 2);
            Grid opacityRow = new Grid { Height = 27, Margin = new Thickness(0, 0, 0, 6) };
            opacityRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            opacityRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
            Slider groupOpacitySlider = new Slider
            {
                Minimum = 50, Maximum = 100, TickFrequency = 1,
                IsSnapToTickEnabled = true, Value = FluentUi.NormalizeGroupOpacity(_config.GroupOpacity),
                Height = 26, Margin = new Thickness(3, 0, 11, 0)
            };
            FluentUi.StyleGroupOpacitySlider(groupOpacitySlider);
            opacityRow.Children.Add(groupOpacitySlider);
            TextBlock opacityValue = Text(
                FluentUi.NormalizeGroupOpacity(_config.GroupOpacity) + "%", 12, WhiteBrush);
            opacityValue.TextAlignment = TextAlignment.Right;
            Grid.SetColumn(opacityValue, 1);
            opacityRow.Children.Add(opacityValue);

            // Compact in-dialog preview: real application icons and the exact group
            // brushes. This remains visible even when Settings covers the main window.
            TextBlock previewCaption = Text(UiLanguage.T("Предпросмотр группы", "Group preview"), 11, MutedBrush);
            previewCaption.Margin = new Thickness(0, 4, 0, 5);
            Border previewBackdrop = new Border
            {
                Tag = "GroupOpacityPreviewBackdrop",
                Height = 104, CornerRadius = new CornerRadius(10),
                ClipToBounds = true, Padding = new Thickness(8),
                Margin = new Thickness(0, 0, 0, 9)
            };
            Border previewGroup = new Border
            {
                Tag = "GroupOpacityPreviewCard",
                CornerRadius = new CornerRadius(9),
                BorderThickness = new Thickness(1), Padding = new Thickness(8)
            };
            previewBackdrop.Child = previewGroup;
            StackPanel previewContents = new StackPanel();
            previewGroup.Child = previewContents;
            string sampleGroup = _config.Groups.Count > 0 ? _config.Groups[0] : UiLanguage.T("Приложения", "Applications");
            TextBlock previewTitle = Text(sampleGroup, 11, WhiteBrush);
            previewTitle.FontWeight = FontWeights.Medium;
            previewContents.Children.Add(previewTitle);
            StackPanel previewIcons = new StackPanel
            {
                Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0)
            };
            previewContents.Children.Add(previewIcons);
            int samples = 0;
            foreach (AppItem app in _config.Items)
            {
                if (samples >= 3) break;
                if (_config.Groups.Count > 0 &&
                    !String.Equals(app.Group ?? "", sampleGroup, StringComparison.OrdinalIgnoreCase))
                    continue;
                ImageSource appIcon = GetIcon(app.Path);
                if (appIcon == null) continue;
                Border sampleTile = new Border
                {
                    Width = 39, Height = 39, Margin = new Thickness(0, 0, 5, 0),
                    Background = TileBrush, BorderBrush = StrokeBrush,
                    BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7),
                    Child = new Image { Source = appIcon, Width = 30, Height = 30,
                        Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center }
                };
                previewIcons.Children.Add(sampleTile);
                samples++;
            }
            if (samples == 0)
                previewIcons.Children.Add(FluentUi.MenuGlyph("folder"));
            Action refreshTilePreview = delegate
            {
                double factor = FluentUi.NormalizeTileScale((int)Math.Round(tileScaleSlider.Value)) / 100.0;
                foreach (UIElement entry in previewIcons.Children)
                {
                    Border tile = entry as Border;
                    if (tile == null) continue;
                    tile.Width = Math.Round(39 * factor);
                    tile.Height = Math.Round(39 * factor);
                    Image img = tile.Child as Image;
                    if (img != null)
                    {
                        img.Width = Math.Round(30 * factor);
                        img.Height = Math.Round(30 * factor);
                    }
                }
            };
            tileScaleSlider.ValueChanged += delegate { refreshTilePreview(); };
            refreshTilePreview();

            // Also update the actual groups; no mock-only preview or settings writes.
            // Original appearance is restored on close, including Cancel/failed Save.
            Brush previousMainBackground = _mainBackgroundHost == null ? null : _mainBackgroundHost.Background;
            Action refreshGroupPreview = delegate
            {
                int opacity = FluentUi.NormalizeGroupOpacity((int)Math.Round(groupOpacitySlider.Value));
                opacityValue.Text = opacity + "%";
                ComboBoxItem selectedBackground = backgroundSetting.SelectedItem as ComboBoxItem;
                string preset = selectedBackground == null ? activeBackgroundPreset :
                    (string)selectedBackground.Tag;
                previewBackdrop.Background = BackgroundForDisplay(preset, 360, 104);
                previewGroup.Background = FluentUi.MainGroupBackground(preset, opacity);
                previewGroup.BorderBrush = FluentUi.MainGroupBorder(preset);
                if (!dialog.IsVisible) return;
                if (!rotationEditor.Automatic) ApplyMainBackground(preset);
                ApplyGroupAppearancePreview(preset, opacity);
            };
            rotationEditor.ModeChanged = refreshGroupPreview;
            groupOpacitySlider.ValueChanged += delegate { refreshGroupPreview(); };
            backgroundSetting.SelectionChanged += delegate { refreshGroupPreview(); };
            refreshGroupPreview();
            CheckBox topmostSetting = new CheckBox
            {
                Content = UiLanguage.T("Поверх остальных окон", "Always on top"), IsChecked = _config.AlwaysOnTop,
                Foreground = WhiteBrush, Margin = new Thickness(0, 0, 0, 5)
            };
            CheckBox collectionsSetting = new CheckBox
            {
                Content = UiLanguage.T("Подборки", "Collections"),
                IsChecked = _config.ShowCollections != false,
                Foreground = WhiteBrush, Margin = new Thickness(0, 0, 0, 10)
            };
            CheckBox workoutSetting = new CheckBox
            {
                Tag = "ShowWorkoutJournal",
                Content = UiLanguage.T("Дневник тренировок", "Workout Journal"),
                IsChecked = _config.ShowWorkoutJournal,
                Foreground = WhiteBrush, Margin = new Thickness(0, 0, 0, 5)
            };
            TextBlock workoutHint = Text(UiLanguage.T(
                "Обмен дневником настраивается в «Синхронизации». Обычные резервные копии AppShelf не включают дневник.",
                "Set up journal sync under Synchronization. Standard AppShelf backups exclude the journal."),
                12, MutedBrush);
            workoutHint.TextWrapping = TextWrapping.Wrap;
            workoutHint.Margin = new Thickness(27, 0, 0, 0);
            System.Windows.Automation.AutomationProperties.SetHelpText(workoutSetting, workoutHint.Text);
            CheckBox shoppingSetting = new CheckBox {
                Tag = "ShowShoppingLists",
                Content = UiLanguage.T("Списки", "Lists"),
                IsChecked = _config.ShowShoppingLists, Foreground = WhiteBrush,
                Margin = new Thickness(0, 10, 0, 5)
            };
            TextBlock moduleHint = Text(UiLanguage.T("При отключении модуля его данные сохраняются.",
                "Turning off a module keeps its data."), 12, MutedBrush);
            moduleHint.TextWrapping = TextWrapping.Wrap;
            moduleHint.Margin = new Thickness(0, 6, 0, 0);
            string pendingZipRestore = null;
            Button backupSettings = ActionButton(UiLanguage.T("Экспорт / импорт данных…", "Export / import data…"), false);
            backupSettings.HorizontalAlignment = HorizontalAlignment.Left;
            TextBlock languageLabel = Text(UiLanguage.T("Язык интерфейса", "Interface language"), 12, MutedBrush);
            ComboBox languageSetting = new ComboBox { Tag = "InterfaceLanguage", MinHeight = 34, Margin = new Thickness(0, 5, 0, 9) };
            foreach (string code in new string[] { UiLanguage.Russian, UiLanguage.English, UiLanguage.Automatic })
            {
                ComboBoxItem item = new ComboBoxItem { Tag = code, Content = code == UiLanguage.Russian ? UiLanguage.RussianName :
                    code == UiLanguage.English ? UiLanguage.EnglishName : UiLanguage.T("По языку Windows", "Use Windows language") };
                languageSetting.Items.Add(item);
                if (code == UiLanguage.Normalize(_config.InterfaceLanguage)) languageSetting.SelectedItem = item;
            }
            FluentUi.StyleComboBox(languageSetting);
            TextBlock languageHint = Text(UiLanguage.T("Новый язык применяется после полного выхода и повторного запуска AppShelf.",
                "The new language takes effect after exiting and restarting AppShelf."), 12, MutedBrush);
            languageHint.TextWrapping = TextWrapping.Wrap;

            List<UIElement> originalSettings = new List<UIElement>();
            foreach (UIElement control in layout.Children) originalSettings.Add(control);
            layout.Children.Clear();
            layout.Children.Add(settingsTitle);
            layout.Children.Add(settingsHint);
            StackPanel expandActions = new StackPanel { Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 0, 0, 10) };
            layout.Children.Add(expandActions);
            StackPanel accordionRows = new StackPanel();
            Border accordionFrame = new Border
            {
                Tag = "SettingsAccordionFrame",
                CornerRadius = new CornerRadius(13),
                BorderThickness = new Thickness(1),
                BorderBrush = FluentUi.Brush("#344A66"),
                Background = FluentUi.Brush("#111A29"),
                Padding = new Thickness(6),
                Child = accordionRows
            };
            layout.Children.Add(accordionFrame);
            Dictionary<string, Border> sections = new Dictionary<string, Border>(StringComparer.Ordinal);
            Dictionary<string, System.Windows.Shapes.Path> arrows =
                new Dictionary<string, System.Windows.Shapes.Path>(StringComparer.Ordinal);
            Dictionary<string, Border> headers = new Dictionary<string, Border>(StringComparer.Ordinal);
            LinearGradientBrush selectedHeading = new LinearGradientBrush(
                (Color)ColorConverter.ConvertFromString("#2B4162"),
                (Color)ColorConverter.ConvertFromString("#263A59"), 0);
            selectedHeading.Freeze();
            Action refreshNavigation = delegate { };
            Action refreshHeadings = delegate
            {
                refreshNavigation();
                foreach (KeyValuePair<string, Border> part in sections)
                    headers[part.Key].Background = part.Value.Visibility == Visibility.Visible
                        ? (Brush)selectedHeading : Brushes.Transparent;
            };
            // Old profiles used a separate main "panel" section. Keep the
            // user's last destination, now nested under "appearance".
            string savedSection = _config.SettingsLastSection;
            string destination = SettingsDestination(requestedSection ?? savedSection);
            string lastAppearance = destination == "appearance-panel" || destination == "appearance-background"
                ? destination : "appearance-tiles";
            string lastSection = destination == "appearance-panel" || destination == "appearance-background" ||
                destination == "appearance-tiles" ? "appearance" : destination;
            Action<string> toggleSection = delegate(string key)
            {
                bool expand = sections[key].Visibility != Visibility.Visible;
                foreach (KeyValuePair<string, Border> part in sections)
                {
                    part.Value.Visibility = Visibility.Collapsed;
                    SetSettingsArrow(arrows[part.Key], false);
                }
                if (expand)
                {
                    sections[key].Visibility = Visibility.Visible;
                    SetSettingsArrow(arrows[key], true);
                    lastSection = key;
                }
                refreshHeadings();
            };

            // A separate accordion inside "Appearance" keeps controls easy to
            // scan without restoring the old standalone main "Bottom panel".
            Dictionary<string, Border> appearanceBodies =
                new Dictionary<string, Border>(StringComparer.Ordinal);
            Dictionary<string, System.Windows.Shapes.Path> appearanceArrows =
                new Dictionary<string, System.Windows.Shapes.Path>(StringComparer.Ordinal);
            Dictionary<string, Border> appearanceHeaders =
                new Dictionary<string, Border>(StringComparer.Ordinal);
            LinearGradientBrush selectedSubheading = new LinearGradientBrush(
                (Color)ColorConverter.ConvertFromString("#223751"),
                (Color)ColorConverter.ConvertFromString("#1D314A"), 0);
            selectedSubheading.Freeze();
            Action refreshAppearanceHeadings = delegate
            {
                foreach (KeyValuePair<string, Border> part in appearanceBodies)
                    appearanceHeaders[part.Key].Background =
                        part.Value.Visibility == Visibility.Visible
                            ? (Brush)selectedSubheading : Brushes.Transparent;
            };
            Action<string> toggleAppearance = delegate(string key)
            {
                bool expand = appearanceBodies[key].Visibility != Visibility.Visible;
                foreach (KeyValuePair<string, Border> part in appearanceBodies)
                {
                    part.Value.Visibility = Visibility.Collapsed;
                    SetSettingsArrow(appearanceArrows[part.Key], false);
                }
                if (expand)
                {
                    appearanceBodies[key].Visibility = Visibility.Visible;
                    SetSettingsArrow(appearanceArrows[key], true);
                    lastAppearance = key;
                }
                refreshAppearanceHeadings();
            };
            StackPanel appearanceRows = new StackPanel();
            Border appearanceFrame = new Border
            {
                Tag = "SettingsAppearanceSubsectionsFrame",
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                BorderBrush = FluentUi.Brush("#344A66"),
                Background = FluentUi.Brush("#152135"),
                Padding = new Thickness(4),
                Child = appearanceRows
            };

            AddSettingsSection(appearanceRows, "appearance-tiles", UiLanguage.T("Плитки и группы", "Tiles and groups"),
                new List<UIElement> { groupingSetting, tileSettingLabel, tileSetting,
                    tileScaleLabel, tileScaleRow,
                    groupModeDescription, canvasStepLabel, canvasStepSetting, canvasViewportLabel, canvasViewportSetting,
                    groupOpacityLabel, opacityRow, previewCaption, previewBackdrop },
                appearanceBodies, appearanceArrows, appearanceHeaders, toggleAppearance);
            AddSettingsSection(appearanceRows, "appearance-background", UiLanguage.T("Фон главного окна", "Main window background"),
                new List<UIElement> { rotationEditor.View },
                appearanceBodies, appearanceArrows, appearanceHeaders, toggleAppearance);

            // The previous section title is redundant under the nested heading.
            // The same controls are moved, not recreated, to preserve handlers.
            List<UIElement> bottomPanelItems =
                SettingsRange(originalSettings, panelTitle, favoriteActions);
            bottomPanelItems.RemoveAt(0);
            bottomPanelItems.Add(panelOpacityLabel);
            bottomPanelItems.Add(panelOpacityRow);
            AddSettingsSection(appearanceRows, "appearance-panel", UiLanguage.T("Панели", "Panels"),
                bottomPanelItems, appearanceBodies, appearanceArrows,
                appearanceHeaders, toggleAppearance);

            appearanceBodies[lastAppearance].Visibility = Visibility.Visible;
            SetSettingsArrow(appearanceArrows[lastAppearance], true);
            refreshAppearanceHeadings();

            Button expandAll = ActionButton(UiLanguage.T("Развернуть всё", "Expand all"), false);
            expandAll.Click += delegate
            {
                foreach (KeyValuePair<string, Border> item in sections)
                {
                    item.Value.Visibility = Visibility.Visible;
                    SetSettingsArrow(arrows[item.Key], true);
                }
                foreach (KeyValuePair<string, Border> item in appearanceBodies)
                {
                    item.Value.Visibility = Visibility.Visible;
                    SetSettingsArrow(appearanceArrows[item.Key], true);
                }
                refreshHeadings();
                refreshAppearanceHeadings();
            };
            expandActions.Children.Add(expandAll);
            Button collapseAll = ActionButton(UiLanguage.T("Свернуть всё", "Collapse all"), false);
            collapseAll.Click += delegate
            {
                foreach (KeyValuePair<string, Border> item in sections)
                {
                    item.Value.Visibility = Visibility.Collapsed;
                    SetSettingsArrow(arrows[item.Key], false);
                }
                foreach (KeyValuePair<string, Border> item in appearanceBodies)
                {
                    item.Value.Visibility = Visibility.Collapsed;
                    SetSettingsArrow(appearanceArrows[item.Key], false);
                }
                refreshHeadings();
                refreshAppearanceHeadings();
            };
            expandActions.Children.Add(collapseAll);

            List<UIElement> windowsItems = SettingsRange(originalSettings, startupTitle, startupNote);
            windowsItems.AddRange(new UIElement[] { tray, topmostSetting, languageLabel, languageSetting, languageHint,
                AdvancedSettings(new UIElement[] { sessionTitle, rdp, idleScopeLabel, idleScope, idleParameters, rdpNote, note }, requestedSection == "windows") });
            AddSettingsSection(accordionRows, "windows", UiLanguage.T("Запуск и язык", "Startup and language"),
                windowsItems, sections, arrows, headers, toggleSection);
            AddSettingsSection(accordionRows, "appearance", UiLanguage.T("Внешний вид", "Appearance"),
                new List<UIElement> { appearanceFrame }, sections, arrows, headers, toggleSection);
            List<UIElement> weatherItems = new List<UIElement> { weather };
            weatherItems.AddRange(SettingsRange(originalSettings, cityLabel, weatherProvider));
            weatherItems.Add(AdvancedSettings(new UIElement[] { weatherHighlights, providerNote }, false));
            AddSettingsSection(accordionRows, "weather", UiLanguage.T("Погода", "Weather"),
                weatherItems, sections, arrows, headers, toggleSection);
            List<UIElement> soundItems = SettingsRange(originalSettings, soundsTitle, soundNote);
            soundItems.Remove(soundsTitle);
            soundItems.Remove(sounds);
            var quickTimes = ReminderQuickTime.Read(_config.ReminderQuickTimes);
            Button configureTimes = ActionButton(UiLanguage.T("Быстрый выбор времени напоминания…",
                "Reminder time shortcuts…"), false);
            configureTimes.Tag = "ReminderQuickTimes";
            configureTimes.HorizontalAlignment = HorizontalAlignment.Left;
            configureTimes.Click += delegate { ConfigureReminderTimes(dialog, quickTimes); };
            AddSettingsSection(accordionRows, "time", UiLanguage.T("Таймеры и напоминания", "Timers and reminders"),
                new UIElement[] { pomodoro, countdown, configureTimes, soundsTitle, sounds, AdvancedSettings(soundItems, false) },
                sections, arrows, headers, toggleSection);
            AddSettingsSection(accordionRows, "sync", UiLanguage.T("Синхронизация", "Synchronization"),
                new UIElement[] { SyncSettings(dialog) }, sections, arrows, headers, toggleSection);
            AddSettingsSection(accordionRows, "devices", UiLanguage.T("Связь с устройствами", "Device connections"),
                new UIElement[] { remoteMedia }, sections, arrows, headers, toggleSection);
            Button pluginSettings = ActionButton(UiLanguage.T("Управление плагинами…", "Manage plugins…"), true);
            pluginSettings.Click += delegate { ShowPluginManager(dialog); };
            pluginSettings.HorizontalAlignment = HorizontalAlignment.Left;
            pluginSettings.Margin = new Thickness(0, 14, 0, 0);
            AddSettingsSection(accordionRows, "collections", UiLanguage.T("Модули и плагины", "Modules and plugins"),
                new UIElement[] { collectionsSetting, workoutSetting, workoutHint, shoppingSetting, moduleHint, pluginSettings },
                sections, arrows, headers, toggleSection);

            WrapPanel updateActions = new WrapPanel();
            Button coreUpdates = ActionButton("AppShelf", false);
            coreUpdates.Click += delegate { ShowUpdateCenter(dialog, "core"); };
            Button pluginUpdates = ActionButton(UiLanguage.T("Плагины", "Plugins"), false);
            pluginUpdates.Click += delegate { ShowUpdateCenter(dialog, "plugins"); };
            updateActions.Children.Add(coreUpdates);
            updateActions.Children.Add(pluginUpdates);
            StackPanel automaticChecks = new StackPanel();
            Func<bool> unusedSnooze;
            Action<AppConfig> applyUpdateSettings = BuildUpdatePreferences(automaticChecks, null, out unusedSnooze);
            AddSettingsSection(accordionRows, "updates", UiLanguage.T("Обновления", "Updates"),
                new UIElement[] { updateActions, automaticChecks }, sections, arrows, headers, toggleSection);
            Func<bool> validateBackups;
            Func<AppConfig, bool> applyBackups;
            StackPanel automaticBackups = new StackPanel();
            automaticBackups.Children.Add(SettingsBackups(dialog, out validateBackups, out applyBackups));
            backupSettings.Click += delegate
            {
                AppConfig before = _config;
                ShowBackupMenuWindow(dialog, delegate(string filename)
                {
                    pendingZipRestore = filename;
                    dialog.DialogResult = false;
                });
                // The standalone backup dialog can save its own policy. Never
                // overwrite that explicit save with a stale Settings draft.
                if (pendingZipRestore == null && !SameBackupPolicy(before, _config))
                {
                    automaticBackups.Children.Clear();
                    automaticBackups.Children.Add(SettingsBackups(dialog, out validateBackups, out applyBackups));
                }
            };
            TextBlock backupHint = Text(UiLanguage.T("Восстановление из ZIP и перенос напоминаний. Дневник не входит в обычную резервную копию.",
                "ZIP restore and reminder transfer. The journal is excluded from the standard backup."), 12, MutedBrush);
            backupHint.TextWrapping = TextWrapping.Wrap;
            backupHint.Margin = new Thickness(0, 0, 0, 12);
            AddSettingsSection(accordionRows, "data", UiLanguage.T("Данные и резервные копии", "Data and backups"),
                new UIElement[] {
                    BackupSettingsCard(UiLanguage.T("По расписанию", "Scheduled backups"), automaticBackups),
                    BackupSettingsCard(UiLanguage.T("Экспорт и восстановление", "Export and restore"), backupHint, backupSettings)
                }, sections, arrows, headers, toggleSection);
            if (String.IsNullOrEmpty(lastSection) || !sections.ContainsKey(lastSection)) lastSection = "appearance";
            refreshNavigation = SettingsNavigation(settingsHost, settingsScroll, accordionRows,
                sections, headers, toggleSection, settingsTitle, settingsHint, expandAll, collapseAll);
            sections[lastSection].Visibility = Visibility.Visible;
            SetSettingsArrow(arrows[lastSection], true);
            refreshHeadings();

            StackPanel buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(22, 9, 13, 12)
            };
            DockPanel.SetDock(buttons, Dock.Bottom);
            settingsRoot.Children.Insert(0, buttons);
            Button ok = ActionButton(UiLanguage.T("Сохранить", "Save"), true);
            ok.IsDefault = true;
            ok.IsEnabled = _canSave;
            BackgroundRotationSettings pendingRotation = _config.BackgroundRotation;
            ok.Click += delegate
            {
                if (!rotationEditor.TryGet(out pendingRotation, false))
                {
                    if (sections["appearance"].Visibility != Visibility.Visible) toggleSection("appearance");
                    if (appearanceBodies["appearance-background"].Visibility != Visibility.Visible) toggleAppearance("appearance-background");
                    rotationEditor.FocusInvalid();
                    return;
                }
                if (!validateBackups())
                {
                    if (!sections["data"].IsVisible) toggleSection("data");
                    automaticBackups.BringIntoView();
                    return;
                }
                if (_config.ShowWorkoutJournal && workoutSetting.IsChecked != true)
                {
                    bool keepEditing = false;
                    CheckWorkoutDraft(dialog, ref keepEditing);
                    if (keepEditing) return;
                }
                dialog.DialogResult = true;
            };
            Button cancel = ActionButton(UiLanguage.T("Отмена", "Cancel"), false);
            cancel.IsCancel = true;
            cancel.Click += delegate { dialog.DialogResult = false; };
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            dialog.ContentRendered += delegate
            {
                if (headers[lastSection].IsVisible)
                    settingsScroll.ScrollToVerticalOffset(Math.Max(0, headers[lastSection].TranslatePoint(new Point(), layout).Y - 5));
            };
            BackgroundRotationSettings previousRotation = _config.BackgroundRotation;
            PauseBackgroundForSettings();
            bool backgroundSettingsCommitted = false;
            try
            {
            bool? savedSettings = dialog.ShowDialog();
            rotationEditor.Close();
            // The existing navigation preference holds the last Appearance
            // subsection too, without introducing another apps.json field.
            // "panel" remains the canonical value for the historical panel view.
            string selectedSettingsSection = lastSection == "appearance"
                ? lastAppearance == "appearance-panel" ? "panel"
                    : lastAppearance == "appearance-background" ? "appearance-background"
                    : "appearance"
                : lastSection;
            // A shortcut to sync should not change the normal landing page.
            if ((requestedSection == "sync" || savedSettings != true) && lastSection == "sync")
                selectedSettingsSection = savedSection;
            // Restore before applying the saved configuration; Cancel and failed saves
            // must never leave preview-only changes on the main window.
            if (_mainBackgroundHost != null)
                SetMainWallpaper(previousMainBackground);
            ApplyPanelOpacity(_config.BottomPanelOpacity);
            ApplyGroupAppearancePreview(_config.MainBackgroundPreset,
                FluentUi.NormalizeGroupOpacity(_config.GroupOpacity));
            bool backgroundsSaved = false;
            try
            {
            if (savedSettings == true && pendingZipRestore == null)
            {
                bool changedCity = !String.Equals(_config.WeatherCity, city.Text.Trim(), StringComparison.Ordinal);
                string selectedProvider = (string)((ComboBoxItem)weatherProvider.SelectedItem).Tag;
                bool changedProvider = _config.WeatherProvider != selectedProvider;
                string selectedIdleScope = RdpKeepAwake.NormalizeScope((string)((ComboBoxItem)idleScope.SelectedItem).Tag);
                int selectedIdleKey = RdpKeepAwake.NormalizeKey((int)((ComboBoxItem)idleKey.SelectedItem).Tag);
                int selectedIdleSeconds = RdpKeepAwake.NormalizeSeconds((int)((ComboBoxItem)idleSeconds.SelectedItem).Tag);
                bool idleEnabled = rdp.IsChecked == true;
                bool idleChanged = selectedIdleScope != RdpKeepAwake.NormalizeScope(_config.AntiIdleScope) ||
                    selectedIdleKey != RdpKeepAwake.NormalizeKey(_config.AntiIdleKey) ||
                    selectedIdleSeconds != RdpKeepAwake.NormalizeSeconds(_config.AntiIdleSeconds);
                if (idleEnabled && (!_config.RdpKeepAwake || idleChanged) &&
                    !ConfirmAntiIdle(selectedIdleScope, selectedIdleKey, selectedIdleSeconds))
                {
                    idleEnabled = _config.RdpKeepAwake;
                    selectedIdleScope = _config.AntiIdleScope;
                    selectedIdleKey = _config.AntiIdleKey;
                    selectedIdleSeconds = _config.AntiIdleSeconds;
                }
                AppConfig pending = _config.Copy();
                pending.WeatherProvider = selectedProvider;
                pending.WeatherHighlights = weatherHighlights.IsChecked == true ? (bool?)null : false;
                pending.BottomPanelMode = "compact";
                pending.BottomPanelFavorites = new List<string>();
                List<string> editedRows = new List<string>();
                foreach (ListBoxItem row in favoriteList.Items)
                {
                    CheckBox check = row.Content as CheckBox;
                    if (check == null) continue;
                    editedRows.Add((string)check.Tag);
                    if (check.IsChecked == true)
                        pending.BottomPanelFavorites.Add((string)check.Tag);
                }
                // Never turn an unrelated Save into an order reset. A visibility
                // change also needs a full order when migrating a favorites-only profile.
                bool editedIndicators = !System.Linq.Enumerable.SequenceEqual(originalRows, editedRows) ||
                    !System.Linq.Enumerable.SequenceEqual(originalChecked, pending.BottomPanelFavorites);
                if (editedIndicators)
                {
                    List<string> known = KnownBottomOrder(true);
                    if (_config.BottomIndicatorOrder != null)
                        foreach (string id in _config.BottomIndicatorOrder)
                            if (id.StartsWith("plugin:", StringComparison.Ordinal) && !known.Contains(id)) known.Add(id);
                    List<string> currentOrder = MergeBottomOrder(_config.BottomIndicatorOrder, known);
                    pending.BottomIndicatorOrder = ReplaceBottomSlots(currentOrder, editedRows);
                }
                // Keep hidden legacy selections in their original relative slots.
                List<string> legacyFavorites = BottomPanelFavorites(_config);
                for (int i = 0; i < legacyFavorites.Count; i++)
                    if (IsLegacyNetworkKey(legacyFavorites[i]))
                        pending.BottomPanelFavorites.Insert(Math.Min(i, pending.BottomPanelFavorites.Count), legacyFavorites[i]);
                if (!editedIndicators && _config.BottomPanelMode == "compact" && _config.BottomPanelFavorites != null)
                    pending.BottomPanelFavorites = legacyFavorites;
                applyUpdateSettings(pending);
                bool updatePolicyChanged = AutomaticPolicy(pending) != AutomaticPolicy(_config);
                bool backupPolicyChanged = applyBackups(pending);
                pending.MusicEnabled = musicModule.IsChecked == true;
                pending.ShowWeather = weather.IsChecked == true;
                pending.WeatherCity = city.Text.Trim();
                pending.CloseToTray = tray.IsChecked == true;
                pending.ShowPomodoro = pomodoro.IsChecked == true;
                pending.ShowCountdownTimer = countdown.IsChecked == true;
                pending.ShowCollections = collectionsSetting.IsChecked == true;
                pending.ShowWorkoutJournal = workoutSetting.IsChecked == true;
                pending.ShowShoppingLists = shoppingSetting.IsChecked == true;
                pending.RdpKeepAwake = idleEnabled;
                pending.AntiIdleScope = selectedIdleScope;
                pending.AntiIdleKey = selectedIdleKey;
                pending.AntiIdleSeconds = selectedIdleSeconds;
                pending.SettingsLastSection = selectedSettingsSection;
                pending.InterfaceLanguage = UiLanguage.Normalize((string)((ComboBoxItem)languageSetting.SelectedItem).Tag);
                pending.GroupingEnabled = groupingSetting.IsChecked == true;
                pending.CanvasViewportMode = (string)((ComboBoxItem)canvasViewportSetting.SelectedItem).Tag;
                int newCanvasStep = (int)((ComboBoxItem)canvasStepSetting.SelectedItem).Tag;
                int previousCanvasStep = FreeCanvasLayout.NormalizeStep(pending.CanvasGridStep);
                if (newCanvasStep != previousCanvasStep)
                {
                    foreach (var monitorLayout in pending.AllCanvasLayouts())
                        foreach (string key in new List<string>(monitorLayout.Keys))
                            monitorLayout[key] = FreeCanvasLayout.ConvertStep(monitorLayout[key], previousCanvasStep, newCanvasStep);
                    pending.CanvasGridStep = newCanvasStep;
                }
                pending.AlwaysOnTop = topmostSetting.IsChecked == true;
                pending.TileDisplayMode = (string)((ComboBoxItem)tileSetting.SelectedItem).Tag;
                pending.TileScalePercent = FluentUi.NormalizeTileScale((int)Math.Round(tileScaleSlider.Value));
                pending.MainBackgroundPreset = (string)((ComboBoxItem)backgroundSetting.SelectedItem).Tag;
                pending.KeepWallpaperResolution = importChoice.SelectedIndex == 1;
                pending.BackgroundRotation = pendingRotation;
                pending.GroupOpacity = FluentUi.NormalizeGroupOpacity((int)Math.Round(groupOpacitySlider.Value));
                pending.BottomPanelOpacity = NormalizeBottomPanelOpacity(
                    (int)Math.Round(panelOpacitySlider.Value));
                pending.Compact = pending.TileDisplayMode != "labeled";
                pending.SoundsEnabled = sounds.IsChecked == true;
                pending.PomodoroSoundEnabled = pomodoroSound.IsChecked == true;
                pending.RemindersSoundEnabled = reminderSound.IsChecked == true;
                pending.ReminderQuickTimes = quickTimes.ToArray();
                pending.CountdownSoundEnabled = countdownSound.IsChecked == true;
                pending.PomodoroSoundProfile = (string)((ComboBoxItem)pomodoroProfile.SelectedItem).Tag;
                pending.ReminderSoundProfile = (string)((ComboBoxItem)reminderProfile.SelectedItem).Tag;
                pending.CountdownSoundProfile = (string)((ComboBoxItem)countdownProfile.SelectedItem).Tag;
                pending.NotificationSoundVolume = (int)soundVolume.Value;
                // Registry and apps.json must not be left half-applied.
                string previousRunValue = null;
                bool attemptedRegistryChange = false;
                try
                {
                    WindowsStartup.State currentRun = WindowsStartup.Read();
                    previousRunValue = currentRun.RawValue;
                    bool enable = launchAtLogin.IsChecked == true;
                    bool hidden = launchHidden.IsChecked == true;
                    // Avoid touching HKCU Run when only unrelated settings were edited.
                    if (enable != currentRun.Enabled ||
                        (enable && (hidden != currentRun.InTray || !currentRun.PointsToCurrentExe)))
                    {
                        attemptedRegistryChange = true;
                        WindowsStartup.Apply(enable, hidden);
                    }
                }
                catch (Exception ex)
                {
                    if (attemptedRegistryChange)
                    {
                        try { WindowsStartup.WriteRaw(previousRunValue); }
                        catch (Exception rollbackError) { ConfigStore.Log(rollbackError); }
                    }
                    ShowError(UiLanguage.T("Не удалось настроить автозапуск Windows.", "Could not configure Windows startup."), ex);
                    return;
                }
                if (!SaveConfigChanges(pending))
                {
                    if (attemptedRegistryChange)
                    {
                        try { WindowsStartup.WriteRaw(previousRunValue); }
                        catch (Exception ex) { ShowError(UiLanguage.T("Не удалось восстановить прежний автозапуск Windows.", "Could not restore previous Windows startup settings."), ex); }
                    }
                    return;
                }
                backgroundsSaved = backgroundSettingsCommitted = true;
                if (updatePolicyChanged) AutomaticUpdatePolicyChanged();
                if (backupPolicyChanged)
                {
                    QueueAutomaticBackup();
                    MigrateLegacyExeIfPossible();
                }
                if (_weatherTimer != null) _weatherTimer.Interval = WeatherRefreshInterval();
                _groupMenuItem.IsChecked = _config.GroupingEnabled;
                _newGroupMenuItem.IsEnabled = _config.GroupingEnabled;
                _collectionsMenuItem.Visibility = _config.ShowCollections == false
                    ? Visibility.Collapsed : Visibility.Visible;
                if (_config.ShowCollections == false && _collectionsWindow != null)
                    _collectionsWindow.Close();
                _workoutMenuItem.Visibility = _config.ShowWorkoutJournal
                    ? Visibility.Visible : Visibility.Collapsed;
                if (!_config.ShowWorkoutJournal) CloseDisabledWorkoutJournal();
                _shoppingMenuItem.Visibility = _config.ShowShoppingLists ? Visibility.Visible : Visibility.Collapsed;
                UpdateShoppingSync(_config.ShowShoppingLists);
                if (!_config.ShowShoppingLists) CloseShoppingLists();
                _pinMenuItem.IsChecked = _config.AlwaysOnTop;
                ApplyMainTopmost();
                UpdateTileModeMenu();
                ApplyRestingBackground();
                ApplyPanelOpacity(_config.BottomPanelOpacity);
                RenderTiles();
                UpdateMonitorVisibility();
                ApplyMusicModule();
                UpdateCountdownAvailability();
                UpdatePomodoroUi();
                UpdateCountdownUi();
                UpdateRdpStatus();
                if (changedCity || changedProvider) ResetWeatherSnapshot();
                UpdateForecastWindow();
                if (changedCity || changedProvider || _config.ShowWeather != _weatherSettingsVisible || _config.ShowWeather)
                    RefreshWeather();
            }
            else if (pendingZipRestore == null && _canSave && !rotationEditor.HasDraftChanges &&
                _config.SettingsLastSection != selectedSettingsSection)
            {
                // A navigation preference is independent of edits cancelled in the dialog.
                AppConfig navigation = _config.Copy();
                navigation.SettingsLastSection = selectedSettingsSection;
                SaveConfigChanges(navigation, false);
            }
            }
            finally
            {
                // These files were copied before Save; roll them back on Cancel,
                // Save failure and early returns from the settings workflow.
                foreach (string preset in backgroundsSaved ? removedBackgrounds : addedBackgrounds)
                {
                    try { CustomBackgroundStore.Delete(preset); }
                    catch (Exception ex) { ConfigStore.Log(ex); }
                }
            }
            }
            finally
            {
                rotationEditor.Close();
                if (!backgroundSettingsCommitted && _mainBackgroundHost != null)
                    SetMainWallpaper(previousMainBackground);
                RestoreBackgroundAfterSettings(previousRotation, backgroundSettingsCommitted);
                RefreshWallpaperMonitor();
            }
            // Run only after the settings dialog and all preview cleanup have completed.
            if (pendingZipRestore != null) CompleteZipRestore(pendingZipRestore, this);
        }

        private bool SaveConfig()
        {
            return SaveConfigChanges(_config);
        }

        private bool SaveConfigChanges(AppConfig pending, bool reportError = true)
        {
            if (!_canSave) { if (reportError) ShowSaveDisabled(); return false; }
            try
            {
                // Revalidate on every settings write, not only when loading a profile.
                if (AppProfile.IsCustomDataDirectory && !String.IsNullOrWhiteSpace(pending.BackupDirectory))
                    BackupAutomation.ValidateRoot(pending.BackupDirectory);
                ConfigStore.Save(pending);
            }
            catch (Exception ex)
            {
                if (reportError) ShowError(UiLanguage.T("Не удалось сохранить настройки.", "Could not save settings."), ex);
                else ConfigStore.Log(ex);
                return false;
            }
            pending.ApplySavedItemCopies();
            if (_config != null && _config.SoundsEnabled != false && pending.SoundsEnabled == false)
                NotificationAudio.CancelPendingCustomSound();
            // The snapshot protects against reflow on entering fullscreen, not
            // against explicit choices. Only a successful settings save may drop it.
            if (_fullscreenCanvasSnapshot != null && _config != null &&
                (_config.GroupingEnabled != pending.GroupingEnabled ||
                 NormalizeGroupLayoutMode(_config.GroupLayoutMode) != NormalizeGroupLayoutMode(pending.GroupLayoutMode) ||
                 FreeCanvasLayout.NormalizeStep(_config.CanvasGridStep) != FreeCanvasLayout.NormalizeStep(pending.CanvasGridStep) ||
                 FreeCanvasLayout.NormalizeViewportMode(_config.CanvasViewportMode) != FreeCanvasLayout.NormalizeViewportMode(pending.CanvasViewportMode) ||
                 HasCanvasMonitorLayout(_config) != HasCanvasMonitorLayout(pending)))
                ClearFullscreenCanvasSnapshot();
            bool antiIdleChanged = _config == null ||
                _config.RdpKeepAwake != pending.RdpKeepAwake ||
                RdpKeepAwake.NormalizeScope(_config.AntiIdleScope) != RdpKeepAwake.NormalizeScope(pending.AntiIdleScope) ||
                RdpKeepAwake.NormalizeKey(_config.AntiIdleKey) != RdpKeepAwake.NormalizeKey(pending.AntiIdleKey) ||
                RdpKeepAwake.NormalizeSeconds(_config.AntiIdleSeconds) != RdpKeepAwake.NormalizeSeconds(pending.AntiIdleSeconds);
            _config = pending;
            if (antiIdleChanged) ResetAntiIdleTimer();
            return true;
        }

        private void ShowSaveDisabled()
        {
            MessageBox.Show(this,
                UiLanguage.T("Сохранение отключено из-за ошибки чтения apps.json.\n", "Saving is disabled due to an error reading apps.json.\n") +
                UiLanguage.T("Проверь файл в %APPDATA%\\AppShelf и перезапусти AppShelf.", "Check the file in %APPDATA%\\AppShelf and restart AppShelf."),
                "AppShelf", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        private void ShowError(string title, Exception error)
        {
            ConfigStore.Log(error);
            MessageBox.Show(this, title + "\n\n" + error.Message +
                UiLanguage.T("\n\nЖурнал: ", "\n\nLog: ") + ConfigStore.LogPath, "AppShelf", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // Window-scoped activation is deliberately independent of the Global
    // profile mutex. EnumWindows only enumerates the current desktop/session,
    // and the property includes the exact user/profile mutex identity.
    // No command line, file path, or other data is accepted from another process.
    internal static class ExistingInstanceActivation
    {
        private const string MessageName = "AppShelf.ActivateExistingWindow.v1";
        private static readonly uint ActivateMessage = RegisterWindowMessage(MessageName);
        private delegate bool EnumWindowCallback(IntPtr hwnd, IntPtr parameter);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetProp(IntPtr hwnd, string name, IntPtr value);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetProp(IntPtr hwnd, string name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr RemoveProp(IntPtr hwnd, string name);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowCallback callback, IntPtr parameter);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
        [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(uint processId);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessageTimeout(
            IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);

        internal static string PropertyName(string sid)
        {
            return "AppShelf.Activation." + AppProfile.MutexName(sid);
        }

        internal static void Attach(MainWindow window, string sid)
        {
            if (ActivateMessage == 0) return;
            string property = PropertyName(sid);
            Action register = delegate
            {
                IntPtr handle = new WindowInteropHelper(window).Handle;
                HwndSource source = HwndSource.FromHwnd(handle);
                if (source == null) return;
                source.AddHook(delegate(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
                {
                    if ((uint)msg != ActivateMessage || wParam != IntPtr.Zero || lParam != IntPtr.Zero)
                        return IntPtr.Zero;
                    if (window.Dispatcher.HasShutdownStarted || window.Dispatcher.HasShutdownFinished)
                        return IntPtr.Zero;
                    // A running window acknowledges only after activation.
                    // A deferred request can otherwise reopen the window after
                    // the user has already closed it back to the tray.
                    if (window.IsLoaded)
                        window.ActivateExistingInstance();
                    else
                        window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(window.ActivateExistingInstance));
                    handled = true;
                    return new IntPtr(1);
                });
                if (SetProp(handle, property, new IntPtr(1)))
                    window.Closed += delegate { RemoveProp(handle, property); };
            };
            if (new WindowInteropHelper(window).Handle != IntPtr.Zero) register();
            else window.SourceInitialized += delegate { register(); };
        }

        internal static bool TryActivate(string sid)
        {
            if (ActivateMessage == 0) return false;
            string property = PropertyName(sid);
            Stopwatch startupWait = Stopwatch.StartNew();
            do
            {
                IntPtr target = IntPtr.Zero;
                EnumWindows(delegate(IntPtr hwnd, IntPtr parameter)
                {
                    if (GetProp(hwnd, property) == IntPtr.Zero) return true;
                    target = hwnd;
                    return false;
                }, IntPtr.Zero);
                if (target != IntPtr.Zero)
                {
                    uint processId;
                    GetWindowThreadProcessId(target, out processId);
                    if (processId == 0) return false;
                    // A launch initiated by the foreground shell may transfer its
                    // activation permission to this specific running process.
                    AllowSetForegroundWindow(processId);
                    IntPtr result;
                    return SendMessageTimeout(target, ActivateMessage, IntPtr.Zero, IntPtr.Zero,
                        0x0003, 3000, out result) != IntPtr.Zero && result == new IntPtr(1);
                }
                Thread.Sleep(100);
            } while (startupWait.ElapsedMilliseconds < 5000);
            return false;
        }
    }

    public static class Program
    {
        private static int _renderThreadFailureReported;
        [STAThread]
        public static void Main()
        {
            // Keep the parameterless entry point: existing Windows startup and
            // process regression scenarios call Program.Main() directly.
            string[] commandLine = Environment.GetCommandLineArgs();
            try
            {
                string customData = AppProfile.ReadDataDirectory(commandLine);
                if (customData != null)
                {
                    AppProfile.Configure(customData);
                    ConfigStore.UseDataDirectory(AppProfile.DataDirectory);
                    System.IO.Directory.CreateDirectory(ConfigStore.DirectoryPath);
                    System.IO.Directory.CreateDirectory(ConfigStore.LocalDataDirectory);
                    commandLine = AppProfile.RemoveDataDirectoryArgument(commandLine);
                }
            }
            catch (Exception error)
            {
                MessageBox.Show(UiLanguage.T("Не удалось настроить каталог данных:\n", "Could not configure the data directory:\n") + error.Message,
                    "AppShelf", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            if (NativeToastTrialHost.IsInactiveActivation(commandLine)) return;
            if (commandLine.Length > 1 && commandLine[1] == "--apply-update")
            {
                string[] helperArgs = new string[commandLine.Length - 1];
                Array.Copy(commandLine, 1, helperArgs, 0, helperArgs.Length);
                try { AppUpdate.Apply(helperArgs); }
                catch (Exception error)
                {
                    ConfigStore.Log(error);
                    MessageBox.Show(UiLanguage.T("Установка обновления не выполнена:\n", "Update installation failed:\n") + error.Message +
                        UiLanguage.T("\n\nИсходный AppShelf.exe сохранён; подробности в ", "\n\nOriginal AppShelf.exe retained; details in ") + ConfigStore.LogPath,
                        UiLanguage.T("AppShelf — обновление", "AppShelf — Update"), MessageBoxButton.OK, MessageBoxImage.Error);
                }
                return;
            }
            // Global spans terminal sessions; the SID separates independent Windows profiles.
            // Fail closed, before even error logging can touch the user's data directory.
            Mutex instance = null;
            bool owned = false;
            try
            {
                string sid;
                using (WindowsIdentity identity = WindowsIdentity.GetCurrent()) sid = identity.User.Value;
                instance = new Mutex(false, AppProfile.MutexName(sid));
                try { owned = instance.WaitOne(0); }
                catch (AbandonedMutexException) { owned = true; }
                if (!owned)
                {
                    // Windows logon must not show an unnecessary duplicate-instance dialog.
                    if (WindowsStartup.IsTrayLaunch()) return;
                    if (ExistingInstanceActivation.TryActivate(sid)) return;
                    MessageBox.Show(UiLanguage.T("AppShelf уже запущен для этого пользователя. Откройте его через значок в трее ", "AppShelf is already running for this user. Open it from the tray icon ") +
                        UiLanguage.T("или проверьте другой сеанс Windows.", "or check another Windows session."), "AppShelf", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                RunApplication();
            }
            catch (Exception ex)
            {
                MessageBox.Show(UiLanguage.T("Не удалось запустить AppShelf:\n", "Could not start AppShelf:\n") + ex.Message, "AppShelf",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                try { if (owned) instance.ReleaseMutex(); }
                finally { if (instance != null) instance.Dispose(); }
            }
        }

        private static void RunApplication()
        {
            // Program.Main already owns the per-profile mutex. Select storage
            // only at the real application boundary; embedded test windows
            // retain their explicitly selected persistence backend.
            ReminderStore.SelectBackend(SqliteProfileReminderStore.ForStartup(ConfigStore.DirectoryPath));
            try { NetworkTls.Configure(); }
            catch (Exception ex) { ConfigStore.Log(new InvalidOperationException(UiLanguage.T("Ошибка настройки TLS", "TLS setup error"), ex)); }
            Application app = new Application();
            try { FluentUi.Install(app); }
            catch (Exception ex) { ConfigStore.Log(new InvalidOperationException(UiLanguage.T("Ошибка оформления AppShelf", "AppShelf appearance setup error"), ex)); }
            app.DispatcherUnhandledException += delegate(object sender,
                System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
            {
                COMException renderError = e.Exception as COMException;
                if (renderError != null && renderError.ErrorCode == unchecked((int)0x88980406))
                {
                    // WPF cannot reliably restore its render thread in-process.
                    // Repeated window messages used to produce repeated error
                    // dialogs and identical stacks after a laptop woke from sleep.
                    if (Interlocked.Exchange(ref _renderThreadFailureReported, 1) == 0)
                    {
                        ConfigStore.Log(e.Exception);
                        try
                        {
                            MessageBox.Show(UiLanguage.T("Сбой графического движка WPF. ", "WPF graphics engine failure. ") +
                                UiLanguage.T("AppShelf необходимо перезапустить.\n\n", "AppShelf must be restarted.\n\n") +
                                UiLanguage.T("Подробности: ", "Details: ") + ConfigStore.LogPath,
                                "AppShelf", MessageBoxButton.OK, MessageBoxImage.Error);
                        }
                        catch { }
                    }
                    e.Handled = true;
                    app.Shutdown(-1);
                    return;
                }
                ConfigStore.Log(e.Exception);
                MessageBox.Show(UiLanguage.T("Внутренняя ошибка AppShelf:\n", "Internal AppShelf error:\n") + e.Exception.Message +
                    UiLanguage.T("\nЖурнал: ", "\nLog: ") + ConfigStore.LogPath, "AppShelf",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                e.Handled = true;
            };
            NativeToastTrialHost trial = null;
            try
            {
                MainWindow window = new MainWindow(WindowsStartup.IsTrayLaunch(), true);
                using (WindowsIdentity identity = WindowsIdentity.GetCurrent()) ExistingInstanceActivation.Attach(window, identity.User.Value);
                if (!AppProfile.IsCustomDataDirectory &&
                    NativeToastTrialHost.UseNative(Environment.GetCommandLineArgs()))
                {
                    try
                    {
                        NativeNotificationSession session = null;
                        trial = new NativeToastTrialHost(delegate(string token) {
                            NativeNotificationSession current = Interlocked.CompareExchange(ref session, null, null);
                            return current != null && current.TryActivate(token);
                        }, !NativeToastTrialHost.IsTrial(Environment.GetCommandLineArgs()));
                        Interlocked.Exchange(ref session, window.AttachNativeNotifications(trial.Send));
                    }
                    catch (Exception error)
                    {
                        if (trial != null) { trial.Dispose(); trial = null; }
                        ConfigStore.Log(new InvalidOperationException("Native notification registration unavailable; using legacy transport.", error));
                    }
                }
                app.Run(window);
            }
            catch (Exception ex)
            {
                ConfigStore.Log(ex);
                MessageBox.Show(UiLanguage.T("Не удалось открыть AppShelf:\n", "Could not open AppShelf:\n") + ex.Message +
                    UiLanguage.T("\nЖурнал: ", "\nLog: ") + ConfigStore.LogPath, "AppShelf",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally { if (trial != null) trial.Dispose(); }
        }
    }
}
