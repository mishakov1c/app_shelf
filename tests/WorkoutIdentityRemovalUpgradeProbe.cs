// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using AppShelf;

public static partial class WorkoutJournalProbe
{
    private const string FirstLegacyWorkout = "22bbbf66-27a4-47cc-9c42-5d90182c1c41";
    private const string OtherLegacyWorkout = "22bbbf66-27a4-47cc-9c42-5d90182c1c42";

    private static string HostedUpgradeProfile(string path)
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted")
            throw new InvalidOperationException("The cross-version probe runs only in hosted CI.");
        var root = new DirectoryInfo(Path.GetFullPath(Environment.GetEnvironmentVariable("RUNNER_TEMP")));
        var profile = new DirectoryInfo(Path.GetFullPath(path));
        var parent = profile.Parent;
        Guid suffix;
        const string prefix = "AppShelf-Diary-Upgrade-";
        if (parent == null || parent.Parent == null ||
            !String.Equals(parent.Parent.FullName, root.FullName, StringComparison.OrdinalIgnoreCase) ||
            !String.Equals(profile.Name, "profile", StringComparison.Ordinal) ||
            !parent.Name.StartsWith(prefix, StringComparison.Ordinal) ||
            !Guid.TryParseExact(parent.Name.Substring(prefix.Length), "N", out suffix) || !parent.Exists ||
            (parent.Attributes & FileAttributes.ReparsePoint) != 0 ||
            (profile.Exists && (profile.Attributes & FileAttributes.ReparsePoint) != 0))
            throw new InvalidOperationException("Not the disposable diary-upgrade profile.");
        return profile.FullName;
    }

    private static void FixtureLegacyDiary(string legacySnapshot, string baseline)
    {
        Check(FileVersionInfo.GetVersionInfo(Host.Location).ProductVersion == baseline &&
            !File.Exists(FilePath) && !File.Exists(ConfigStore.FilePath), "exact published " + baseline + " starts with a disposable empty profile");
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
        const string fixture = @"{""schemaVersion"":1,""exercises"":[
            {""id"":""641aa356-c2d2-48c8-9e03-a726d9240881"",""name"":""Synthetic  row""},
            {""id"":""641aa356-c2d2-48c8-9e03-a726d9240882"",""name"":""Synthetic row""}],
            ""workouts"":[
            {""id"":""22bbbf66-27a4-47cc-9c42-5d90182c1c41"",""localDate"":""LOCAL-DAY"",""updatedAtUtc"":""LOCAL-DAYT07:00:00.000Z"",""restSeconds"":75,
             ""sessionFixture"":42,""entries"":[{""exerciseId"":""641aa356-c2d2-48c8-9e03-a726d9240881"",""nameAtTime"":""Synthetic  row"",
              ""entryFixture"":""keep-entry"",""sets"":[
                {""reps"":9,""weightGrams"":1000,""firstFixture"":""keep-first""},
                {""reps"":5,""weightGrams"":2500,""middleFixture"":""remove-middle""},
                {""reps"":4,""weightGrams"":4500,""lastFixture"":""keep-last""}]}]},
            {""id"":""22bbbf66-27a4-47cc-9c42-5d90182c1c42"",""localDate"":""LOCAL-DAY"",""updatedAtUtc"":""LOCAL-DAYT08:00:00.000Z"",""restSeconds"":90,
             ""entries"":[{""exerciseId"":""641aa356-c2d2-48c8-9e03-a726d9240882"",""nameAtTime"":""Synthetic row"",""sets"":[
                {""reps"":7,""weightGrams"":null}]}]}]}";
        File.WriteAllText(FilePath, fixture.Replace("LOCAL-DAY", DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), new UTF8Encoding(false));
        var config = new AppConfig {
            ShowWorkoutJournal = true, InterfaceLanguage = "en-US", ShowWeather = false, ShowNetwork = false,
            MinimizeToTray = false, CloseToTray = false, RdpKeepAwake = false, AutoCheckCoreUpdates = false,
            AutoCheckUpdatesAtStartup = false, AutoCheckPluginUpdates = false, AutomaticBackupsEnabled = false,
            GroupOpacity = 69
        };
        typeof(AppConfig).GetField("MainGlass", Private).SetValue(config, true);
        typeof(AppConfig).GetField("MainGlassAlpha", Private).SetValue(config, 86);
        typeof(AppConfig).GetField("MainGlassRadius", Private).SetValue(config, 44);
        ConfigStore.Save(config);
        MainWindow main = Start();
        Window w = Open(main);
        Click(w, "HistoryTab");
        Check(((ListBox)w.FindName("HistoryList")).Items.Count == 2 && w.FindName("ExerciseCatalogButton") == null,
            "actual " + baseline + " opens both same-day legacy workouts");
        Click(History(w, "edit", "Synthetic  row"));
        Check(Cell(w, 0, 1).Text == "9" && Cell(w, 0, 2).Text == "5" && Cell(w, 0, 3).Text == "4" &&
            Cell(w, 0, 4).Text == "" && ((TextBox)w.FindName("RestEditor")).Text == "1:15",
            "legacy editor sees mixed recorded loads without flattening them");
        Cell(w, 0, 1).Text = "11";
        Click(w, "SaveButton");
        string written = File.ReadAllText(FilePath);
        Check(written.Contains(FirstLegacyWorkout) && written.Contains(OtherLegacyWorkout) &&
            written.Contains("\"reps\":11") && written.Contains("\"weightGrams\":2500") &&
            written.Contains("\"middleFixture\":\"remove-middle\"") && written.Contains("\"lastFixture\":\"keep-last\""),
            "real " + baseline + " save produced the nonempty profile and retained unknown set fields");
        Trace("copy actual legacy save before WPF teardown");
        byte[] persisted = File.ReadAllBytes(FilePath);
        File.Copy(FilePath, legacySnapshot, false);
        Check(File.ReadAllBytes(legacySnapshot).SequenceEqual(persisted), "byte-exact legacy upgrade input saved");
        // Run() shuts down the real Windows application. Do not pump an idle
        // frame after explicitly closing the main launcher and its hooks.
    }

    private static void ConfirmCombinedProgress(Window w, string total, string label)
    {
        Click(w, "ProgressTab");
        Panel bars = (Panel)w.FindName("ProgressBars");
        Check(((ComboBox)w.FindName("ProgressExercise")).Items.Count == 1 &&
            bars.Children.Count == 1 && Visual<TextBlock>(bars).Any(x => x.IsVisible && x.Text == total) &&
            ((ListBox)w.FindName("ProgressDetails")).Items.Count == 2, label);
    }

    private static void VerifyCombinedDiary(string legacySnapshot, string baseline)
    {
        byte[] previous = File.ReadAllBytes(legacySnapshot);
        string path = Path.GetDirectoryName(FilePath);
        string backup = Path.Combine(path, "before-exercise-aliases-v1.json");
        Check(previous.SequenceEqual(File.ReadAllBytes(FilePath)) && !File.Exists(backup),
            "candidate starts on exact legacy journal bytes with no prior alias or recovery copy");
        AppConfig config = Read();
        Check(config.ShowWorkoutJournal && config.GroupOpacity == 69,
            "candidate preserves ordinary " + baseline + " appearance and the diary opt-in");
        Check(typeof(AppConfig).GetField("MainGlass", Private) == null &&
            typeof(AppConfig).GetField("MainGlassAlpha", Private) == null &&
            typeof(AppConfig).GetField("MainGlassRadius", Private) == null,
            "retired material settings cannot affect the upgraded diary profile");
        MainWindow main = Start();
        Window w = Open(main);
        Click(w, "ProgressTab");
        Check(((ComboBox)w.FindName("ProgressExercise")).Items.Count == 2 &&
            previous.SequenceEqual(File.ReadAllBytes(FilePath)) && !File.Exists(backup),
            "same-name IDs remain separate until explicit choice; opening has no side effects");
        ConfirmCatalogLink(w, false);
        Check(previous.SequenceEqual(File.ReadAllBytes(FilePath)) && previous.SequenceEqual(File.ReadAllBytes(backup)),
            "explicit link records durable metadata and a verified byte-exact legacy backup");
        ConfirmCombinedProgress(w, "27", "linked identity combines both same-day contributions without merging their workouts");
        Click(w, "HistoryTab");
        Click(History(w, "edit", "Synthetic  row"));
        RemoveSetFromMenu(w, 0, 2);
        Check(Cell(w, 0, 1).Text == "11" && Cell(w, 0, 2).Text == "4" && Cell(w, 0, 3).Text == "" &&
            previous.SequenceEqual(File.ReadAllBytes(FilePath)), "removing the middle mixed-load set changes only the draft");
        Answer(delegate { Click(w, "CancelButton"); }, true);
        Click(w, "HistoryTab"); Click(History(w, "edit", "Synthetic  row"));
        Check(Cell(w, 0, 2).Text == "5" && previous.SequenceEqual(File.ReadAllBytes(FilePath)), "Cancel restores the same original set");
        RemoveSetFromMenu(w, 0, 2);
        Click(w, "SaveButton");
        string saved = File.ReadAllText(FilePath);
        Check(saved.Contains(FirstLegacyWorkout) && saved.Contains(OtherLegacyWorkout) &&
            saved.Contains("\"reps\":11") && saved.Contains("\"weightGrams\":1000") &&
            saved.Contains("\"reps\":4") && saved.Contains("\"weightGrams\":4500") &&
            saved.Contains("\"reps\":7") && saved.Contains("\"weightGrams\":null") &&
            !saved.Contains("middleFixture") && !saved.Contains("\"weightGrams\":2500") &&
            saved.Contains("keep-first") && saved.Contains("keep-last") && saved.Contains("keep-entry") &&
            saved.Contains("\"sessionFixture\":42") && saved.Contains("\"restSeconds\":75") &&
            saved.Contains("\"restSeconds\":90") && previous.SequenceEqual(File.ReadAllBytes(backup)) &&
            !File.Exists(Path.Combine(path, "cloud-v1.json")),
            "saving preserves workout IDs, rest, surviving mixed grams and matching unknown fields; no cloud writes");
        ConfirmCombinedProgress(w, "22", "completed edit recomputes linked progress; there are still two separate sessions for that day");
        Trace("close only the journal; reopen it from the running actual launcher");
        w.Close();
        w = Open(main);
        ConfirmCombinedProgress(w, "22", "reopening preserves the link, deletion and both same-day records with no resurrection");
        Check(File.ReadAllText(FilePath) == saved && previous.SequenceEqual(File.ReadAllBytes(backup)), "restart retains the same original recovery copy");
        // The common fixture runner shuts down both remaining windows.
    }

    private static void RunCombinedDiary(string phase, string baseline)
    {
        ru = false;
        string snapshot = Path.Combine(Directory.GetParent(Folder).FullName, "legacy-original-synthetic.json");
        if (phase == "--diary-upgrade-seed") FixtureLegacyDiary(snapshot, baseline);
        else if (phase == "--diary-upgrade-verify") VerifyCombinedDiary(snapshot, baseline);
        else throw new ArgumentOutOfRangeException("phase");
    }
}
