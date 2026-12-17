// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace AppShelf.Workouts
{
    // One point per local calendar day. Each contributing session and each row of
    // recorded sets remain separate in the detail view; only explicitly recorded weights contribute.
    internal sealed class ProgressDay
    {
        internal readonly DateTime Day;
        internal readonly List<ProgressSession> Sessions = new List<ProgressSession>();
        internal long Reps { get { return Sessions.Sum(x => x.Reps); } }
        internal int? MaxGrams { get { return Sessions.Max(x => x.MaxGrams); } }
        internal long VolumeGramReps { get { return Sessions.Sum(x => x.VolumeGramReps); } }

        internal ProgressDay(DateTime day) { Day = day; }
    }

    internal sealed class ProgressSession
    {
        internal readonly string WorkoutId;
        internal readonly List<SetResult[]> Rows;
        internal long Reps { get { return Rows.SelectMany(x => x).Sum(x => (long)x.Reps); } }

        internal int? MaxGrams { get { return Rows.SelectMany(x => x).Max(s => s.WeightGrams); } }
        internal long VolumeGramReps
        {
            get { return Rows.SelectMany(x => x).Sum(s => (long)s.Reps * s.WeightGrams.GetValueOrDefault()); }
        }

        internal ProgressSession(string workoutId, List<SetResult[]> rows)
        {
            WorkoutId = workoutId;
            Rows = rows;
        }
    }

    internal sealed class ProgressExerciseChoice
    {
        internal readonly string Key;
        internal string Title;
        internal ProgressExerciseChoice(string key, string title) { Key = key; Title = title; }
        public override string ToString() { return Title; }
    }

    internal sealed class WeightRecord
    {
        internal readonly int Grams;
        internal readonly DateTime Day;
        internal WeightRecord(int grams, DateTime day) { Grams = grams; Day = day; }
    }

    internal sealed class WorkoutProgress
    {
        private readonly List<Workout> recent = new List<Workout>();
        private readonly Func<Entry, string> exerciseKey;
        private readonly Dictionary<string, WeightRecord> records =
            new Dictionary<string, WeightRecord>(StringComparer.OrdinalIgnoreCase);

        internal WeightRecord RecordByIdentity(string key)
        {
            WeightRecord result;
            return records.TryGetValue(key ?? "", out result) ? result : null;
        }
        internal readonly DateTime Start, End;
        internal readonly List<string> Names = new List<string>();
        internal readonly List<ProgressExerciseChoice> ExerciseChoices = new List<ProgressExerciseChoice>();
        internal int Count { get { return recent.Count; } }

        internal static string NameKey(string name)
        {
            return Regex.Replace((name ?? "").Trim(), @"\s+", " ");
        }

        internal WorkoutProgress(Journal saved, DateTime localToday, Func<string,string> resolve = null,
            Func<string,string,string> display = null)
        {
            exerciseKey = delegate(Entry e) { return resolve == null ? NameKey(e.NameAtTime) : resolve(e.ExerciseId); };
            End = localToday.Date;
            Start = End.AddDays(-29);
            List<Workout> others = new List<Workout>();
            foreach (Workout workout in saved.History())
            {
                DateTime day = Rules.Day(workout.LocalDate);
                (day >= Start && day <= End ? recent : others).Add(workout);
            }

            // Prefer a recently trained exercise, but let users inspect older names too.
            // Deleted workouts may leave catalog items: only saved historical names count.
            HashSet<string> known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Workout workout in recent.Concat(others))
                foreach (Entry entry in workout.Entries)
                {
                    string key = exerciseKey(entry);
                    if (key.Length == 0 || !entry.Sets.Any(Recorded)) continue;
                    // All-time record by identity, not display label or visible range.
                    // On a tie retain the day the load was first achieved.
                    DateTime day = Rules.Day(workout.LocalDate);
                    int? load = entry.Sets.Where(Recorded).Max(s => s.WeightGrams);
                    WeightRecord previous;
                    if (day <= End && load.HasValue && (!records.TryGetValue(key, out previous) ||
                        load.Value > previous.Grams || (load.Value == previous.Grams && day < previous.Day)))
                        records[key] = new WeightRecord(load.Value, day);
                    if (known.Add(key))
                        ExerciseChoices.Add(new ProgressExerciseChoice(key, display == null ? NameKey(entry.NameAtTime) :
                            display(key, NameKey(entry.NameAtTime))));
                }
            if (resolve != null)
                foreach (var group in ExerciseChoices.GroupBy(c => c.Title, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
                    foreach (ProgressExerciseChoice choice in group)
                        choice.Title += " · " + choice.Key.Substring(choice.Key.Length - 6);
            Names.AddRange(ExerciseChoices.Select(c => c.Title));
        }

        private static bool Recorded(SetResult set) { return set != null && set.Reps > 0; }

        internal List<ProgressDay> Series(string name)
        {
            var choice = ExerciseChoices.Find(c => String.Equals(c.Title, NameKey(name), StringComparison.OrdinalIgnoreCase));
            return SeriesByIdentity(choice == null ? "" : choice.Key);
        }

        internal List<ProgressDay> SeriesByIdentity(string key)
        {
            SortedDictionary<DateTime, ProgressDay> days = new SortedDictionary<DateTime, ProgressDay>();
            foreach (Workout workout in recent)
            {
                List<SetResult[]> rows = new List<SetResult[]>();
                foreach (Entry entry in workout.Entries)
                {
                    if (!String.Equals(exerciseKey(entry), key, StringComparison.OrdinalIgnoreCase)) continue;
                    SetResult[] sets = entry.Sets.Where(Recorded).ToArray();
                    if (sets.Length > 0) rows.Add(sets);
                }
                if (rows.Count == 0) continue;
                DateTime day = Rules.Day(workout.LocalDate);
                ProgressDay point;
                if (!days.TryGetValue(day, out point)) days.Add(day, point = new ProgressDay(day));
                point.Sessions.Add(new ProgressSession(workout.Id, rows));
            }
            return days.Values.ToList();
        }
    }
}
