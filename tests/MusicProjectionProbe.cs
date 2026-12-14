// Read-only smoke test of the actual Framework executable. No changes to
// playback and no titles, player IDs or other private metadata in test logs.
using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

public sealed class MusicProjectionProbe
{
    private const BindingFlags Internal = BindingFlags.Static | BindingFlags.NonPublic;
    private static void Changed() { }
    public void Event(object sender, object args) { }

    private static Type Field(Type type, string name)
    { return (Type)type.GetField(name, Internal).GetValue(null); }

    private static void CheckEvent(Type type, string name)
    {
        EventInfo info = type.GetEvent(name);
        MethodInfo add = info.GetAddMethod(), remove = info.GetRemoveMethod();
        Type handler = add.GetParameters()[0].ParameterType;
        Delegate.CreateDelegate(handler, new MusicProjectionProbe(), typeof(MusicProjectionProbe).GetMethod("Event"));
        if ((add.ReturnType == typeof(void) ? handler : add.ReturnType) != remove.GetParameters()[0].ParameterType)
            throw new Exception("Cannot detach " + name);
    }

    private static Exception Cause(Exception ex)
    { while (ex.InnerException != null) ex = ex.InnerException; return ex; }

    private static Task Open(Type source, CancellationToken token)
    {
        Task task = (Task)source.GetMethod("OpenAsync", Internal).Invoke(null, new object[] { token });
        if (!task.Wait(15000)) throw new TimeoutException("GSMTC request timed out.");
        return task;
    }

    // A real, local WinRT stream, independent of user media and of broker availability.
    private static void Artwork(Type source, Type media)
    {
        const string winmd = ", Windows.Storage, ContentType=WindowsRuntime";
        Type memory = Type.GetType("Windows.Storage.Streams.InMemoryRandomAccessStream" + winmd, true);
        Type factory = Type.GetType("Windows.Storage.Streams.RandomAccessStreamReference" + winmd, true);
        Type bridge = Type.GetType("System.IO.WindowsRuntimeStreamExtensions, System.Runtime.WindowsRuntime, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089", true);
        MethodInfo create = factory.GetMethod("CreateFromStream");
        Type streamType = create.GetParameters()[0].ParameterType;
        object raw = Activator.CreateInstance(memory);
        using (var stream = (System.IO.Stream)bridge.GetMethod("AsStream", new[] { streamType }).Invoke(null, new[] { raw }))
        using (var timeout = new CancellationTokenSource(6000))
        {
            byte[] sample = new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 };
            stream.Write(sample, 0, sample.Length); stream.Flush(); stream.Position = 0;
            object reference = create.Invoke(null, new[] { raw });
            if (!media.GetProperty("Thumbnail").PropertyType.IsInstanceOfType(reference))
                throw new Exception("GSMTC artwork reference type mismatch");
            var read = (Task<byte[]>)source.GetMethod("ReadArtworkAsync", Internal)
                .Invoke(null, new object[] { reference, timeout.Token });
            if (!read.Wait(8500) || read.Result == null || Convert.ToBase64String(read.Result) != Convert.ToBase64String(sample))
                throw new Exception("WinRT thumbnail stream mismatch");
        }
        Console.WriteLine("PASS GSMTC: native local thumbnail stream round trip (no player, path or URL)");
    }

    public static void Check(Assembly app)
    {
        Type source = app.GetType("AppShelf.WindowsMusic", true);
        using (CancellationTokenSource cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel();
            try { Open(source, cancelled.Token); throw new Exception("Cancelled activation unexpectedly ran."); }
            catch (AggregateException ex) { if (!(Cause(ex) is OperationCanceledException)) throw; }
        }
        Console.WriteLine("PASS GSMTC: cancelled activation");
        if (!(bool)source.GetMethod("Supported", Internal).Invoke(null, null))
        {
            if (Environment.OSVersion.Version.Build >= 17763) throw new Exception("Missing Windows 1809 API surface");
            Console.WriteLine("SKIP: system does not expose the GSMTC contract.");
            return;
        }

        Type projection = source.GetNestedType("Projection", BindingFlags.NonPublic);
        Type manager = Field(projection, "Manager"), session = Field(projection, "Session");
        Type controls = Field(projection, "Controls"), media = Field(projection, "Media");
        Artwork(source, media);
        CheckEvent(manager, "CurrentSessionChanged");
        CheckEvent(session, "MediaPropertiesChanged");
        CheckEvent(session, "PlaybackInfoChanged");
        foreach (string name in new[] { "IsPreviousEnabled", "IsNextEnabled", "IsPlayEnabled", "IsPauseEnabled", "IsPlayPauseToggleEnabled" })
            if (controls.GetProperty(name) == null) throw new MissingMemberException(name);
        foreach (string name in new[] { "TrySkipPreviousAsync", "TrySkipNextAsync", "TryPlayAsync", "TryPauseAsync", "TryTogglePlayPauseAsync" })
            if (session.GetMethod(name).ReturnType.GetGenericArguments()[0] != typeof(bool)) throw new MissingMemberException(name);
        if (media.GetProperty("Title") == null || media.GetProperty("Artist") == null ||
            Field(projection, "Info").GetProperty("PlaybackStatus") == null) throw new MissingMemberException("Media properties");
        Console.WriteLine("PASS GSMTC: projected methods, capabilities, event handlers and unsubscription signatures");

        using (CancellationTokenSource timeout = new CancellationTokenSource(12000))
        {
            try
            {
                Task request = Open(source, timeout.Token);
                object value = request.GetType().GetProperty("Result").GetValue(request, null);
                if (value == null) throw new Exception("No manager returned.");
                using ((IDisposable)source.GetMethod("Watch").Invoke(value, new object[] { new Action(Changed) }))
                {
                    object active = source.GetMethod("Current").Invoke(value, null);
                    Console.WriteLine("PASS GSMTC: native RequestAsync, subscription, GetCurrentSession; active=" + (active != null));
                }
            }
            catch (Exception ex)
            {
                Exception cause = Cause(ex);
                // Windows Server runners may lack an interactive user/media broker.
                // Projection errors and timeouts must still fail the test.
                if (!(cause is COMException) && !(cause is UnauthorizedAccessException)) throw;
                Console.WriteLine("SKIP: Windows media broker unavailable: 0x" + cause.HResult.ToString("X8"));
            }
        }
    }
}
