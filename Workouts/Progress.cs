// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace AppShelf.Workouts
{
    // One point per local calendar day. Each contributing session and each row of
    // recorded sets remain separate in the detail view; no implied weight or volume.
    internal sealed class ProgressDay
    {
        internal readonly DateTime Day;
        internal readonly List<ProgressSession> Sessions = new List<ProgressSession>();
        internal long Reps { get { return Sessions.Sum(x => x.Reps); } }

        internal ProgressDay(DateTime day) { Day = day; }
    }

    internal sealed class ProgressSession
    {
        internal readonly string WorkoutId;
        internal readonly List<SetResult[]> Rows;
        internal long Reps { get { return Rows.SelectMany(x => x).Sum(x => (long)x.Reps); } }

        internal ProgressSession(string workoutId, List<SetResult[]> rows)
        {
            WorkoutId = workoutId;
            Rows = rows;
        }
    }

    internal sealed class WorkoutProgress
    {
        private readonly List<Workout> recent = new List<Workout>();
        internal readonly DateTime Start, End;
        internal readonly List<string> Names = new List<string>();
        internal int Count { get { return recent.Count; } }

        internal static string NameKey(string name)
        {
            return Regex.Replace((name ?? "").Trim(), @"\s+", " ");
        }

        internal WorkoutProgress(Journal saved, DateTime localToday)
        {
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
                    string key = NameKey(entry.NameAtTime);
                    if (key.Length > 0 && entry.Sets.Any(Recorded) && known.Add(key)) Names.Add(key);
                }
        }

        private static bool Recorded(SetResult set) { return set != null && set.Reps > 0; }

        internal List<ProgressDay> Series(string name)
        {
            string key = NameKey(name);
            SortedDictionary<DateTime, ProgressDay> days = new SortedDictionary<DateTime, ProgressDay>();
            foreach (Workout workout in recent)
            {
                List<SetResult[]> rows = new List<SetResult[]>();
                foreach (Entry entry in workout.Entries)
                {
                    if (!String.Equals(NameKey(entry.NameAtTime), key, StringComparison.OrdinalIgnoreCase)) continue;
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
