// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace AppShelf.Workouts
{
    internal static class StandardExercise
    {
        internal const string Namespace = "3a1d0482-763c-4d14-a839-1832321e3adb";
        internal const string PushUp = "2028951a-b3f1-5a68-b17c-a7762225e800";
        internal const string PullUp = "121e94bf-13ca-5c63-b619-5ed125d7d9fa";
        internal const string Squat = "1a3aaf70-fae9-58f8-897c-f7a6daf69ff8";

        internal static bool IsStandard(string id) { return id == PushUp || id == PullUp || id == Squat; }

        internal static IEnumerable<string> StandardIds
        { get { return new[] { PushUp, PullUp, Squat }; } }

        internal static string Label(string id, bool russian)
        {
            if (id == PushUp) return russian ? "Отжимания" : "Push-ups";
            if (id == PullUp) return russian ? "Подтягивания" : "Pull-ups";
            if (id == Squat) return russian ? "Приседания" : "Squats";
            throw new ArgumentException("Unknown standard exercise.");
        }

        internal static bool IsStandardLabel(string label)
        {
            return StandardIds.Any(id => String.Equals(Label(id, true), label, StringComparison.OrdinalIgnoreCase) ||
                String.Equals(Label(id, false), label, StringComparison.OrdinalIgnoreCase));
        }

        internal static string Derive(string key)
        {
            if (key != "push-up" && key != "pull-up" && key != "squat") throw new ArgumentException("No such standard exercise.");
            var bytes = Guid.Parse(Namespace).ToByteArray();
            NetworkBytes(bytes);
            var content = bytes.Concat(Encoding.UTF8.GetBytes(key)).ToArray();
            using (var sha = SHA1.Create())
            {
                bytes = sha.ComputeHash(content).Take(16).ToArray();
                bytes[6] = (byte)((bytes[6] & 0x0f) | 0x50);
                bytes[8] = (byte)((bytes[8] & 0x3f) | 0x80);
                NetworkBytes(bytes);
                return new Guid(bytes).ToString("D");
            }
        }

        // The first fields of Guid.ToByteArray are little-endian, unlike RFC4122.
        private static void NetworkBytes(byte[] value)
        { Array.Reverse(value, 0, 4); Array.Reverse(value, 4, 2); Array.Reverse(value, 6, 2); }
    }
}
