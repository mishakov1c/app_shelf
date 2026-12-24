using System;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization.Json;
using System.Text;

// Pure gate tests invoke the exact implementation compiled into AppShelf.exe.
// No timer, window, registry or native input method is invoked.
public static class AntiIdleGroupProbe
{
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static Type antiIdle, config, gate;
    private static int checks;
    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
        checks++;
    }
    private static object Normalize(string name, object value)
    { return antiIdle.GetMethod(name, Static).Invoke(null, new object[] { value }); }
    private static bool Allowed(string scope, bool remote)
    { return (bool)antiIdle.GetMethod("ScopeAllows", Static).Invoke(null, new object[] { scope, remote }); }
    private static object NewGate(uint now)
    { return Activator.CreateInstance(gate, Instance, null, new object[] { now }, null); }
    private static bool Pulse(object g, bool enabled, string scope, int key, int seconds,
        bool remote, bool permitted, uint lastInput, uint now, Action<byte> send)
    {
        return (bool)gate.GetMethod("TryPulse", Instance).Invoke(g, new object[]
            { enabled, scope, key, seconds, remote, permitted, lastInput, now, send });
    }
    private static object Read(string json)
    {
        using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(json)))
            return new DataContractJsonSerializer(config).ReadObject(stream);
    }
    private static string Write(object obj)
    {
        using (var stream = new MemoryStream())
        {
            new DataContractJsonSerializer(config).WriteObject(stream, obj);
            return Encoding.UTF8.GetString(stream.ToArray());
        }
    }
    private static object Field(object obj, string field)
    { return config.GetField(field, Instance).GetValue(obj); }

    public static int Main(string[] args)
    {
        if (args.Length != 1 || !File.Exists(args[0])) throw new Exception("Pass built AppShelf.exe.");
        Assembly app = Assembly.LoadFrom(Path.GetFullPath(args[0]));
        antiIdle = app.GetType("AppShelf.RdpKeepAwake", true);
        config = app.GetType("AppShelf.AppConfig", true);
        gate = antiIdle.GetNestedType("Gate", BindingFlags.Public | BindingFlags.NonPublic);
        Assert(gate != null, "Gate type missing");

        // Exact older field shape must remain safe without any new fields.
        object legacy = Read("{\"rdpKeepAwake\":true}");
        Assert((bool)Field(legacy, "RdpKeepAwake"), "Legacy enabled flag lost");
        Assert((string)Normalize("NormalizeScope", Field(legacy, "AntiIdleScope")) == "rdp", "Legacy scope expanded");
        Assert((int)Normalize("NormalizeKey", Field(legacy, "AntiIdleKey")) == 15, "Legacy key changed");
        Assert((int)Normalize("NormalizeSeconds", Field(legacy, "AntiIdleSeconds")) == 50, "Legacy interval changed");
        Assert(!(bool)Field(Read("{}"), "RdpKeepAwake"), "New/missing flag must be disabled");
        Assert(!Allowed(null, false) && Allowed(null, true) && !Allowed("invalid", false), "Unknown scope not fail-safe");
        Assert(Allowed("local", false) && !Allowed("local", true) && !Allowed("rdp", false) &&
            Allowed("rdp", true) && Allowed("both", false) && Allowed("both", true), "Scope matrix");

        object configured = Read("{\"rdpKeepAwake\":true,\"antiIdleScope\":\"local\",\"antiIdleKey\":24,\"antiIdleSeconds\":120}");
        object restored = Read(Write(configured));
        Assert((bool)Field(restored, "RdpKeepAwake") && (string)Field(restored, "AntiIdleScope") == "local" &&
            (int)Field(restored, "AntiIdleKey") == 24 && (int)Field(restored, "AntiIdleSeconds") == 120,
            "Configuration serialization round trip");

        byte last = 0; int sends = 0;
        Action<byte> mock = delegate(byte key) { sends++; last = key; };
        object g = NewGate(100);
        Assert(!Pulse(g, false, "both", 15, 50, false, true, 100, 50100, mock), "Off sent input");
        Assert(!Pulse(g, true, "both", 15, 50, false, false, 100, 50100, mock), "Restricted desktop sent input");
        Assert(!Pulse(g, true, null, 15, 50, false, true, 100, 50100, mock), "Legacy enabled sent to local");
        Assert(!Pulse(g, true, "local", 15, 50, true, true, 100, 50100, mock), "Local-only sent to RDP");
        Assert(!Pulse(g, true, "both", 15, 50, false, true, 100, 50099, mock), "Sent before idle threshold");
        Assert(!Pulse(g, true, "both", 15, 50, false, true, 50100, 50100, mock), "Recent input ignored");
        Assert(sends == 0, "Unexpected synthetic input attempt");
        Assert(Pulse(g, true, "local", 15, 50, false, true, 100, 50100, mock) && last == 0x7E && sends == 1, "F15 local send");
        Assert(!Pulse(g, true, "local", 15, 50, false, true, 100, 50101, mock), "Attempt throttle failed");
        Assert(Pulse(g, true, "rdp", 13, 50, true, true, 100, 100100, mock) && last == 0x7C && sends == 2, "RDP F13 or repeat failed");
        gate.GetMethod("Reset", Instance).Invoke(g, new object[] { (uint)100100 });
        Assert(!Pulse(g, true, "local", 24, 15, false, true, 100, 100101, mock), "Reconfiguration bypassed gate");

        for (int key = 13; key <= 24; key++)
        {
            object sample = NewGate(0);
            Assert(Pulse(sample, true, "both", key, 15, false, true, 0, 15000, mock) && last == 0x70 + key - 1,
                "Wrong virtual key F" + key);
        }
        foreach (int interval in new int[] { 15, 30, 50, 60, 120, 300, 600 })
        {
            object sample = NewGate(0);
            uint target = (uint)(interval * 1000);
            Assert(!Pulse(sample, true, "both", 15, interval, true, true, 0, target - 1, mock) &&
                Pulse(sample, true, "both", 15, interval, true, true, 0, target, mock), "Interval " + interval);
        }
        Assert((int)Normalize("NormalizeKey", 12) == 15 && (int)Normalize("NormalizeKey", Int32.MaxValue) == 15 &&
            (int)Normalize("NormalizeSeconds", 0) == 50 && (int)Normalize("NormalizeSeconds", Int32.MaxValue) == 50,
            "Invalid parameters not normalized");
        object wrap = NewGate(UInt32.MaxValue - 999);
        Assert(Pulse(wrap, true, "both", 24, 50, false, true, UInt32.MaxValue - 999, 49000, mock) && last == 0x87,
            "TickCount wraparound or F24 wrong");
        Console.WriteLine("PASS antiidle and add-group regression: " + checks + " pure checks; UI covered by Package6/SiteLinks.");
        return 0;
    }
}
