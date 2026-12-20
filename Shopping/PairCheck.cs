// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Net;
using System.Linq;
using System.Text;

namespace AppShelf.Shopping
{
    // Only three public synthetic flags. This probe never grants SharedListAccess.
    internal sealed class PairCheck
    {
        internal enum Operation { Refresh, Start, Egg, Milk, Bread }
        internal enum Failure { Connection, Permission, Missing, Unexpected, Collision, Changed, Network }
        internal sealed class Problem : Exception
        {
            internal readonly Failure Reason;
            internal Problem(Failure reason) { Reason = reason; }
        }
        internal sealed class Response
        {
            internal readonly int Status;
            internal readonly byte[] Data;
            internal Response(int status, byte[] data) { Status = status; Data = data; }
        }
        internal delegate Response Send(string verb, Uri address, Uri destination, byte[] content);
        private const string Marker = "pair-v1.txt";
        private static readonly string[] Products = { "egg", "milk", "bread" };
        private readonly string code;
        private readonly Uri folder;
        private readonly Func<bool> current;
        private readonly Send send;

        internal static bool Valid(string value)
        {
            return value != null && value.Length == 12 && value.All(c => c >= '0' && c <= '9');
        }

        internal PairCheck(string personal, string value, Func<bool> live, Send transport)
        {
            Uri source;
            if (!Valid(value) || !Uri.TryCreate(personal, UriKind.Absolute, out source) ||
                source.Scheme != "https" || source.Port != 443 ||
                !String.Equals(source.Host, "webdav.cloud.mail.ru", StringComparison.OrdinalIgnoreCase) ||
                source.UserInfo != "" || source.Query != "" || source.Fragment != "")
                throw new Problem(Failure.Connection);
            string path = Uri.UnescapeDataString(source.AbsolutePath);
            if (path.IndexOfAny(new[]{ '%', '\\' }) >= 0) throw new Problem(Failure.Connection);
            string root = path.Trim('/').Split('/')[0].Trim();
            if (root.Length == 0 || root == "." || root == ".." ||
                String.Equals(root, "AS-Test-" + value, StringComparison.OrdinalIgnoreCase))
                throw new Problem(Failure.Connection);
            folder = new Uri("https://webdav.cloud.mail.ru/AS-Test-" + value + "/");
            code = value;
            current = live;
            send = transport;
        }

        private Response Request(string verb, string name, string destination, byte[] data)
        {
            if (!current()) throw new Problem(Failure.Changed);
            Response reply = send(verb, new Uri(folder, name),
                destination == null ? null : new Uri(folder, destination), data);
            if (!current()) throw new Problem(Failure.Changed);
            if (reply.Status == 401 || reply.Status == 403) throw new Problem(Failure.Permission);
            if (reply.Status >= 500 || reply.Status == 429) throw new Problem(Failure.Network);
            return reply;
        }

        private byte[] Bytes(string label) { return Encoding.ASCII.GetBytes("AS-TEST-1 " + code + " " + label); }

        private bool Read(string file, string label, Failure mismatch = Failure.Unexpected)
        {
            var reply = Request("GET", file, null, null);
            if (reply.Status == 404) return false;
            if (reply.Status != 200 || reply.Data == null || !Bytes(label).SequenceEqual(reply.Data))
                throw new Problem(mismatch);
            return true;
        }

        private void MarkerRequired()
        {
            if (!Read(Marker, "ready")) throw new Problem(Failure.Missing);
        }

        private string Stage(string label)
        {
            var name = "s-" + Guid.NewGuid().ToString("N") + ".txt";
            if (Request("PUT", name, null, Bytes(label)).Status != 201 || !Read(name, label))
                throw new Problem(Failure.Unexpected);
            return name;
        }

        private void Create(string file, string label)
        {
            // Mail.ru may ignore If-None-Match on PUT. Never PUT a named flag.
            string first = Stage(label);
            string second = Stage("probe");
            string scratch = "c-" + Guid.NewGuid().ToString("N") + ".txt";
            if (Request("MOVE", first, scratch, null).Status != 201 ||
                Request("MOVE", second, scratch, null).Status != 412 || !Read(scratch, label, Failure.Collision))
                throw new Problem(Failure.Collision);
            if (file != Marker) MarkerRequired();
            int result = Request("MOVE", scratch, file, null).Status;
            if ((result != 201 && result != 412) || !Read(file, label))
                throw new Problem(Failure.Unexpected);
        }

        private bool[] Snapshot(bool[] prior)
        {
            var flags = Products.Select(p => Read(p + ".txt", p)).ToArray();
            MarkerRequired();
            if (prior != null && (prior.Length != flags.Length ||
                prior.Where((marked, i) => marked && !flags[i]).Any()))
                throw new Problem(Failure.Unexpected);
            return flags;
        }

        internal bool[] Run(Operation op, bool[] previous = null)
        {
            if (!Enum.IsDefined(typeof(Operation), op)) throw new ArgumentOutOfRangeException("op");
            if (op == Operation.Start)
            {
                if (!Read(Marker, "ready")) Create(Marker, "ready");
            }
            MarkerRequired();
            bool[] flags = Snapshot(previous);
            if (op != Operation.Start && op != Operation.Refresh)
            {
                int index = (int)op - (int)Operation.Egg;
                if (!flags[index])
                {
                    string item = Products[index];
                    Create(item + ".txt", item);
                    flags[index] = true;
                    flags = Snapshot(flags);
                }
            }
            return flags;
        }

        internal static Response Http(string auth, string verb, Uri address, Uri destination, byte[] content)
        {
            var req = (HttpWebRequest)WebRequest.Create(address);
            req.Method = verb;
            req.AllowAutoRedirect = false;
            req.Timeout = req.ReadWriteTimeout = 12000;
            req.CachePolicy = new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.NoCacheNoStore);
            req.Headers["Authorization"] = auth;
            req.Headers["Cache-Control"] = "no-cache";
            if (verb == "MOVE")
            {
                req.Headers["Destination"] = destination.AbsoluteUri;
                req.Headers["Overwrite"] = "F";
                req.ContentLength = 0;
            }
            if (content != null)
            {
                req.Headers["If-None-Match"] = "*";
                req.ContentType = "text/plain; charset=utf-8";
                req.ContentLength = content.Length;
                using (var output = req.GetRequestStream()) output.Write(content, 0, content.Length);
            }
            HttpWebResponse response;
            try { response = (HttpWebResponse)req.GetResponse(); }
            catch (WebException ex)
            {
                response = ex.Response as HttpWebResponse;
                if (response == null) throw new Problem(Failure.Network);
            }
            using (response)
            {
                int status = (int)response.StatusCode;
                if (verb != "GET" || status != 200) return new Response(status, null);
                const int max = 128;
                if (response.ContentLength > max) throw new Problem(Failure.Unexpected);
                using (var stream = response.GetResponseStream())
                using (var buffer = new MemoryStream())
                {
                    byte[] bytes = new byte[max + 1];
                    int count;
                    while ((count = stream.Read(bytes, 0, bytes.Length)) > 0)
                    {
                        if (buffer.Length + count > max) throw new Problem(Failure.Unexpected);
                        buffer.Write(bytes, 0, count);
                    }
                    if (response.ContentLength >= 0 && response.ContentLength != buffer.Length)
                        throw new Problem(Failure.Unexpected);
                    return new Response(status, buffer.ToArray());
                }
            }
        }
    }
}
