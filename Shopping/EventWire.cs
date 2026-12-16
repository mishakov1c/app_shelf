// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Xml;

namespace AppShelf.Shopping
{
    internal static class EventWire
    {
        internal const string Folder = "shopping-v1", Prefix = "phs2-";
        internal const int MaxBytes = 64 * 1024, MaxInventory = 16 * 1024 * 1024;
        internal const string Probe = "shopping-create-check-v2.dat";
        internal const string ProbeBody = "shopping-conditional-create-v2", RejectedProbe = "shopping-overwrite-must-fail-v2";
        internal static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        private static void Check(bool ok) { if (!ok) throw new InvalidDataException("Invalid shopping event."); }
        private static string Type(XmlElement e) { return e.GetAttribute("type"); }
        private static Dictionary<string, XmlElement> Fields(XmlElement node, params string[] allowed)
        {
            Check(Type(node) == "object");
            var fields = new Dictionary<string, XmlElement>(StringComparer.Ordinal);
            foreach (XmlNode child in node.ChildNodes)
            {
                var e = child as XmlElement;
                Check(e != null && e.NamespaceURI.Length == 0 && Array.IndexOf(allowed, e.LocalName) >= 0 &&
                    !fields.ContainsKey(e.LocalName));
                fields.Add(e.LocalName, e);
            }
            return fields;
        }

        private static XmlElement Get(Dictionary<string, XmlElement> fields, string key)
        {
            XmlElement e;
            Check(fields.TryGetValue(key, out e)); return e;
        }
        private static string StringValue(XmlElement e, bool nullable)
        {
            if (nullable && Type(e) == "null") return null;
            Check(Type(e) == "string"); return e.InnerText;
        }
        private static bool Bool(XmlElement e)
        {
            Check(Type(e) == "boolean" && (e.InnerText == "true" || e.InnerText == "false"));
            return e.InnerText == "true";
        }
        private static string[] ArrayValue(XmlElement e, int max)
        {
            Check(Type(e) == "array");
            var items = new List<string>();
            foreach (XmlNode child in e.ChildNodes)
            {
                var value = child as XmlElement;
                Check(value != null && value.Name == "item" && items.Count < max);
                items.Add(StringValue(value, false));
            }
            return items.ToArray();
        }

        private static string Quote(string text)
        {
            if (text == null) return "null";
            var output = new StringBuilder().Append('"');
            foreach (char c in text)
            {
                if (c == '"' || c == '\\') output.Append('\\');
                if (Char.IsControl(c)) output.Append("\\u").Append(((int)c).ToString("x4"));
                else output.Append(c);
            }
            return output.Append('"').ToString();
        }

        private static string IdArray(string[] values)
        { return "[" + String.Join(",", System.Array.ConvertAll(values, Quote)) + "]"; }

        internal static byte[] Write(ShoppingEvent e, string space)
        {
            ShoppingGraph.Validate(e, space);
            var patch = new List<string>();
            if (e.Title != null) patch.Add("\"title\":" + Quote(e.Title));
            if (e.Quantity != null) patch.Add("\"quantity\":" + Quote(e.Quantity));
            if (e.Purchased.HasValue) patch.Add("\"purchased\":" + (e.Purchased.Value ? "true" : "false"));
            if (e.Deleted.HasValue) patch.Add("\"deleted\":" + (e.Deleted.Value ? "true" : "false"));
            if (e.Placement != null) patch.Add("\"place\":{\"left\":" + Quote(e.Placement.Left) + ",\"right\":" + Quote(e.Placement.Right) + "}");
            if (e.Observed != null) patch.Add("\"observed\":" + IdArray(e.Observed));
            if (e.After != null) patch.Add("\"after\":" + IdArray(e.After));
            byte[] bytes = Utf8.GetBytes("{\"schemaVersion\":2,\"spaceId\":" + Quote(e.Space) +
                ",\"eventId\":" + Quote(e.Id) + ",\"listId\":" + Quote(e.List) + ",\"itemId\":" + Quote(e.Item) +
                ",\"parents\":" + IdArray(e.Parents) + ",\"patch\":{" + String.Join(",", patch) + "}}");
            Check(bytes.Length <= MaxBytes);
            return bytes;
        }

        internal static ShoppingEvent Read(string name, byte[] bytes, string space)
        {
            Check(bytes != null && bytes.Length > 0 && bytes.Length <= MaxBytes &&
                !(bytes.Length >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf));
            Utf8.GetCharCount(bytes);
            var doc = new XmlDocument { XmlResolver = null };
            var quotas = new XmlDictionaryReaderQuotas { MaxDepth = 8, MaxStringContentLength = MaxBytes,
                MaxArrayLength = 1024, MaxBytesPerRead = 4096, MaxNameTableCharCount = 4096 };
            using (var input = JsonReaderWriterFactory.CreateJsonReader(bytes, quotas)) doc.Load(input);
            Check(doc.DocumentElement != null);
            var f = Fields(doc.DocumentElement, "schemaVersion", "spaceId", "eventId", "listId", "itemId", "parents", "patch");
            var version = Get(f, "schemaVersion");
            Check(Type(version) == "number" && version.InnerText == "2");
            var e = new ShoppingEvent {
                Space = StringValue(Get(f, "spaceId"), false), Id = StringValue(Get(f, "eventId"), false),
                List = StringValue(Get(f, "listId"), false), Item = StringValue(Get(f, "itemId"), true),
                Parents = ArrayValue(Get(f, "parents"), 64)
            };
            var p = Fields(Get(f, "patch"), "title", "quantity", "purchased", "deleted", "place", "observed", "after");
            if (p.ContainsKey("title")) e.Title = StringValue(p["title"], false);
            if (p.ContainsKey("quantity")) e.Quantity = StringValue(p["quantity"], false);
            if (p.ContainsKey("purchased")) e.Purchased = Bool(p["purchased"]);
            if (p.ContainsKey("deleted")) e.Deleted = Bool(p["deleted"]);
            if (p.ContainsKey("observed")) e.Observed = ArrayValue(p["observed"], 1024);
            if (p.ContainsKey("after")) e.After = ArrayValue(p["after"], 64);
            if (p.ContainsKey("place"))
            {
                var a = Fields(p["place"], "left", "right");
                e.Placement = new Place(StringValue(Get(a, "left"), true), StringValue(Get(a, "right"), true));
            }
            ShoppingGraph.Validate(e, space);
            Check(name == Prefix + e.Id + ".json");
            return e;
        }
    }
}
