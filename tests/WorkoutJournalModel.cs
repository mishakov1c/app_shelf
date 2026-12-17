// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace AppShelf.Workouts
{
    internal static class WorkoutJournalModel
    {
        private static readonly DateTime Day = new DateTime(2031, 7, 23);
        private static readonly DateTime Now = new DateTime(2031, 7, 22, 23, 45, 50, DateTimeKind.Utc);
        private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU"), En = CultureInfo.GetCultureInfo("en-US");
        private static int passed;

        private static void Check(bool test, string message)
        {
            if (!test) throw new Exception("FAIL " + message);
            Console.WriteLine("PASS " + message);
            passed++;
        }

        private static void Reject(Fault f, Action test, string title)
        {
            try { test(); }
            catch (Problem p) { Check(f == p.Fault, title + " (" + p.Fault + ")"); return; }
            throw new Exception("Unexpected success: " + title);
        }

        private static Draft Example()
        {
            Draft d = new Draft(Day);
            d.Rows[0].Name = "  Контроль A  ";
            d.Rows[0].Sets[0].Reps = "13";
            d.Rows[0].Sets[1].Reps = "17";
            d.Rows[0].Sets[0].Weight = d.Rows[0].Sets[1].Weight = "3,025";
            d.Rows[2].Name = "B & C <✓>";
            d.Rows[2].Sets[0].Reps = "19";
            return d;
        }

        private static Journal Save(Journal value, Draft d)
        {
            string id;
            return value.Save(d, Now, out id);
        }

        private static void Domain()
        {
            Journal empty = new Journal();
            Check(empty.Exercises.Count == 0 && empty.Workouts.Count == 0, "no built-in programs or workouts");
            Reject(Fault.Empty, () => Save(empty, new Draft(Day)), "blank session rejected");
            Draft d = Example();
            Journal first = Save(empty, d);
            Workout w = first.Workouts.Single();
            Check(empty.Workouts.Count == 0 && first.Exercises.Count == 2 && w.Entries.Count == 2,
                "copy on write; omit blank rows only");
            Check(w.Entries[0].NameAtTime == "Контроль A" && w.Entries[1].NameAtTime == "B & C <✓>",
                "manual names trimmed and kept in order");
            Check(w.LocalDate == "2031-07-23" && w.UpdatedAtUtc == "2031-07-22T23:45:50.000Z",
                "local calendar day is not shifted to UTC");
            Check(Rules.ValidId(w.Id) && w.Entries.All(e => Rules.ValidId(e.ExerciseId)), "canonical UUIDs");
            Check(w.Entries[0].Sets.Select(s => s.Reps).SequenceEqual(new [] { 13, 17 }) &&
                w.Entries[0].Sets.All(s => s.WeightGrams == 3025) && w.Entries[1].Sets[0].WeightGrams == null,
                "one value per set; omitted trailing cells and optional kg");
            string before = Encoding.UTF8.GetString(Wire.Encode(first));
            Draft copy = Draft.Repeat(first, Day.AddDays(1), Ru);
            Check(copy.Day == Day.AddDays(1) && copy.EditingId == null && first.Workouts.Count == 1,
                "repeat produces an unsaved draft for today");
            Check(copy.Rows[0].ExerciseId == w.Entries[0].ExerciseId && copy.Rows[0].Sets[0].Weight == "3,025" &&
                copy.Rows[0].Sets.Select(set => set.Reps).SequenceEqual(new [] { "13", "17", "" }) &&
                copy.Rows[1].Sets[0].Reps == "19" && copy.Rows[1].Sets[0].Weight == "", "repeat copies sets, kg and IDs");
            copy.Rows[0].Sets[0].Reps = "41"; copy.Rows[0].Sets[0].Weight = "3.5";
            copy.Rows[0].AppendSet(); copy.AddRow();
            Check(copy.Rows[0].Sets.Count == 4 && copy.Rows[0].Sets[3].Weight == "" &&
                copy.Rows[2].Sets.Count == 3 && copy.Rows[2].Blank(), "append is local and follows the immediately preceding blank weight");
            string id;
            Journal second = first.Save(copy, Now.AddMinutes(2), out id);
            Check(second.Exercises.Count == 2 && second.Workouts.Count == 2 && id != w.Id &&
                second.Find(id).Entries[0].ExerciseId == w.Entries[0].ExerciseId,
                "new workout ID and stable exercise ID on explicit save");
            Check(Encoding.UTF8.GetString(Wire.Encode(first)) == before &&
                !Object.ReferenceEquals(w.Entries[0].Sets, second.Find(id).Entries[0].Sets) &&
                !Object.ReferenceEquals(w.Entries[0].Sets[0], second.Find(id).Entries[0].Sets[0]),
                "deep copy does not mutate any source entry, set or weight");
            Draft edit = Draft.Edit(second.Find(id), En);
            Check(edit.Rows[0].Sets[0].Weight == "3.5" && edit.Day == Day.AddDays(1), "edit loads existing date and localized kg");
            edit.Day = Day; edit.Rows[0].Name = "контроль a"; edit.Rows[0].Sets[0].Reps = "43";
            string updated;
            Journal third = second.Save(edit, Now.AddHours(1), out updated);
            Check(updated == id && third.Exercises.Count == 2 && third.Workouts.Count == 2 &&
                third.Workouts.All(x => x.LocalDate == "2031-07-23") && third.History().First().Id == id &&
                third.Find(id).Entries[0].Sets[0].Reps == 43, "edit exact UUID; two sessions on one date");
            Draft renamed = Draft.Edit(third.Find(id), Ru);
            renamed.Rows[0].Name = "Новый вариант";
            Journal fourth = Save(third, renamed);
            Check(fourth.Find(id).Entries[0].ExerciseId != w.Entries[0].ExerciseId &&
                fourth.Find(w.Id).Entries[0].NameAtTime == "Контроль A", "renaming does not rewrite history");
            Journal removed = fourth.Delete(id);
            Check(removed.Workouts.Single().Id == w.Id && fourth.Workouts.Count == 2, "delete exact UUID only");
            Reject(Fault.Changed, () => removed.Delete(id), "stale delete rejected");
            Reject(Fault.Changed, () => Save(removed, renamed), "stale edit does not resurrect workout");
            Draft duplicate = Example();
            duplicate.Rows[2].Name = "КОНТРОЛЬ a";
            Journal repeatedExercise = Save(empty, duplicate);
            Check(repeatedExercise.Exercises.Count == 1 && repeatedExercise.Workouts[0].Entries.Count == 2,
                "repeated exercise, distinct loads, same catalog ID");
            Draft earlier = Example(); earlier.Day = Day.AddDays(-2); earlier.Rows[0].Sets[0].Weight = "1";
            Check(Draft.Repeat(first.Save(earlier, Now.AddDays(5), out id), Day, Ru).Rows[0].Sets[0].Weight == "3,025",
                "repeat uses most recent training day, not the last backdated edit");
            Journal exactTie = Save(empty, Example());
            exactTie.Workouts[0].Id = "99999999-0000-4000-8000-000000000001";
            var sameTime = new Workout { Id = "11111111-0000-4000-8000-000000000001",
                LocalDate = exactTie.Workouts[0].LocalDate, UpdatedAtUtc = exactTie.Workouts[0].UpdatedAtUtc };
            var entry = new Entry { ExerciseId = exactTie.Workouts[0].Entries[0].ExerciseId, NameAtTime = "Same time" };
            entry.Sets.Add(new SetResult { Reps = 42, WeightGrams = 333 });
            sameTime.Entries.Add(entry); exactTie.Workouts.Add(sameTime);
            Check(Draft.Repeat(exactTie, Day, En).Rows[0].Sets[0].Reps == "42", "exact timestamp ties pick the same ID independent of import order");
            exactTie.Workouts.Reverse();
            Check(Draft.Repeat(exactTie, Day, Ru).Rows[0].Sets[0].Weight == "0,333", "repeat tie-break is not locale or array order");
            Journal mixed = Save(empty, Example());
            mixed.Workouts[0].Entries[0].Sets[1].WeightGrams = null;
            Draft varied = Draft.Edit(mixed.Workouts[0], Ru);
            Check(Save(mixed, varied).Workouts[0].Entries[0].Sets[1].WeightGrams == null,
                "preserve foreign mixed weights when editing unrelated cells");
            varied.Rows[0].Sets[2].Reps = "23";
            varied.Rows[0].Sets[2].Weight = "8";
            varied.Rows[0].AppendSet();
            Check(varied.Rows[0].Sets[3].Weight == "8" && varied.Rows[0].Sets[3].Carried, "append copies only immediately preceding weight");
            Check(Save(mixed, varied).Workouts[0].Entries[0].Sets.Count == 3, "an unfilled inherited set does not enter the journal");
            varied.Rows[0].Sets[3].Reps = "29";
            varied.Rows[0].Sets[0].Weight = "6.25";
            Check(Save(mixed, varied).Workouts[0].Entries[0].Sets.Select(x => x.WeightGrams)
                .SequenceEqual(new int?[] { 6250, null, 8000, 8000 }), "editing one set cannot flatten other weights");
        }

        private static void SetRemoval()
        {
            Draft seed = Example();
            seed.Rows[0].Sets[0].Reps = "5"; seed.Rows[0].Sets[1].Reps = "7"; seed.Rows[0].Sets[2].Reps = "9";
            foreach (DraftSet slot in seed.Rows[0].Sets) slot.Weight = "";
            Journal initial = Save(new Journal(), seed);
            string raw = Encoding.UTF8.GetString(Wire.Encode(initial))
                .Replace("\"reps\":5,\"weightGrams\":null", "\"reps\":5,\"weightGrams\":1250,\"syntheticSet\":\"first-set\"")
                .Replace("\"reps\":7,\"weightGrams\":null", "\"reps\":7,\"weightGrams\":null,\"syntheticSet\":\"middle-set\"")
                .Replace("\"reps\":9,\"weightGrams\":null", "\"reps\":9,\"weightGrams\":2500,\"syntheticSet\":\"last-set\"");
            Journal original = Storage.Parse(Encoding.UTF8.GetBytes(raw));
            Workout workout = original.Workouts.Single();
            Check(workout.Entries[0].Sets.Select(s => s.WeightGrams).SequenceEqual(new int?[] { 1250,null,2500 }) &&
                workout.Entries[0].Sets.All(s => s.ExtensionData != null), "mixed/extension removal fixture loaded");
            string originalSaved = Encoding.UTF8.GetString(Wire.Encode(original));
            string[] marks = { "first-set", "middle-set", "last-set" };
            for (int i = 0; i < 3; i++)
            {
                Draft edit = Draft.Edit(workout, Ru);
                DraftRow row = edit.Rows[0], other = edit.Rows[1];
                string[] otherCells = other.Sets.Select(slot => slot.Reps).ToArray();
                int columns = row.Sets.Count;
                Check(edit.RemoveSet(row, i) && row.Sets.Count == columns && !row.Sets.Last().HasInput() &&
                    other.Sets.Select(slot => slot.Reps).SequenceEqual(otherCells) && Object.ReferenceEquals(edit.Rows[1], other), "remove one cell only " + i);
                Check(!edit.RemoveSet(row, columns - 1) && !edit.RemoveSet(other, -1),
                    "blank and invalid positions are no-ops " + i);
                int[] surviving = Enumerable.Range(0,3).Where(k => k != i).ToArray();
                string id;
                Journal saved = original.Save(edit,Now.AddSeconds(1),out id);
                Workout revised = saved.Find(id);
                var expected = surviving.Select(k => workout.Entries[0].Sets[k]).ToArray();
                Check(id == workout.Id && revised.Entries[0].ExerciseId == workout.Entries[0].ExerciseId &&
                    revised.Entries[0].Sets.Select(s => s.Reps).SequenceEqual(expected.Select(t => t.Reps)) &&
                    revised.Entries[0].Sets.Select(s => s.WeightGrams).SequenceEqual(expected.Select(t => t.WeightGrams)) &&
                    revised.Entries[1].Sets.Single().Reps == workout.Entries[1].Sets.Single().Reps,
                    "persist same workout/rows and correct mixed offsets " + i);
                string encoded = Encoding.UTF8.GetString(Wire.Encode(saved));
                Check(!encoded.Contains(marks[i]) && surviving.All(k => encoded.Contains(marks[k])) &&
                    revised.Entries[0].Sets.Select((v,k) => Object.ReferenceEquals(v.ExtensionData,expected[k].ExtensionData)).All(x => x),
                    "extensions follow surviving cells only " + i);
                int total = expected.Sum(t => t.Reps);
                Check(new WorkoutProgress(saved,Day).Series("Контроль A").Single().Reps == total &&
                    new WorkoutProgress(original,Day).Series("Контроль A").Single().Reps == 21 &&
                    Encoding.UTF8.GetString(Wire.Encode(original)) == originalSaved, "saved totals refresh, original/unsaved unchanged " + i);
            }

            Draft next = Draft.Edit(workout, Ru);
            DraftRow mixed = next.Rows[0];
            next.RemoveSet(mixed,1);
            mixed.Sets[2].Reps = "11";
            mixed.Sets[2].Weight = "3,125";
            var after = Save(original,next).Workouts.Single().Entries[0].Sets;
            Check(after.Select(t => t.Reps).SequenceEqual(new[] { 5, 9, 11 }) &&
                after.Select(t => t.WeightGrams).SequenceEqual(new int?[] { 1250, 2500, 3125 }),
                "new set after removal has its own load; previous loads and surviving offsets stay unchanged");

            Draft holes = new Draft(Day,1);
            var draftRow = holes.Rows[0];
            draftRow.AppendSet(); draftRow.Name = "Gaps";
            draftRow.Sets[0].Reps = "3"; draftRow.Sets[2].Reps = "5"; draftRow.Sets[3].Reps = "7";
            holes.RemoveSet(draftRow,2);
            Check(draftRow.Sets.Select(t => t.Reps).SequenceEqual(new [] {"3","7","",""}), "draft blanks compact without moving other rows");
            draftRow.Sets[2].Weight = "4,125";
            holes.RemoveSet(draftRow,1);
            Check(draftRow.Sets[1].Reps == "" && draftRow.Sets[1].Weight == "4,125",
                "an explicit pending weight is not silently discarded when removing another set");

            Draft last = Draft.Edit(workout,Ru);
            Check(last.RemoveSet(last.Rows[1],0) && last.Rows.Count == 1 && last.Rows[0].Name == "Контроль A",
                "sole set removes only its own exercise row");
            for (int j = 0; j < 3; j++) last.RemoveSet(last.Rows[0],0);
            Check(last.Rows.Count == 1 && last.Rows[0].Blank() && last.EditingId == workout.Id,
                "last draft row becomes an editable blank, not a workout deletion");
            Reject(Fault.Empty, () => Save(original,last), "cannot save an entirely empty workout");
        }

        private static void RestTime()
        {
            Journal old = Storage.Parse(Wire.Encode(Save(new Journal(), Example())));
            Workout w = old.Workouts.Single();
            Check(w.RestSeconds == null && !Encoding.UTF8.GetString(Wire.Encode(old)).Contains("restSeconds") &&
                Draft.Edit(w, Ru).Rest == "" && Draft.Repeat(old, Day, Ru).Rest == "", "v1 without rest stays unchanged");
            Check(Rules.ParseRest("   ") == null && Rules.FormatRest(null) == "", "unset rest is not a recorded zero");
            Check(Rules.ParseRest("0:00") == 0 && Rules.FormatRest(0) == "0:00", "explicitly no rest");
            Check(Rules.ParseRest(" 01:05 ") == 65 && Rules.FormatRest(65) == "1:05", "invariant minutes and padded seconds");
            Check(Rules.ParseRest("99:59") == 5999 && Rules.FormatRest(5999) == "99:59", "rest upper bound");
            Draft edit = Draft.Edit(w, Ru);
            foreach (string value in new [] { "-1:30", "1:60", "1:3", ":30", "100:00", "1.5", "1:02:03", "abc" })
            {
                edit.Rest = value;
                Reject(Fault.Rest, () => Save(old, edit), "invalid rest " + value);
            }
            Check(w.RestSeconds == null, "failed rest validation never mutates prior workout");
            edit.Rest = "1:30";
            Journal first = Storage.Parse(Wire.Encode(Save(old, edit)));
            string json = Encoding.UTF8.GetString(Wire.Encode(first));
            Check(first.Version == 1 && first.Find(w.Id).RestSeconds == 90 && json.Contains("\"restSeconds\":90"),
                "optional integer seconds round-trip on the existing workout");
            foreach (string seconds in new [] { "-1", "6000" })
            {
                byte[] damaged = Encoding.UTF8.GetBytes(json.Replace("\"restSeconds\":90", "\"restSeconds\":" + seconds));
                Reject(Fault.Damaged, () => Storage.Parse(damaged), "stored rest out of bounds " + seconds);
            }
            Check(Storage.Parse(Encoding.UTF8.GetBytes(json.Replace("\"restSeconds\":90", "\"restSeconds\":null")))
                .Find(w.Id).RestSeconds == null, "v1 explicit null means unset");
            Draft copy = Draft.Repeat(first, Day.AddDays(1), En);
            Check(copy.Rest == "1:30" && copy.EditingId == null && first.Workouts.Count == 1, "repeat includes rest in a new draft only");
            copy.Rest = "2:07";
            Journal second = Save(first, copy);
            Workout next = second.History().First();
            Check(next.Id != w.Id && next.RestSeconds == 127 && second.Find(w.Id).RestSeconds == 90, "independent copied rest");
            Draft clear = Draft.Edit(next, Ru);
            clear.Rest = "";
            Journal cleared = Storage.Parse(Wire.Encode(Save(second, clear)));
            Check(!cleared.Find(next.Id).RestSeconds.HasValue && cleared.Find(w.Id).RestSeconds == 90, "can clear only the edited rest");
        }

        private static Draft Session(int days, string name, string reps)
        {
            Draft draft = new Draft(Day.AddDays(days));
            draft.Rows[0].Name = name;
            draft.Rows[0].Sets[0].Reps = reps;
            return draft;
        }

        private static void WeightProgress()
        {
            Draft original = Session(0, "Squat", "12");
            var row = original.Rows[0];
            row.Sets[0].Weight = "8";
            row.Sets[1].Reps = "10"; row.Sets[1].Weight = "12";
            row.Sets[2].Reps = "8"; row.Sets[2].Weight = "16";
            row.AppendSet(); row.Sets[3].Reps = "5"; row.Sets[3].Weight = "";
            Journal journal = Save(new Journal(), original);
            string current = journal.Workouts.Single().Id;
            Draft older = Session(-120, "Squat", "1"); older.Rows[0].Sets[0].Weight = "16.125";
            journal = Save(journal, older);
            Draft future = Session(1, "Squat", "1"); future.Rows[0].Sets[0].Weight = "99";
            journal = Save(journal, future);
            WorkoutProgress p = new WorkoutProgress(Storage.Parse(Wire.Encode(journal)), Day);
            ProgressDay today = p.Series("Squat").Single();
            var record = p.RecordByIdentity("Squat");
            Check(today.MaxGrams == 16000 && today.VolumeGramReps == 344000 &&
                today.Reps == 35 && today.Sessions.Single().VolumeGramReps == 344000,
                "12x8 + 10x12 + 8x16 = 344 kg; an unweighted set contributes reps only");
            Check(record.Grams == 16125 && record.Day == Day.AddDays(-120),
                "load record includes older history but not future dates");
            journal = journal.Delete(journal.Workouts.Single(w => Rules.Day(w.LocalDate) < Day).Id);
            Draft edit = Draft.Edit(journal.Find(current), Ru);
            edit.Rows[0].Sets[2].Weight = "12,125";
            journal = Save(journal, edit);
            p = new WorkoutProgress(journal, Day);
            Check(p.RecordByIdentity("Squat").Grams == 12125 && p.Series("Squat").Single().VolumeGramReps == 313000,
                "editing and deleting recalculate the all-time record and daily load");
            var large = Session(0, "Heavy", "9999"); large.Rows[0].Sets[0].Weight = "9999.999";
            p = new WorkoutProgress(Save(journal, large), Day);
            Check(p.Series("Heavy").Single().VolumeGramReps == 9999L * 9999999L,
                "volume multiplication uses 64-bit arithmetic before summing");
        }

        private static void Progress()
        {
            WorkoutProgress empty = new WorkoutProgress(new Journal(), Day);
            Check(empty.Count == 0 && empty.Names.Count == 0 && empty.Series(null).Count == 0, "empty progress");
            Journal saved = Save(new Journal(), Session(-30, "Old", "101"));
            saved = Save(saved, Session(1, "Future", "103"));
            saved = Save(saved, Session(-29, "Контроль   A", "7"));
            saved = Save(saved, Session(-5, "Контроль A +", "23"));
            Draft d = Session(0, "  контроль A ", "11");
            d.Rows[0].Sets[1].Reps = "13";
            d.Rows[0].Sets[0].Weight = d.Rows[0].Sets[1].Weight = "2,125";
            d.Rows[1].Name = "Контроль  A";
            d.Rows[1].Sets[0].Reps = "17";
            saved = Save(saved, d);
            saved = Save(saved, Session(0, "КОНТРОЛЬ A", "19"));
            saved = Storage.Parse(Wire.Encode(saved));
            string prior = Encoding.UTF8.GetString(Wire.Encode(saved));
            WorkoutProgress progress = new WorkoutProgress(saved, Day.AddHours(23));
            Check(progress.Start == Day.AddDays(-29) && progress.End == Day && progress.Count == 4,
                "30 local days inclusive; count saved workouts, not days, sets or future dates");
            Check(progress.Names.Count == 4 && progress.Names[0].Equals("контроль A", StringComparison.OrdinalIgnoreCase) &&
                !progress.Names.Any(n => n.Contains("  ")), "exercises from history, recent first and whitespace collapsed");
            Check(!progress.Series("Old").Any() && !progress.Series("Future").Any() && !progress.Series("Unknown").Any(),
                "outside the window and unknown names have no invented zero points");
            List<ProgressDay> points = progress.Series("  Контроль   a ");
            Check(points.Count == 2 && points[0].Day == Day.AddDays(-29) && points[0].Reps == 7 &&
                points[1].Day == Day && points[1].Reps == 60, "chronological daily totals; all rows and same-day sessions counted");
            Check(points[1].Sessions.Select(x => x.WorkoutId).Distinct().Count() == 2 &&
                points[1].Sessions.Select(x => x.Reps).OrderBy(n => n).SequenceEqual(new long[] {19, 41}),
                "distinct same-day details under one daily point");
            ProgressSession multi = points[1].Sessions.Single(x => x.Rows.Count == 2);
            Check(multi.Rows[0].Select(s => s.Reps).SequenceEqual(new [] {11, 13}) && multi.Rows[0].All(s => s.WeightGrams == 2125)
                && multi.Rows[1].Single().WeightGrams == null, "set order, separate rows and recorded kg only");
            Check(progress.Series("Контроль A +").Single().Reps == 23 && progress.Series("Контроль A+").Count == 0,
                "no merging of exercise variations beyond case and whitespace");
            Check(prior == Encoding.UTF8.GetString(Wire.Encode(saved)), "viewing progress does not mutate saved data");
            Draft edit = Draft.Edit(saved.Find(multi.WorkoutId), En);
            edit.Rows[0].Sets[0].Reps = "31";
            Check(new WorkoutProgress(saved, Day).Series("Контроль A").Last().Reps == 60, "unsaved draft excluded");
            Journal changed = Save(saved, edit);
            Check(new WorkoutProgress(changed, Day).Series("Контроль A").Last().Reps == 80, "saved edit reflected");
            Journal removed = changed.Delete(multi.WorkoutId);
            Check(new WorkoutProgress(removed, Day).Series("Контроль A").Last().Reps == 19, "deleting one same-day record keeps the other");
            string oldId = removed.Workouts.Single(w => w.Entries.First().NameAtTime == "Old").Id;
            Check(!new WorkoutProgress(removed.Delete(oldId), Day).Names.Contains("Old"), "orphan catalog names do not appear");
            // Defensive filtering in a projection is independent of strict journal input validation.
            Journal synthetic = Save(new Journal(), Session(0, "Example", "5"));
            List<SetResult> sets = synthetic.Workouts[0].Entries[0].Sets;
            sets.Add(null);
            sets.Add(new SetResult { Reps = 0 });
            Check(new WorkoutProgress(synthetic, Day).Series("Example").Single().Sessions.Single().Rows.Single().Length == 1,
                "skip empty set placeholders in projection");
        }

        private static void Input()
        {
            Check(Rules.Weight("0,001") == 1 && Rules.Weight("9999.999") == 9999999 && Rules.Weight(" ") == null &&
                Rules.Kg(3270, Ru) == "3,27" && Rules.Kg(3270, En) == "3.27", "precise grams and both separators");
            foreach (string kg in new [] { "0", "-1", "3,1234", "1.2.3", "10000", "1e2", "NaN", "1 000" })
                Reject(Fault.Weight, () => Rules.Weight(kg), "reject invalid kg " + kg);
            foreach (string rep in new [] { "0", "-1", "2.5", "10000", "11/17/23", "3 5" })
            {
                Draft d = Example(); d.Rows[0].Sets[0].Reps = rep;
                Reject(Fault.Reps, () => Save(new Journal(), d), "reject invalid repetition cell " + rep);
            }
            Draft draft = Example();
            draft.Rows[0].Sets[0].Reps = "";
            Reject(Fault.Gap, () => Save(new Journal(), draft), "no renumbering of internal gaps");
            draft.Rows[0].Sets[1].Reps = "";
            Reject(Fault.Gap, () => Save(new Journal(), draft), "explicit weights without repetitions cannot disappear");
            draft.Rows[0].Sets[0].Weight = draft.Rows[0].Sets[1].Weight = "";
            Reject(Fault.Sets, () => Save(new Journal(), draft), "named row cannot lose results silently");
            draft = Example(); draft.Rows[0].Name = "";
            Reject(Fault.Name, () => Save(new Journal(), draft), "results cannot lose their name");
            draft.Rows[0].Name = new String('x', 101);
            Reject(Fault.Name, () => Save(new Journal(), draft), "name length cap");
            draft.Rows[0].Name = "a\tb";
            Reject(Fault.Name, () => Save(new Journal(), draft), "no control characters in name");
            while (draft.Rows.Count < Rules.MaxRows) draft.AddRow();
            while (draft.Rows[0].Sets.Count < Rules.MaxSets) draft.Rows[0].AppendSet();
            Reject(Fault.Rows, draft.AddRow, "row cap");
            Reject(Fault.Sets, draft.Rows[0].AppendSet, "set cap");
            draft.Rows[0].Name = new String('x', 100);
            for (int j = 0; j < Rules.MaxSets; j++) draft.Rows[0].Sets[j].Reps = "9999";
            Check(Save(new Journal(), draft).Workouts[0].Entries[0].Sets.Count == 30, "maximum valid sets and reps");
            Check(Rules.Instant("2031-07-22T23:45:50Z").Kind == DateTimeKind.Utc &&
                Rules.Instant("2031-07-22T23:45:50.123456789Z").Kind == DateTimeKind.Utc, "UTC timestamps from peers");
        }

        private static void PeerContract()
        {
            // Synthetic mobile v1 fixture: same exercise, two rows, one has no added weight.
            const string sample = "{\"schemaVersion\":1,\"exercises\":[{\"id\":\"641aa356-c2d2-48c8-9e03-a726d9240881\",\"name\":\"Движение A\"}],\"workouts\":[{\"id\":\"e003b9a1-ae8a-460f-b73c-9c2baa6562af\",\"localDate\":\"2026-01-31\",\"updatedAtUtc\":\"2026-01-31T04:36:05.321Z\",\"entries\":[{\"exerciseId\":\"641aa356-c2d2-48c8-9e03-a726d9240881\",\"nameAtTime\":\"Движение A\",\"sets\":[{\"reps\":11,\"weightGrams\":4250},{\"reps\":6,\"weightGrams\":4250}]},{\"exerciseId\":\"641aa356-c2d2-48c8-9e03-a726d9240881\",\"nameAtTime\":\"Движение A\",\"sets\":[{\"reps\":9,\"weightGrams\":null}]}]}]}";
            Journal peer = Storage.Parse(Encoding.UTF8.GetBytes(sample));
            Draft draft = Draft.Repeat(peer, Day, Ru);
            Check(draft.Rows.Count == 2 && draft.Rows[0].Sets[0].Weight == "4,25" &&
                draft.Rows[0].Sets[1].Reps == "6" && draft.Rows[1].Sets[0].Weight == "", "read synthetic PocketHub contract");
            Journal updated = Storage.Parse(Wire.Encode(Save(peer, draft)));
            Check(updated.Exercises.Count == 1 && updated.Workouts.Count == 2 &&
                updated.Find("e003b9a1-ae8a-460f-b73c-9c2baa6562af").Entries[1].Sets[0].WeightGrams == null &&
                updated.Workouts[0].Entries[0].Sets[1].WeightGrams == 4250, "round-trip synthetic mobile workout");
            Journal nanos = Storage.Parse(Encoding.UTF8.GetBytes(sample.Replace(".321Z", ".321987654Z")));
            Check(Encoding.UTF8.GetString(Wire.Encode(Save(nanos, Draft.Repeat(nanos, Day, En))))
                .Contains(".321987654Z"), "never rewrite original nanoseconds when copying another workout");
            updated.Workouts[0].LocalDate = updated.Workouts[1].LocalDate;
            updated.Workouts[0].UpdatedAtUtc = "2026-01-31T04:36:05.321987653Z";
            updated.Workouts[1].UpdatedAtUtc = "2026-01-31T04:36:05.321987654Z";
            Check(updated.History().First().Id == updated.Workouts[1].Id, "precise ordering of same-day mobile revisions");
        }

        private static void Files(string folder)
        {
            string path = Path.Combine(folder, "journal.json");
            Storage store = new Storage(folder);
            Check(!File.Exists(path), "opening an empty journal writes nothing");
            string blocked = Path.Combine(folder, "blocked-backup");
            var unavailable = new Storage(blocked);
            unavailable.Commit(Save(new Journal(), Example()));
            string blockedPath = Path.Combine(blocked, "journal.json");
            var oldBytes = File.ReadAllBytes(blockedPath);
            File.WriteAllText(Path.Combine(blocked, "recovery"), "occupied");
            bool failed = false;
            try { unavailable.Commit(new Journal()); }
            catch (IOException) { failed = true; }
            Check(failed && File.ReadAllBytes(blockedPath).SequenceEqual(oldBytes) &&
                unavailable.Current.Workouts.Count == 1 && unavailable.IsCurrent(),
                "unavailable recovery storage aborts the first write and leaves the original intact");

            Storage stale = new Storage(folder);
            store.Commit(Save(store.Current, Example()));
            byte[] data = File.ReadAllBytes(path);
            string json = Encoding.UTF8.GetString(data);
            Check(json.Contains("\"schemaVersion\":1") && json.Contains("\"weightGrams\":null") &&
                json.Contains("\"nameAtTime\"") && json.Contains("\"updatedAtUtc\"") && !json.Contains("ExtensionData"),
                "schema v1 with explicit nullable weight");
            Journal loaded = new Storage(folder).Current;
            Check(loaded.Workouts[0].Entries[1].NameAtTime == "B & C <✓>" &&
                loaded.Workouts[0].Entries[0].NameAtTime == "Контроль A", "Unicode disk round-trip");
            Reject(Fault.Changed, () => stale.Commit(new Journal()), "stale first writer cannot overwrite");
            Storage second = new Storage(folder);
            store.Commit(Save(store.Current, Draft.Repeat(loaded, Day, En)));
            string copy = Path.Combine(folder, "recovery", "before-set-weights-v1.json");
            Check(File.ReadAllBytes(copy).SequenceEqual(data), "first edit backs up the unmodified v1 journal");
            Reject(Fault.Changed, () => second.Commit(new Journal()), "stale existing writer cannot overwrite");
            Check(new Storage(folder).Current.Workouts.Count == 2 && Directory.GetFiles(folder).Length == 1,
                "atomic replacement leaves only the journal at profile root, with no orphan temporary files");
            store.Commit(store.Current.Delete(store.Current.Workouts[0].Id));
            Check(new Storage(folder).Current.Workouts.Count == 1, "deletion persists across restart");
            Check(File.ReadAllBytes(copy).SequenceEqual(data), "later saves never replace the first recovery copy");
            string extra = json.Replace("\"schemaVersion\":1", "\"schemaVersion\":1,\"flags\":{\"peer\":true}")
                .Replace("\"reps\":13", "\"reps\":13,\"future\":17");
            Journal future = Storage.Parse(Encoding.UTF8.GetBytes(extra));
            string kept = Encoding.UTF8.GetString(Wire.Encode(Save(future, Draft.Edit(future.Workouts[0], Ru))));
            Check(kept.Contains("\"peer\":true") && kept.Contains("\"future\":17"), "additive v1 metadata survives an edit");
            Reject(Fault.Large, () => Storage.Parse(new byte[Storage.Limit + 1]), "oversized file rejected");
            foreach (string damaged in new [] { "", "{", json + "{}", json.Replace("2031-07-23", "2031-02-29"),
                json.Replace("\"reps\":13", "\"reps\":0"), json.Replace("\"weightGrams\":3025", "\"weightGrams\":-1"),
                json.Replace("\"exercises\":", "\"missing\":"), json.Replace("\"workouts\":", "\"workouts\":null,\"other\":") })
                Reject(Fault.Damaged, () => Storage.Parse(Encoding.UTF8.GetBytes(damaged)), "invalid input is never reset");
            Journal duplicate = Storage.Parse(data);
            duplicate.Workouts.Add(duplicate.Workouts[0]);
            Reject(Fault.Damaged, () => store.Commit(duplicate), "duplicate workout IDs blocked before writing");
            Check(new Storage(folder).Current.Workouts.Count == 1, "failed validation preserves file");
            Journal tooBig = new Journal();
            for (int i = 0; i < 25000; i++) tooBig.Exercises.Add(new Exercise { Id = Rules.Id(), Name = new String('Я', 100) });
            Reject(Fault.Large, () => store.Commit(tooBig), "would exceed 4 MiB backup budget");
            Check(new Storage(folder).Current.Workouts.Count == 1, "oversize write preserves previous revision");
            File.WriteAllText(path, json.Replace("\"schemaVersion\":1", "\"schemaVersion\":2"), new UTF8Encoding(false));
            Reject(Fault.Version, () => new Storage(folder), "unknown version refused");
            Reject(Fault.Changed, () => store.Commit(new Journal()), "live session refuses externally replaced file");
            Check(File.ReadAllText(path).Contains("\"schemaVersion\":2"), "unsupported source unchanged");
        }

        private static int Main()
        {
            string folder = Path.Combine(Path.GetTempPath(), "WorkoutTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                Domain(); Input(); SetRemoval(); RestTime(); Progress(); WeightProgress(); PeerContract(); Files(folder);
                Console.WriteLine("Workout model and persistence: " + passed + " checks passed.");
                return 0;
            }
            finally { Directory.Delete(folder, true); }
        }
    }
}
