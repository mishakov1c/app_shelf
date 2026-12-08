// Language-independent plugin RPC over a child process's redirected binary streams.
// No listener, network connection, assembly loading or process launch in this layer.
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace AppShelf
{
    [DataContract]
    internal sealed class PluginCommand
    {
        [DataMember(Name = "id", IsRequired = true)] public string Id { get; set; }
        [DataMember(Name = "label", IsRequired = true)] public string Label { get; set; }
    }

    [DataContract]
    internal sealed class PluginNotice
    {
        [DataMember(Name = "title", IsRequired = true)] public string Title { get; set; }
        [DataMember(Name = "message", IsRequired = true)] public string Message { get; set; }
    }

    // Declarative snapshots only: the host owns layout and renders plain text.
    [DataContract]
    internal sealed class PluginWidget
    {
        [DataMember(Name = "id", IsRequired = true)] public string Id { get; set; }
        [DataMember(Name = "title", IsRequired = true)] public string Title { get; set; }
        [DataMember(Name = "kind", IsRequired = true)] public string Kind { get; set; }
        [DataMember(Name = "elements", IsRequired = true)] public PluginWidgetElement[] Elements { get; set; }
        [DataMember(Name = "layouts", EmitDefaultValue = false)] public PluginWidgetLayout[] Layouts { get; set; }
        [DataMember(Name = "defaultSize", EmitDefaultValue = false)] public string DefaultSize { get; set; }
        [DataMember(Name = "hideIndicatorTitle", EmitDefaultValue = false)] public bool HideIndicatorTitle { get; set; }

        internal string PreferredSize { get { return DefaultSize ?? (Kind == "tile" ? "quarter" : "full"); } }
        internal bool SupportsSize(string size)
        {
            return Kind != "indicator" && IsGroupSize(size) &&
                (Layouts == null || Array.Exists(Layouts, delegate(PluginWidgetLayout layout) { return layout.Size == size; }));
        }
        internal static bool IsGroupSize(string size)
        {
            return size == "full" || size == "half-horizontal" || size == "half-vertical" || size == "quarter";
        }
        internal PluginWidget ForSize(string size)
        {
            if (!SupportsSize(size)) throw new ArgumentException("Unsupported widget size.", "size");
            PluginWidgetLayout layout = Layouts == null ? null : Array.Find(Layouts,
                delegate(PluginWidgetLayout item) { return item.Size == size; });
            return new PluginWidget { Id = Id, Title = Title, Kind = size == "quarter" ? "tile" : "card",
                Elements = layout == null ? Elements : layout.Elements };
        }
    }

    [DataContract]
    internal sealed class PluginWidgetLayout
    {
        [DataMember(Name = "size", IsRequired = true)] public string Size { get; set; }
        [DataMember(Name = "elements", IsRequired = true)] public PluginWidgetElement[] Elements { get; set; }
    }

    [DataContract]
    internal sealed class PluginWidgetElement
    {
        [DataMember(Name = "type", IsRequired = true)] public string Type { get; set; }
        [DataMember(Name = "label", IsRequired = true)] public string Label { get; set; }
        [DataMember(Name = "value", EmitDefaultValue = false)] public string Value { get; set; }
        [DataMember(Name = "percent", EmitDefaultValue = false)] public double? Percent { get; set; }
        [DataMember(Name = "commandId", EmitDefaultValue = false)] public string CommandId { get; set; }
    }

    [DataContract]
    internal sealed class PluginReminderSchedule
    {
        [DataMember(Name = "repeat", IsRequired = true)] public string Repeat { get; set; }
        [DataMember(Name = "repeatHours", EmitDefaultValue = false)] public int? RepeatHours { get; set; }
        [DataMember(Name = "repeatWeekdays", EmitDefaultValue = false)] public int? RepeatWeekdays { get; set; }
        [DataMember(Name = "quietStartHour", EmitDefaultValue = false)] public int? QuietStartHour { get; set; }
        [DataMember(Name = "quietEndHour", EmitDefaultValue = false)] public int? QuietEndHour { get; set; }
    }

    // Bounded snapshot of stored occurrences for the current local day.
    // Series editing is explicit; detached occurrences have no editable schedule.
    [DataContract]
    internal sealed class PluginReminderRow
    {
        [DataMember(Name = "id", IsRequired = true)] public string Id { get; set; }
        [DataMember(Name = "title", IsRequired = true)] public string Title { get; set; }
        [DataMember(Name = "dueLocal", IsRequired = true)] public string DueLocal { get; set; }
        [DataMember(Name = "repeat", IsRequired = true)] public string Repeat { get; set; }
        [DataMember(Name = "completed", IsRequired = true)] public bool Completed { get; set; }
        [DataMember(Name = "skipped", EmitDefaultValue = false)] public bool Skipped { get; set; }
        [DataMember(Name = "scheduled", IsRequired = true)] public bool Scheduled { get; set; }
        [DataMember(Name = "schedule", EmitDefaultValue = false)] public PluginReminderSchedule Schedule { get; set; }
        [DataMember(Name = "seriesId", EmitDefaultValue = false)] public string SeriesId { get; set; }
        [DataMember(Name = "projected", EmitDefaultValue = false)] public bool Projected { get; set; }
    }

    [DataContract]
    internal sealed class PluginReminderPage
    {
        internal const int PageSize = 16;
        [DataMember(Name = "revision", IsRequired = true)] public string Revision { get; set; }
        [DataMember(Name = "date", IsRequired = true)] public string Date { get; set; }
        [DataMember(Name = "available", IsRequired = true)] public bool Available { get; set; }
        [DataMember(Name = "supportsSkip", EmitDefaultValue = false)] public bool SupportsSkip { get; set; }
        [DataMember(Name = "offset", IsRequired = true)] public int Offset { get; set; }
        [DataMember(Name = "total", IsRequired = true)] public int Total { get; set; }
        [DataMember(Name = "rows", IsRequired = true)] public PluginReminderRow[] Rows { get; set; }
    }

    internal sealed class PluginReminderSnapshot
    {
        internal string Revision { get; set; }
        internal string Date { get; set; }
        internal bool Available { get; set; }
        internal PluginReminderRow[] Rows { get; set; }

        internal PluginReminderPage Page(int offset)
        {
            if (offset < 0 || offset > Rows.Length) throw new ArgumentOutOfRangeException("offset");
            int count = Math.Min(PluginReminderPage.PageSize, Rows.Length - offset);
            PluginReminderRow[] page = new PluginReminderRow[count];
            Array.Copy(Rows, offset, page, 0, count);
            return new PluginReminderPage { Revision = Revision, Date = Date, Available = Available,
                Offset = offset, Total = Rows.Length, Rows = page, SupportsSkip = true };
        }
    }

    [DataContract]
    internal sealed class PluginReminderAction
    {
        [DataMember(Name = "sequence", IsRequired = true)] public int Sequence { get; set; }
        [DataMember(Name = "revision", IsRequired = true)] public string Revision { get; set; }
        [DataMember(Name = "action", IsRequired = true)] public string Action { get; set; }
        [DataMember(Name = "ids", EmitDefaultValue = false)] public string[] Ids { get; set; }
        [DataMember(Name = "title", EmitDefaultValue = false)] public string Title { get; set; }
        [DataMember(Name = "dueLocal", EmitDefaultValue = false)] public string DueLocal { get; set; }
        [DataMember(Name = "schedule", EmitDefaultValue = false)] public PluginReminderSchedule Schedule { get; set; }
    }

    [DataContract]
    internal sealed class PluginReminderResult
    {
        [DataMember(Name = "sequence", IsRequired = true)] public int Sequence { get; set; }
        [DataMember(Name = "status", IsRequired = true)] public string Status { get; set; }
        [DataMember(Name = "createdId", EmitDefaultValue = false)] public string CreatedId { get; set; }
    }

    [DataContract]
    internal sealed class PluginHistoryQuery
    {
        internal const int PageSize=8;
        [DataMember(Name="sequence",IsRequired=true)] public int Sequence { get; set; }
        [DataMember(Name="from",IsRequired=true)] public string From { get; set; }
        [DataMember(Name="until",IsRequired=true)] public string Until { get; set; }
        [DataMember(Name="seriesId",EmitDefaultValue=false)] public string SeriesId { get; set; }
        [DataMember(Name="rowOffset",EmitDefaultValue=false)] public int RowOffset { get; set; }
        [DataMember(Name="seriesOffset",EmitDefaultValue=false)] public int SeriesOffset { get; set; }
        [DataMember(Name="revision",EmitDefaultValue=false)] public string Revision { get; set; }
    }

    [DataContract]
    internal sealed class PluginHistoryCount
    {
        [DataMember(Name="key")] public string Key { get; set; }
        [DataMember(Name="completed")] public long Completed { get; set; }
        [DataMember(Name="skipped")] public long Skipped { get; set; }
    }

    [DataContract]
    internal sealed class PluginHistoryRow
    {
        [DataMember(Name="id")] public string Id { get; set; }
        [DataMember(Name="title")] public string Title { get; set; }
        [DataMember(Name="dueLocal")] public string DueLocal { get; set; }
        [DataMember(Name="originalDueLocal",EmitDefaultValue=false)] public string OriginalDueLocal { get; set; }
        [DataMember(Name="completedLocal",EmitDefaultValue=false)] public string CompletedLocal { get; set; }
        [DataMember(Name="skipReason",EmitDefaultValue=false)] public string SkipReason { get; set; }
        [DataMember(Name="seriesId",EmitDefaultValue=false)] public string SeriesId { get; set; }
        [DataMember(Name="occurrenceRepeat",EmitDefaultValue=false)] public string OccurrenceRepeat { get; set; }
        [DataMember(Name="skipped")] public bool Skipped { get; set; }
    }

    [DataContract]
    internal sealed class PluginHistoryResult
    {
        [DataMember(Name="sequence")] public int Sequence { get; set; }
        [DataMember(Name="status")] public string Status { get; set; }
        [DataMember(Name="revision",EmitDefaultValue=false)] public string Revision { get; set; }
        [DataMember(Name="historyStartedLocal",EmitDefaultValue=false)] public string HistoryStartedLocal { get; set; }
        [DataMember(Name="reconciledUntil",EmitDefaultValue=false)] public string ReconciledUntil { get; set; }
        [DataMember(Name="completed")] public long Completed { get; set; }
        [DataMember(Name="skipped")] public long Skipped { get; set; }
        [DataMember(Name="days",EmitDefaultValue=false)] public PluginHistoryCount[] Days { get; set; }
        [DataMember(Name="series",EmitDefaultValue=false)] public PluginHistoryCount[] Series { get; set; }
        [DataMember(Name="rows",EmitDefaultValue=false)] public PluginHistoryRow[] Rows { get; set; }
        [DataMember(Name="moreRows")] public bool MoreRows { get; set; }
        [DataMember(Name="moreSeries")] public bool MoreSeries { get; set; }
    }

    [DataContract]
    internal sealed class PluginRequest
    {
        [DataMember(Name = "apiVersion", IsRequired = true)] public int ApiVersion { get; set; }
        [DataMember(Name = "id", IsRequired = true)] public int Id { get; set; }
        [DataMember(Name = "method", IsRequired = true)] public string Method { get; set; }
        [DataMember(Name = "pluginId", EmitDefaultValue = false)] public string PluginId { get; set; }
        [DataMember(Name = "pluginVersion", EmitDefaultValue = false)] public string PluginVersion { get; set; }
        [DataMember(Name = "locale", EmitDefaultValue = false)] public string Locale { get; set; }
        [DataMember(Name = "dataDirectory", EmitDefaultValue = false)] public string DataDirectory { get; set; }
        [DataMember(Name = "commandId", EmitDefaultValue = false)] public string CommandId { get; set; }
        [DataMember(Name = "reminderPage", EmitDefaultValue = false)] public PluginReminderPage ReminderPage { get; set; }
        [DataMember(Name = "reminderRevision", EmitDefaultValue = false)] public string ReminderRevision { get; set; }
        [DataMember(Name="historyResult",EmitDefaultValue=false)] public PluginHistoryResult HistoryResult { get; set; }
        [DataMember(Name = "reminderResult", EmitDefaultValue = false)] public PluginReminderResult ReminderResult { get; set; }
    }

    [DataContract]
    internal sealed class PluginResponse
    {
        [DataMember(Name = "apiVersion", IsRequired = true)] public int ApiVersion { get; set; }
        [DataMember(Name = "id", IsRequired = true)] public int Id { get; set; }
        [DataMember(Name = "ok", IsRequired = true)] public bool Ok { get; set; }
        [DataMember(Name = "pluginId", EmitDefaultValue = false)] public string PluginId { get; set; }
        [DataMember(Name = "pluginVersion", EmitDefaultValue = false)] public string PluginVersion { get; set; }
        [DataMember(Name = "commands", EmitDefaultValue = false)] public PluginCommand[] Commands { get; set; }
        [DataMember(Name = "notifications", EmitDefaultValue = false)] public PluginNotice[] Notifications { get; set; }
        [DataMember(Name = "widgets", EmitDefaultValue = false)] public PluginWidget[] Widgets { get; set; }
        [DataMember(Name = "error", EmitDefaultValue = false)] public string Error { get; set; }
        [DataMember(Name = "reminderRevision", EmitDefaultValue = false)] public string ReminderRevision { get; set; }
        [DataMember(Name="historyQuery",EmitDefaultValue=false)] public PluginHistoryQuery HistoryQuery { get; set; }
        [DataMember(Name = "reminderAction", EmitDefaultValue = false)] public PluginReminderAction ReminderAction { get; set; }
    }

    internal static class PluginFrame
    {
        internal const int MaxPayload = 64 * 1024;
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        private static void ReadExact(Stream stream, byte[] bytes)
        {
            int offset = 0;
            while (offset < bytes.Length)
            {
                int read = stream.Read(bytes, offset, bytes.Length - offset);
                if (read <= 0) throw new EndOfStreamException("Plugin connection closed.");
                offset += read;
            }
        }

        internal static T Read<T>(Stream stream) where T : class
        {
            byte[] header = new byte[4];
            ReadExact(stream, header);
            uint size = (uint)header[0] | ((uint)header[1] << 8) |
                ((uint)header[2] << 16) | ((uint)header[3] << 24);
            if (size == 0 || size > MaxPayload) throw new InvalidDataException("Invalid plugin frame length.");
            byte[] payload = new byte[(int)size];
            ReadExact(stream, payload);
            try
            {
                string json = StrictUtf8.GetString(payload).Trim();
                if (json.Length < 2 || json[0] != '{' || json[json.Length - 1] != '}')
                    throw new InvalidDataException("Plugin frame must be a JSON object.");
                using (MemoryStream input = new MemoryStream(payload, false))
                {
                    T value = (T)new DataContractJsonSerializer(typeof(T)).ReadObject(input);
                    if (value == null) throw new InvalidDataException("Empty plugin message.");
                    return value;
                }
            }
            catch (DecoderFallbackException error) { throw new InvalidDataException("Invalid plugin UTF-8.", error); }
            catch (SerializationException error) { throw new InvalidDataException("Invalid plugin JSON.", error); }
        }

        internal static void Write<T>(Stream stream, T message) where T : class
        {
            byte[] payload;
            using (MemoryStream output = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(T)).WriteObject(output, message);
                if (output.Length == 0 || output.Length > MaxPayload)
                    throw new InvalidDataException("Invalid outgoing plugin frame length.");
                payload = output.ToArray();
            }
            int size = payload.Length;
            byte[] header = { (byte)size, (byte)(size >> 8), (byte)(size >> 16), (byte)(size >> 24) };
            stream.Write(header, 0, header.Length);
            stream.Write(payload, 0, payload.Length);
            stream.Flush();
        }
    }

    internal sealed class PluginRemoteException : IOException
    {
        internal PluginRemoteException(string message) : base(message) { }
    }

    // Time used for IPC deadlines. Working time excludes OS sleep/hibernation;
    // total time (biased tick count) includes it. Tests can inject a controlled clock.
    internal interface IPluginTimeSource
    {
        long WorkingMilliseconds { get; }
        long TotalMilliseconds { get; }
    }

    internal sealed class SystemPluginTimeSource : IPluginTimeSource
    {
        internal static readonly SystemPluginTimeSource Instance = new SystemPluginTimeSource();
        private static bool unbiasedUnavailable;

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool QueryUnbiasedInterruptTime(out ulong unbiasedTime);

        [DllImport("kernel32.dll")]
        private static extern ulong GetTickCount64();

        public long WorkingMilliseconds
        {
            get
            {
                if (!unbiasedUnavailable)
                {
                    try
                    {
                        ulong value;
                        if (QueryUnbiasedInterruptTime(out value)) return (long)(value / 10000UL);
                    }
                    catch (EntryPointNotFoundException) { unbiasedUnavailable = true; }
                    catch (DllNotFoundException) { unbiasedUnavailable = true; }
                }
                return (long)GetTickCount64();
            }
        }

        public long TotalMilliseconds { get { return (long)GetTickCount64(); } }
    }

    // A timeout carries enough host-generated detail for diagnostics and for
    // distinguishing a deadline that merely crossed OS sleep from a live hang.
    internal sealed class PluginRequestTimeoutException : TimeoutException
    {
        internal string Method { get; private set; }
        internal int RequestId { get; private set; }
        internal int TimeoutMilliseconds { get; private set; }
        internal long WorkingMilliseconds { get; private set; }
        internal long SleptMilliseconds { get; private set; }
        internal bool ResumeGraceApplied { get; private set; }
        internal DateTime StartedUtc { get; private set; }
        internal DateTime FinishedUtc { get; private set; }
        internal bool CrossedSleep
        {
            get { return SleptMilliseconds >= PluginProtocolSession.SleepThresholdMilliseconds; }
        }

        internal PluginRequestTimeoutException(string method, int requestId, int timeoutMilliseconds,
            long workingMilliseconds, long sleptMilliseconds, bool resumeGraceApplied,
            DateTime startedUtc, DateTime finishedUtc)
            : base("Plugin request timed out.")
        {
            Method = method;
            RequestId = requestId;
            TimeoutMilliseconds = timeoutMilliseconds;
            WorkingMilliseconds = workingMilliseconds;
            SleptMilliseconds = sleptMilliseconds;
            ResumeGraceApplied = resumeGraceApplied;
            StartedUtc = startedUtc;
            FinishedUtc = finishedUtc;
        }
    }

    // Exactly one request in flight. Transport owner must terminate/close the child
    // on abort, including a child blocked in a read/write. Never reuse a failed stream.
    internal sealed class PluginProtocolSession
    {
        internal const int ApiVersion = 1;
        internal const int PollMilliseconds = 500;
        internal const int SleepThresholdMilliseconds = 2000;
        internal const int ResumeGraceMilliseconds = 15000;
        private readonly Stream send;
        private readonly Stream receive;
        private readonly Action abortTransport;
        private readonly string expectedId;
        private readonly string expectedVersion;
        private readonly HashSet<string> capabilities;
        private readonly HashSet<string> commands = new HashSet<string>(StringComparer.Ordinal);
        private readonly IPluginTimeSource timeSource;
        private static readonly Regex CommandId = new Regex(@"\A[a-z][a-z0-9_.-]{0,63}\z", RegexOptions.CultureInvariant);
        private int busy;
        private int failed;
        private int nextId;
        private bool ready;
        private bool stopped;
        private bool backgroundStarted;

        internal PluginProtocolSession(Stream send, Stream receive, Action abortTransport,
            string pluginId, string pluginVersion, IEnumerable<string> declaredCapabilities)
            : this(send, receive, abortTransport, pluginId, pluginVersion,
                declaredCapabilities, SystemPluginTimeSource.Instance) { }

        internal PluginProtocolSession(Stream send, Stream receive, Action abortTransport,
            string pluginId, string pluginVersion, IEnumerable<string> declaredCapabilities,
            IPluginTimeSource timeSource)
        {
            if (send == null || !send.CanWrite || receive == null || !receive.CanRead ||
                abortTransport == null || String.IsNullOrWhiteSpace(pluginId) ||
                String.IsNullOrWhiteSpace(pluginVersion) || declaredCapabilities == null ||
                timeSource == null)
                throw new ArgumentException("Invalid plugin connection.");
            this.send = send; this.receive = receive; this.abortTransport = abortTransport;
            expectedId = pluginId; expectedVersion = pluginVersion;
            this.timeSource = timeSource;
            capabilities = new HashSet<string>(declaredCapabilities, StringComparer.Ordinal);
        }

        internal bool Failed { get { return Interlocked.CompareExchange(ref failed, 0, 0) != 0; } }

        private void Abort()
        {
            if (Interlocked.Exchange(ref failed, 1) == 0)
            {
                // Nonblocking owner callback: terminate the owned process and close the pipes.
                try { abortTransport(); } catch (Exception) { }
            }
        }

        private static bool TextWithin(string value, int max)
        {
            return !String.IsNullOrWhiteSpace(value) && value.Length <= max &&
                value.IndexOf('\0') < 0;
        }

        private void ValidateWidgets(PluginWidget[] widgets)
        {
            if (widgets == null || widgets.Length > 8)
                throw new InvalidDataException("Invalid widget snapshot.");
            HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (PluginWidget widget in widgets)
            {
                if (widget == null || widget.Id == null || !CommandId.IsMatch(widget.Id) ||
                    !ids.Add(widget.Id) || !TextWithin(widget.Title, 100) ||
                    (widget.Kind != "card" && widget.Kind != "tile" && widget.Kind != "indicator") ||
                    widget.Elements == null || widget.Elements.Length == 0 || widget.Elements.Length > 12)
                    throw new InvalidDataException("Invalid widget descriptor.");
                if (widget.Kind == "indicator" && widget.Elements.Length > 2)
                    throw new InvalidDataException("Too many indicator elements.");
                ValidateWidgetElements(widget.Elements);
                if (widget.Kind == "indicator")
                {
                    if (widget.Layouts != null || widget.DefaultSize != null)
                        throw new InvalidDataException("Indicators cannot declare group layouts.");
                    continue;
                }
                if (widget.Layouts != null)
                {
                    if (widget.Layouts.Length == 0 || widget.Layouts.Length > 4)
                        throw new InvalidDataException("Invalid widget layout count.");
                    HashSet<string> sizes = new HashSet<string>(StringComparer.Ordinal);
                    foreach (PluginWidgetLayout layout in widget.Layouts)
                    {
                        if (layout == null || !PluginWidget.IsGroupSize(layout.Size) || !sizes.Add(layout.Size))
                            throw new InvalidDataException("Invalid or duplicate widget size.");
                        ValidateWidgetElements(layout.Elements);
                    }
                    if (widget.DefaultSize == null || !sizes.Contains(widget.DefaultSize))
                        throw new InvalidDataException("Widget default size is not declared.");
                }
                else if (widget.DefaultSize != null && !PluginWidget.IsGroupSize(widget.DefaultSize))
                    throw new InvalidDataException("Invalid widget default size.");
            }
        }

        private void ValidateWidgetElements(PluginWidgetElement[] elements)
        {
            if (elements == null || elements.Length == 0 || elements.Length > 12)
                throw new InvalidDataException("Invalid widget elements.");
            foreach (PluginWidgetElement element in elements)
            {
                if (element == null || !TextWithin(element.Label, 240))
                    throw new InvalidDataException("Invalid widget element.");
                bool hasValue = element.Value != null, hasPercent = element.Percent.HasValue,
                    hasCommand = element.CommandId != null;
                switch (element.Type)
                {
                    case "text":
                        if (hasValue || hasPercent || hasCommand) throw new InvalidDataException("Invalid text element.");
                        break;
                    case "metric":
                        if (!TextWithin(element.Value, 100) || hasPercent || hasCommand)
                            throw new InvalidDataException("Invalid metric element.");
                        break;
                    case "progress":
                        if (hasValue || hasCommand || !hasPercent || Double.IsNaN(element.Percent.Value) ||
                            Double.IsInfinity(element.Percent.Value) || element.Percent.Value < 0 || element.Percent.Value > 100)
                            throw new InvalidDataException("Invalid progress element.");
                        break;
                    case "action":
                        if (hasValue || hasPercent || !hasCommand || !commands.Contains(element.CommandId))
                            throw new InvalidDataException("Unknown widget action.");
                        break;
                    default: throw new InvalidDataException("Unknown widget element type.");
                }
            }
        }

        private void ValidateResponse(PluginRequest request, PluginResponse reply)
        {
            if (reply.ApiVersion != ApiVersion || reply.Id != request.Id)
                throw new InvalidDataException("Plugin response version or request ID mismatch.");
            if (!reply.Ok)
            {
                if (!TextWithin(reply.Error, 1000) || reply.Commands != null ||
                    reply.Notifications != null || reply.Widgets != null || reply.PluginId != null || reply.PluginVersion != null ||
                    reply.ReminderRevision != null || reply.ReminderAction != null || reply.HistoryQuery != null)
                    throw new InvalidDataException("Invalid plugin error response.");
                return;
            }
            if (reply.Error != null) throw new InvalidDataException("Unexpected plugin error.");
            if (request.Method == "syncReminders")
            {
                if (reply.ReminderRevision != request.ReminderPage.Revision)
                    throw new InvalidDataException("Reminder revision acknowledgement mismatch.");
            }
            else if (reply.ReminderRevision != null)
                throw new InvalidDataException("Unexpected reminder acknowledgement.");
            if (request.Method == "pollReminderActions")
            {
                if (reply.ReminderAction != null && !IsValidReminderAction(reply.ReminderAction))
                    throw new InvalidDataException("Invalid reminder action.");
            }
            else if (reply.ReminderAction != null)
                throw new InvalidDataException("Unexpected reminder action.");
            if (request.Method == "pollReminderHistory")
            {
                if (reply.HistoryQuery != null && !IsValidHistoryQuery(reply.HistoryQuery))
                    throw new InvalidDataException("Invalid reminder history query.");
            }
            else if (reply.HistoryQuery != null)
                throw new InvalidDataException("Unexpected reminder history query.");
            if (request.Method == "getWidgets") ValidateWidgets(reply.Widgets);
            else if (reply.Widgets != null) throw new InvalidDataException("Unexpected plugin widgets.");
            if (request.Method == "hello")
            {
                if (reply.PluginId != expectedId || reply.PluginVersion != expectedVersion ||
                    reply.Notifications != null)
                    throw new InvalidDataException("Plugin handshake identity mismatch.");
                PluginCommand[] advertised = reply.Commands ?? new PluginCommand[0];
                if (advertised.Length > 32 || (advertised.Length != 0 &&
                    !capabilities.Contains("command") && !capabilities.Contains("window")))
                    throw new InvalidDataException("Unexpected plugin commands.");
                HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
                foreach (PluginCommand item in advertised)
                {
                    if (item == null || item.Id == null || !CommandId.IsMatch(item.Id) ||
                        !TextWithin(item.Label, 100) || !ids.Add(item.Id))
                        throw new InvalidDataException("Invalid or duplicate plugin command.");
                }
            }
            else
            {
                if (reply.PluginId != null || reply.PluginVersion != null || reply.Commands != null)
                    throw new InvalidDataException("Unexpected plugin identity or commands.");
                if (request.Method != "poll" && reply.Notifications != null)
                    throw new InvalidDataException("Unexpected plugin notifications.");
                if (reply.Notifications != null)
                {
                    if (reply.Notifications.Length > 16)
                        throw new InvalidDataException("Too many plugin notifications.");
                    foreach (PluginNotice notice in reply.Notifications)
                        if (notice == null || !TextWithin(notice.Title, 100) || !TextWithin(notice.Message, 1000))
                            throw new InvalidDataException("Invalid plugin notification.");
                }
            }
        }

        private void CheckRequest(PluginRequest request)
        {
            if (Failed || stopped) throw new InvalidOperationException("Plugin session is closed.");
            if (request.Method == "hello")
            {
                if (ready || !TextWithin(request.Locale, 64) || !TextWithin(request.DataDirectory, 4096))
                    throw new InvalidOperationException("Invalid plugin handshake request.");
                return;
            }
            if (!ready) throw new InvalidOperationException("Plugin handshake required.");
            switch (request.Method)
            {
                case "invoke":
                    if (request.CommandId == null || !commands.Contains(request.CommandId))
                        throw new InvalidOperationException("Unknown plugin command.");
                    break;
                case "settings":
                    if (!capabilities.Contains("settings")) throw new InvalidOperationException("Plugin has no settings.");
                    break;
                case "startBackground":
                    if (!capabilities.Contains("background") || backgroundStarted)
                        throw new InvalidOperationException("Invalid background start.");
                    break;
                case "poll":
                    if (!capabilities.Contains("notification")) throw new InvalidOperationException("Plugin has no notifications.");
                    break;
                case "getWidgets":
                    if (!capabilities.Contains("widget")) throw new InvalidOperationException("Plugin has no widgets.");
                    break;
                case "syncReminders":
                    if (!capabilities.Contains("reminders.read"))
                        throw new InvalidOperationException("Plugin has no reminder read capability.");
                    ValidateReminderPage(request.ReminderPage);
                    break;
                case "pollReminderActions":
                    if (!capabilities.Contains("reminders.read") || !capabilities.Contains("reminders.write") ||
                        !TextWithin(request.ReminderRevision, 128))
                        throw new InvalidOperationException("Plugin has no reminder write capability or revision.");
                    break;
                case "pollReminderHistory":
                    if (!capabilities.Contains("reminders.read") || !capabilities.Contains("reminders.history"))
                        throw new InvalidOperationException("Plugin has no reminder history capability.");
                    break;
                case "deliverReminderHistory":
                    if (!capabilities.Contains("reminders.read") || !capabilities.Contains("reminders.history") ||
                        request.HistoryResult == null || request.HistoryResult.Sequence < 1)
                        throw new InvalidOperationException("Invalid reminder history result or capability.");
                    break;
                case "ping":
                case "shutdown": break;
                default: throw new InvalidOperationException("Unknown plugin method.");
            }
        }

        internal static bool TryHistoryDate(string value,out DateTime date)
        {
            return DateTime.TryParseExact(value,"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None,out date);
        }
        internal static bool IsValidHistoryQuery(PluginHistoryQuery query)
        {
            DateTime from, until; long revision;
            return query!=null && query.Sequence>0 && TryHistoryDate(query.From,out from) &&
                TryHistoryDate(query.Until,out until) && until>from && (until-from).TotalDays<=366 &&
                query.RowOffset>=0 && query.SeriesOffset>=0 &&
                (query.SeriesId==null || TextWithin(query.SeriesId,128)) &&
                (query.Revision==null ? query.RowOffset==0 && query.SeriesOffset==0 :
                    Int64.TryParse(query.Revision,System.Globalization.NumberStyles.None,
                        System.Globalization.CultureInfo.InvariantCulture,out revision) && revision>0 &&
                        revision.ToString(System.Globalization.CultureInfo.InvariantCulture)==query.Revision);
        }
        internal static bool HistoryTextWithin(string value,int max)
        {
            return TextWithin(value,max);
        }
        internal Task<PluginResponse> PollReminderHistoryAsync(int timeoutMs,CancellationToken cancel)
        {
            return Exchange(new PluginRequest {Method="pollReminderHistory"},timeoutMs,cancel);
        }
        internal Task<PluginResponse> DeliverReminderHistoryAsync(PluginHistoryResult result,int timeoutMs,CancellationToken cancel)
        {
            return Exchange(new PluginRequest {Method="deliverReminderHistory",HistoryResult=result},timeoutMs,cancel);
        }

        private static void ValidateReminderPage(PluginReminderPage page)
        {
            DateTime date;
            if (page == null || !TextWithin(page.Revision, 128) ||
                !DateTime.TryParseExact(page.Date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out date) ||
                page.Offset < 0 || page.Total < page.Offset || page.Rows == null ||
                page.Rows.Length != Math.Min(PluginReminderPage.PageSize, page.Total - page.Offset) ||
                (!page.Available && page.Total != 0))
                throw new InvalidOperationException("Invalid reminder page.");
            HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (PluginReminderRow item in page.Rows)
            {
                DateTime due;
                if (item == null || !TextWithin(item.Id, 128) || !ids.Add(item.Id) ||
                    !TextWithin(item.Title, 200) || !TextWithin(item.Repeat, 32) ||
                    !DateTime.TryParseExact(item.DueLocal, "yyyy-MM-dd'T'HH:mm:ss",
                        System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out due) ||
                    due.Date != date.Date || (item.Completed && item.Scheduled) || (item.Skipped && (item.Completed || item.Scheduled || item.Projected)) ||
                    (item.SeriesId != null && !TextWithin(item.SeriesId, 128)) ||
                    (item.Projected && (!item.Scheduled || item.Completed ||
                        item.Repeat == "once" || !TextWithin(item.SeriesId, 128))) ||
                    (item.Schedule != null && (!item.Scheduled || item.Schedule.Repeat != item.Repeat ||
                        !IsValidReminderSchedule(item.Schedule))))
                    throw new InvalidOperationException("Invalid reminder row.");
            }
        }

        internal Task<PluginResponse> SyncRemindersAsync(PluginReminderPage page, int timeoutMs, CancellationToken cancel)
        {
            return Exchange(new PluginRequest { Method = "syncReminders", ReminderPage = page }, timeoutMs, cancel);
        }

        internal static bool IsValidReminderSchedule(PluginReminderSchedule schedule)
        {
            if (schedule == null) return false;
            string mode = schedule.Repeat;
            if (mode != "once" && mode != "hourly" && mode != "daily" && mode != "weekly" &&
                mode != "monthly" && mode != "yearly" && mode != "weekdays" &&
                mode != "weekends" && mode != "custom_weekdays") return false;
            if (mode == "hourly")
            {
                if (!schedule.RepeatHours.HasValue || schedule.RepeatHours.Value < 1 || schedule.RepeatHours.Value > 24)
                    return false;
            }
            else if (schedule.RepeatHours.HasValue) return false;
            if (mode == "custom_weekdays")
            {
                if (!schedule.RepeatWeekdays.HasValue || schedule.RepeatWeekdays.Value < 1 ||
                    schedule.RepeatWeekdays.Value > 127) return false;
            }
            else if (schedule.RepeatWeekdays.HasValue) return false;
            if (schedule.QuietStartHour.HasValue != schedule.QuietEndHour.HasValue) return false;
            if (schedule.QuietStartHour.HasValue &&
                (mode != "hourly" || schedule.QuietStartHour.Value < 0 || schedule.QuietStartHour.Value > 23 ||
                 schedule.QuietEndHour.Value < 0 || schedule.QuietEndHour.Value > 23 ||
                 schedule.QuietStartHour.Value == schedule.QuietEndHour.Value)) return false;
            return true;
        }

        internal static bool IsValidReminderAction(PluginReminderAction action)
        {
            if (action == null || action.Sequence <= 0 || !TextWithin(action.Revision, 128)) return false;
            bool create = action.Action == "create";
            bool rename = action.Action == "rename";
            bool move = action.Action == "reschedule";
            bool edit = action.Action == "editSchedule";
            if (!create && !rename && !move && !edit && action.Action != "complete" && action.Action != "restore" && action.Action != "skip" && action.Action != "skipDay") return false;
            if (action.Schedule != null && ((!create && !edit) || !IsValidReminderSchedule(action.Schedule))) return false;
            if (edit && action.Schedule == null) return false;
            if (create ? action.Ids != null : (action.Ids == null || action.Ids.Length < 1 || action.Ids.Length > 16)) return false;
            if ((rename || edit || action.Action == "skipDay") && action.Ids.Length != 1) return false;
            if (create || rename || edit)
            {
                if (!TextWithin(action.Title, 200)) return false;
            }
            else if (action.Title != null) return false;
            DateTime parsed;
            if (create || move || edit)
            {
                if (!DateTime.TryParseExact(action.DueLocal, "yyyy-MM-dd'T'HH:mm:ss",
                    System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out parsed)) return false;
            }
            else if (action.DueLocal != null) return false;
            if (action.Ids != null)
            {
                HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
                foreach (string id in action.Ids)
                    if (!TextWithin(id, 128) || !ids.Add(id)) return false;
            }
            return true;
        }

        internal Task<PluginResponse> PollReminderActionsAsync(string revision, PluginReminderResult result, int timeoutMs, CancellationToken cancel)
        {
            return Exchange(new PluginRequest { Method = "pollReminderActions", ReminderRevision = revision,
                ReminderResult = result }, timeoutMs, cancel);
        }

        private static void ObserveFault(Task<PluginResponse> io)
        {
            io.ContinueWith(delegate(Task<PluginResponse> task) { GC.KeepAlive(task.Exception); },
                CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted |
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        private async Task<PluginResponse> Exchange(PluginRequest request, int timeoutMs, CancellationToken cancel)
        {
            if (timeoutMs < 1 || timeoutMs > 60000) throw new ArgumentOutOfRangeException("timeoutMs");
            if (Interlocked.CompareExchange(ref busy, 1, 0) != 0)
                throw new InvalidOperationException("Plugin request already in progress.");
            try
            {
                CheckRequest(request);
                cancel.ThrowIfCancellationRequested();
                request.ApiVersion = ApiVersion;
                request.Id = checked(++nextId);
                DateTime requestStartedUtc = DateTime.UtcNow;
                long startedWorking = timeSource.WorkingMilliseconds;
                long startedTotal = timeSource.TotalMilliseconds;
                long deadline = startedWorking + timeoutMs;
                if (deadline < startedWorking) deadline = Int64.MaxValue;
                bool resumeGraceUsed = false;
                // .NET Framework redirected pipes can block on synchronous IO. Run both
                // directions on a worker, and abort the process on timeout/cancellation.
                Task<PluginResponse> io = Task.Run(delegate
                {
                    PluginFrame.Write(send, request);
                    PluginResponse reply = PluginFrame.Read<PluginResponse>(receive);
                    ValidateResponse(request, reply);
                    return reply;
                });
                try
                {
                    while (true)
                    {
                        if (io.IsCompleted) break;
                        long nowWorking = timeSource.WorkingMilliseconds;
                        long remaining = deadline - nowWorking;
                        if (remaining <= 0)
                        {
                            if (io.IsCompleted) break;
                            long totalNow = timeSource.TotalMilliseconds;
                            long sleptNow = (totalNow - startedTotal) - (nowWorking - startedWorking);
                            if (sleptNow < 0) sleptNow = 0;
                            Abort();
                            ObserveFault(io);
                            cancel.ThrowIfCancellationRequested();
                            throw new PluginRequestTimeoutException(request.Method, request.Id, timeoutMs,
                                nowWorking - startedWorking, sleptNow, resumeGraceUsed,
                                requestStartedUtc, DateTime.UtcNow);
                        }
                        using (CancellationTokenSource timer = CancellationTokenSource.CreateLinkedTokenSource(cancel))
                        {
                            Task delay = Task.Delay((int)Math.Min(remaining, (long)PollMilliseconds), timer.Token);
                            Task winner = await Task.WhenAny(io, delay).ConfigureAwait(false);
                            timer.Cancel();
                            if (Object.ReferenceEquals(winner, io) || io.IsCompleted) break;
                            cancel.ThrowIfCancellationRequested();

                            // The biased Windows timer may fire immediately after wake
                            // even though no working time was consumed. Count only awake
                            // time against the deadline and allow one bounded post-wake
                            // grace period for a slow but healthy plugin.
                            long afterWorking = timeSource.WorkingMilliseconds;
                            long afterTotal = timeSource.TotalMilliseconds;
                            long slept = (afterTotal - startedTotal) - (afterWorking - startedWorking);
                            if (slept < 0) slept = 0;
                            if (!resumeGraceUsed && slept >= SleepThresholdMilliseconds)
                            {
                                resumeGraceUsed = true;
                                deadline = afterWorking + ResumeGraceMilliseconds;
                                if (deadline < afterWorking) deadline = Int64.MaxValue;
                                continue;
                            }
                            if (afterWorking < deadline) continue;
                            Abort();
                            ObserveFault(io);
                            cancel.ThrowIfCancellationRequested();
                            throw new PluginRequestTimeoutException(request.Method, request.Id, timeoutMs,
                                afterWorking - startedWorking, slept, resumeGraceUsed,
                                requestStartedUtc, DateTime.UtcNow);
                        }
                    }
                    PluginResponse reply = await io.ConfigureAwait(false);
                    if (!reply.Ok)
                    {
                        if (request.Method == "hello" || request.Method == "shutdown") Abort();
                        throw new PluginRemoteException(reply.Error);
                    }
                    if (request.Method == "hello")
                    {
                        foreach (PluginCommand item in reply.Commands ?? new PluginCommand[0]) commands.Add(item.Id);
                        ready = true;
                    }
                    else if (request.Method == "startBackground") backgroundStarted = true;
                    else if (request.Method == "shutdown") stopped = true;
                    return reply;
                }
                catch (PluginRemoteException) { throw; }
                catch (Exception) { Abort(); throw; }
            }
            finally { Interlocked.Exchange(ref busy, 0); }
        }

        internal Task<PluginResponse> HelloAsync(string locale, string dataDirectory, int timeoutMs, CancellationToken cancel)
        {
            return Exchange(new PluginRequest { Method = "hello", PluginId = expectedId,
                PluginVersion = expectedVersion, Locale = locale, DataDirectory = dataDirectory }, timeoutMs, cancel);
        }

        internal Task<PluginResponse> InvokeAsync(string commandId, int timeoutMs, CancellationToken cancel)
        {
            return Exchange(new PluginRequest { Method = "invoke", CommandId = commandId }, timeoutMs, cancel);
        }

        internal Task<PluginResponse> SettingsAsync(int timeoutMs, CancellationToken cancel)
        {
            return Exchange(new PluginRequest { Method = "settings" }, timeoutMs, cancel);
        }

        internal Task<PluginResponse> StartBackgroundAsync(int timeoutMs, CancellationToken cancel)
        {
            return Exchange(new PluginRequest { Method = "startBackground" }, timeoutMs, cancel);
        }

        internal Task<PluginResponse> PollAsync(int timeoutMs, CancellationToken cancel)
        {
            return Exchange(new PluginRequest { Method = "poll" }, timeoutMs, cancel);
        }

        internal Task<PluginResponse> GetWidgetsAsync(int timeoutMs, CancellationToken cancel)
        {
            return Exchange(new PluginRequest { Method = "getWidgets" }, timeoutMs, cancel);
        }

        internal Task<PluginResponse> PingAsync(int timeoutMs, CancellationToken cancel)
        {
            return Exchange(new PluginRequest { Method = "ping" }, timeoutMs, cancel);
        }

        internal Task<PluginResponse> ShutdownAsync(int timeoutMs, CancellationToken cancel)
        {
            return Exchange(new PluginRequest { Method = "shutdown" }, timeoutMs, cancel);
        }
    }
}
