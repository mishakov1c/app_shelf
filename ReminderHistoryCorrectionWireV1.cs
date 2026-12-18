using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace AppShelf
{
    // Optional history overlay only. This codec cannot install a reminder action.
    internal static class ReminderHistoryCorrectionWireV1
    {
        internal const string DirectoryName = "history-correction-v1";
        internal const int MaxBytes = 8192;
        private const string KeyDomain = "pockethub-appshelf/history-correction-key-v1";
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);
        private static readonly Regex OccurrenceId = new Regex(@"\Aocc-[0-9a-f]{64}\z",
            RegexOptions.CultureInvariant);

        internal sealed class ExpectedObject
        {
            public string Name { get; private set; }
            private readonly byte[] body;

            internal ExpectedObject(string name, byte[] body)
            {
                Name = name;
                this.body = (byte[])body.Clone();
            }

            public byte[] ToBytes()
            {
                return (byte[])body.Clone();
            }

            // The caller bounds downloaded bytes before invoking this check.
            public bool Matches(string name, byte[] untrustedBytes)
            {
                if (!String.Equals(name, Name, StringComparison.Ordinal) || untrustedBytes == null ||
                    untrustedBytes.Length > MaxBytes || untrustedBytes.Length != body.Length) return false;
                for (int i = 0; i < body.Length; i++)
                    if (body[i] != untrustedBytes[i]) return false;
                return true;
            }
        }

        // Authenticating the space, proving accepted-head freshness and
        // checking pending writes/conflicts are responsibilities of the caller.
        internal static ExpectedObject ForAcceptedHead(string spaceId, ReminderSyncEnvelope head)
        {
            if (!ReminderStore.IsCanonicalAuditSpace(spaceId) || head == null ||
                head.Collection != "reminder_occurrences" || head.SchemaVersion != 1 ||
                head.Counter <= 0 || String.IsNullOrWhiteSpace(head.DeviceId) || head.RecordId == null ||
                !OccurrenceId.IsMatch(head.RecordId) || head.Payload == null)
                throw new InvalidDataException("Invalid history correction head.");

            // Strict UTF-8 prevents the two peers from hashing surrogate
            // replacement differently. The existing v1 fingerprint adds the
            // same check to the strings decoded from JSON escapes.
            StrictUtf8.GetByteCount(head.Payload);
            ReminderSlotAction action = ReminderSlotAction.Decode(head);
            if (action == null || (action.State != "skipped" && action.State != "completed"))
                throw new InvalidDataException("History correction requires a terminal occurrence.");
            StrictUtf8.GetByteCount(head.DeviceId);
            string digest = ReminderOccurrenceAuditIdentity.Fingerprint(head);
            string counter = head.Counter.ToString(CultureInfo.InvariantCulture);
            string body = "{\"schema\":1,\"spaceId\":\"" + spaceId +
                "\",\"occurrenceId\":\"" + action.Id +
                "\",\"op\":\"cancel_result\",\"head\":{\"counter\":\"" + counter +
                "\",\"device\":" + CanonicalString(head.DeviceId) + ",\"payloadSha256\":\"" + digest + "\"}}";
            if (body.Length > MaxBytes) throw new InvalidDataException("History correction exceeds the byte limit.");
            string name = "correction-" + HashAtoms(KeyDomain, spaceId, action.Id, counter, head.DeviceId, digest) + ".json";
            return new ExpectedObject(name, Encoding.ASCII.GetBytes(body));
        }

        private static string CanonicalString(string value)
        {
            if (value.Length > MaxBytes) throw new InvalidDataException("History correction exceeds the byte limit.");
            var result = new StringBuilder();
            result.Append('"');
            foreach (char unit in value)
            {
                if (unit == '"' || unit == '\\') result.Append('\\').Append(unit);
                else if (unit >= '\u0020' && unit <= '\u007e') result.Append(unit);
                else result.Append("\\u").Append(((int)unit).ToString("x4", CultureInfo.InvariantCulture));
                if (result.Length > MaxBytes) throw new InvalidDataException("History correction exceeds the byte limit.");
            }
            return result.Append('"').ToString();
        }

        private static string HashAtoms(params string[] atoms)
        {
            using (var input = new MemoryStream())
            using (var sha = SHA256.Create())
            {
                foreach (string atom in atoms)
                {
                    byte[] bytes = StrictUtf8.GetBytes(atom);
                    byte[] prefix = Encoding.ASCII.GetBytes(bytes.Length.ToString(CultureInfo.InvariantCulture) + ":");
                    input.Write(prefix, 0, prefix.Length);
                    input.Write(bytes, 0, bytes.Length);
                }
                input.Position = 0;
                var hex = new StringBuilder(64);
                foreach (byte value in sha.ComputeHash(input))
                    hex.Append(value.ToString("x2", CultureInfo.InvariantCulture));
                return hex.ToString();
            }
        }
    }
}
