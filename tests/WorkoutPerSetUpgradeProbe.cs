// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AppShelf;

public static partial class WorkoutJournalProbe
{
    private static void WorkoutWeightShot(Window w, string label)
    {
        w.UpdateLayout();
        var content = (FrameworkElement)w.Content;
        int width = (int)Math.Ceiling(content.ActualWidth), height = (int)Math.Ceiling(content.ActualHeight);
        var visual = new DrawingVisual();
        using (DrawingContext dc = visual.RenderOpen())
            dc.DrawRectangle(new VisualBrush(content), null, new Rect(0, 0, width, height));
        var frame = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        frame.Render(visual);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(frame));
        using (var bytes = new MemoryStream())
        {
            png.Save(bytes);
            string b64 = Convert.ToBase64String(bytes.ToArray());
            for (int i = 0; i < b64.Length; i += 12000)
                Console.WriteLine("WORKOUT-WEIGHT-PNG-CHUNK " + label + " " + i + " " +
                    b64.Substring(i, Math.Min(12000, b64.Length - i)));
        }
    }

    private static void CheckPerSetAppearance(MainWindow main)
    {
        var config = Read();
        Check(config.MainBackgroundPreset == "blue-arcs" && config.BottomPanelOpacity == 79 &&
            typeof(AppConfig).GetField("MainGlass", Private) == null,
            "journal open/save retains previous wallpaper and independent panel tint settings");
        var host = (DockPanel)typeof(MainWindow).GetField("_mainBackgroundHost", Private).GetValue(main);
        Check(host.Effect == null && host.Opacity == 1, "workout window does not replace or blur the foreground");
    }

    private static void PerSetDefaults()
    {
        var config = new AppConfig { BottomPanelOpacity = 79, ShowWorkoutJournal = true, InterfaceLanguage = "en-US",
            ShowWeather = false, ShowNetwork = false, MinimizeToTray = false, CloseToTray = false,
            RdpKeepAwake = false, AutoCheckCoreUpdates = false, AutoCheckUpdatesAtStartup = false,
            AutoCheckPluginUpdates = false, AutomaticBackupsEnabled = false };
        ConfigStore.Save(config);
    }

    private static string PeerFolder { get { return Path.Combine(Path.GetDirectoryName(Folder), "events"); } }

    private static void ShareEvents(SyntheticCloud cloud)
    {
        Directory.CreateDirectory(PeerFolder);
        foreach (var item in cloud.Items)
        {
            string path = Path.Combine(PeerFolder, item.Key);
            if (File.Exists(path)) Check(File.ReadAllText(path) == item.Value, "peer keeps immutable event bytes");
            else File.WriteAllText(path, item.Value, new System.Text.UTF8Encoding(false));
        }
    }

    // The old peer and the new profile exchange only the immutable v1 events.
    // No journal, preferences, recovery copies or device-local queue are shared.
    private static void PerSetPeer(bool legacy)
    {
        ru = false;
        if (legacy)
        {
            Check(!File.Exists(FilePath), "old peer has no local journal before import");
            PerSetDefaults();
        }
        var cloud = new SyntheticCloud();
        foreach (string path in Directory.GetFiles(PeerFolder, "phw1-*.json"))
            cloud.Items.Add(Path.GetFileName(path), File.ReadAllText(path));
        Check(cloud.Items.Count == (legacy ? 3 : 4), "only expected immutable records are shared");
        MainWindow main = Start();
        cloud.Provide(main);
        Window w = Open(main);
        object editor = typeof(MainWindow).GetField("_workoutEditor", Private).GetValue(main);
        FieldInfo running = editor.GetType().GetField("running", Private);
        Action wait = delegate { PumpUntil(() => running.GetValue(editor) == null); w.UpdateLayout(); };
        wait();
        Click(w, "CloudTab");
        if (legacy) SetCloud(w, true, pinnedPeer: true);
        else Click(w, "CloudNow");
        wait();
        Check(cloud.Uploads == 0 && File.ReadAllText(FilePath).Contains("\"weightGrams\":12125"),
            "receiving or reopening a mixed-weight workout never publishes replacements");
        Click(w, "HistoryTab");
        Check(((ListBox)w.FindName("HistoryList")).Items.Count == 3, "same three workouts on both devices");
        Click(History(w, "edit", "Fixture Squat"));
        if (legacy)
        {
            Check(Cell(w, 0, 1).Text == "14" && Cell(w, 0, 6).Text == "",
                "old editor represents a mixed row without inventing a common load");
            Cell(w, 0, 1).Text = "13";
            Click(w, "SaveButton"); wait();
            Click(w, "CloudTab"); Click(w, "CloudNow"); wait();
            Check(cloud.Uploads == 1 && cloud.Items.Count == 4 &&
                cloud.Items.Values.Any(s => s.Contains("\"reps\":13") && s.Contains("\"weightGrams\":12125") &&
                    s.Contains("\"weightGrams\":8000") && s.Contains("\"weightGrams\":16000") && s.Contains("fixtureExtra")),
                "a reps-only edit by the previous public release preserves each weight and extension");
            ShareEvents(cloud);
        }
        else
        {
            Check(Cell(w, 0, 1).Text == "13" && Kg(w, 0, 1).Text == "8" && Kg(w, 0, 2).Text == "12.125" &&
                Kg(w, 0, 3).Text == "16" && Kg(w, 0, 4).Text == "" && Kg(w, 0, 5).Text == "" &&
                File.ReadAllText(FilePath).Contains("fixtureExtra") && cloud.Uploads == 0,
                "the new editor accepts the old peer's edit with every load, unloaded set and extension intact");
        }
        cloud.Entered.Close(); cloud.Proceed.Close();
    }

    private static void PerSetUpgrade(bool seed)
    {
        ru = false;
        string directory = Path.GetDirectoryName(FilePath);
        if (seed)
        {
            Check(!File.Exists(FilePath), "fresh isolated previous release workout");
            Directory.CreateDirectory(directory);
            const string fixture = @"{""schemaVersion"":1,""exercises"":[
                {""id"":""641aa356-c2d2-48c8-9e03-a726d9240881"",""name"":""Fixture Squat""},
                {""id"":""641aa356-c2d2-48c8-9e03-a726d9240882"",""name"":""Fixture Press""}],
                ""workouts"":[
                {""id"":""22bbbf66-27a4-47cc-9c42-5d90182c1c41"",""localDate"":""2026-02-01"",""updatedAtUtc"":""2026-02-01T07:00:00.000Z"",""restSeconds"":75,
                 ""entries"":[{""exerciseId"":""641aa356-c2d2-48c8-9e03-a726d9240881"",""nameAtTime"":""Fixture Squat"",""sets"":[
                    {""reps"":12,""weightGrams"":8000,""fixtureExtra"":""intact""},{""reps"":10,""weightGrams"":12000},
                    {""reps"":8,""weightGrams"":16000},{""reps"":5,""weightGrams"":null}]}]},
                {""id"":""22bbbf66-27a4-47cc-9c42-5d90182c1c42"",""localDate"":""2026-02-01"",""updatedAtUtc"":""2026-02-01T08:00:00.000Z"",
                 ""entries"":[{""exerciseId"":""641aa356-c2d2-48c8-9e03-a726d9240882"",""nameAtTime"":""Fixture Press"",""sets"":[
                    {""reps"":6,""weightGrams"":15000},{""reps"":3,""weightGrams"":20000}]}]}]}";
            File.WriteAllText(FilePath, fixture, new System.Text.UTF8Encoding(false));
            PerSetDefaults();
        }
        byte[] before = File.ReadAllBytes(FilePath);
        MainWindow main = Start();
        CheckPerSetAppearance(main);
        Window w = Open(main);
        Check(w.FindName("ExerciseCatalogButton") != null, "existing exercise catalog remains available");
        Click(w, "HistoryTab");
        var list = (ListBox)w.FindName("HistoryList");
        Check(list.Items.Count == 2 && !File.Exists(Path.Combine(directory, "cloud-v1.json")), "offline profile opens unchanged");
        Click(History(w, "edit", "Fixture Squat"));
        Check(File.ReadAllBytes(FilePath).SequenceEqual(before), "opening editor does not rewrite the previous release file");
        if (seed)
        {
            var common = Cell(w, 0, 5);
            Check(common.Text == "" && common.ToolTip.ToString().Contains("replaces all values"), "previous release shows explicit common-weight warning");
            WorkoutWeightShot(w, "old-editor");
            Cell(w, 0, 1).Text = "14"; Click(w, "SaveButton");
            string edited = File.ReadAllText(FilePath);
            Check(edited.Contains("\"weightGrams\":8000") && edited.Contains("\"weightGrams\":12000") &&
                edited.Contains("\"weightGrams\":16000") && edited.Contains("\"fixtureExtra\":\"intact\""),
                "previous release offline reps edit retains original mixed weights and additive unknown fields");
            Click(History(w, "edit", "Fixture Press"));
            Cell(w, 0, 4).Text = "6.25"; Click(w, "SaveButton");
            edited = File.ReadAllText(FilePath);
            Check(edited.Split(new[] { "\"weightGrams\":6250" }, StringSplitOptions.None).Length == 3 &&
                !edited.Contains("\"weightGrams\":15000") && !edited.Contains("\"weightGrams\":20000"),
                "previous release explicit common value intentionally replaces both loads on the other exercise");
        }
        else
        {
            Check(Cell(w, 0, 1).Text == "14" && Kg(w, 0, 1).Text == "8" &&
                Kg(w, 0, 2).Text == "12" && Kg(w, 0, 3).Text == "16" && Kg(w, 0, 4).Text == "",
                "all four previous weights open independently");
            Kg(w, 0, 2).Text = "12,125";
            Button add = Visual<Button>((Grid)w.FindName("Table")).Single(x => (x.Tag as string) == "workout-add-set-0");
            Click(add);
            Check(Kg(w, 0, 5).Text == "" && Cell(w, 0, 5).Text == "", "append from unloaded set carries no artificial weight");
            WorkoutWeightShot(w, "paired-fields");
            Cell(w, 0, 5).Text = "9";
            Click(w, "SaveButton");
            byte[] offline = File.ReadAllBytes(FilePath);
            string saved = System.Text.Encoding.UTF8.GetString(offline);
            string safety = Path.Combine(directory, "recovery", "before-set-weights-v1.json");
            Check(File.ReadAllBytes(safety).SequenceEqual(before),
                "first write retains the exact bytes produced by the previous beta");
            Check(saved.Contains("\"fixtureExtra\":\"intact\"") && saved.Contains("\"weightGrams\":12125") &&
                !saved.Contains("\"weightGrams\":12000") && saved.Contains("22bbbf66-27a4-47cc-9c42-5d90182c1c41") &&
                saved.Contains("\"exerciseId\":\"641aa356-c2d2-48c8-9e03-a726d9240881\""),
                "individual decimal weight edits preserve original IDs, unrelated fields and historical values");
            var cloud = new SyntheticCloud();
            cloud.Add(10, 83);
            object editor = typeof(MainWindow).GetField("_workoutEditor", Private).GetValue(main);
            cloud.Provide(editor);
            FieldInfo running = editor.GetType().GetField("running", Private);
            Click(w, "CloudTab"); SetCloud(w, true);
            PumpUntil(() => running.GetValue(editor) == null);
            Check(cloud.Uploads == 2 && cloud.Items.Values.Any(x => x.Contains("\"weightGrams\":12125") &&
                x.Contains("\"weightGrams\":8000") && x.Contains("\"weightGrams\":16000")),
                "same v1 immutable sync payload carries exact mixed grams");
            Click(w, "CloudNow"); PumpUntil(() => running.GetValue(editor) == null);
            Check(cloud.Uploads == 2 && File.ReadAllText(FilePath).Contains("\"fixtureExtra\":\"intact\"") &&
                File.ReadAllBytes(Directory.GetFiles(directory, "before-sync-*.json").Single()).SequenceEqual(offline),
                "roundtrip is idempotent and the pre-sync copy is exact");
            Click(w, "HistoryTab"); Click(History(w, "edit", "Fixture Squat"));
            Check(Kg(w, 0, 1).Text == "8" && Kg(w, 0, 2).Text == "12.125" && Kg(w, 0, 3).Text == "16" &&
                Kg(w, 0, 4).Text == "" && Kg(w, 0, 5).Text == "" && Cell(w, 0, 5).Text == "9",
                "mixed and unloaded sets remain exact after the v1 roundtrip");
            CheckPerSetAppearance(main);
            ShareEvents(cloud);
            cloud.Entered.Close(); cloud.Proceed.Close();
        }
    }
}
