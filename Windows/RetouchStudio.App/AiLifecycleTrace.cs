namespace RetouchStudio.App;

/// <summary>
/// Default-off lifecycle trace seam for the AI upscale runtime (Cycle 4 R4).
/// Enabled only when RETOUCH_AI_TRACE=1; when the variable is unset every Log
/// call is a single bool check and behavior is unchanged.
///
/// Purpose: the C4-B orphan-scratch-root class (an owned root surviving with
/// shutdown=null because its owner was never disposed) can be born through
/// call paths that static reading cannot enumerate - e.g. the BAML-materialized
/// main window whose view model the test suite never disposes. When an orphan
/// root appears, this trace attributes it: which service instance created the
/// root, on which thread, via which call path, with which worker pid and pipe,
/// and whether disposal or the process-exit net reclaimed it.
///
/// Retained call points (all in AiRuntimeService): svc-ctor, spawn,
/// dispose-enter, exit-net-register, exit-net-reclaim, exit-net-done.
/// Each line is timestamped, thread-tagged and appended to
/// %TEMP%\retouchstudio-ai-lifecycle-&lt;pid&gt;.log. A diagnostic must never
/// change program behavior, so every write is exception-swallowed and the
/// whole seam is inert unless explicitly enabled.
/// </summary>
internal static class AiLifecycleTrace
{
    public static readonly bool Enabled =
        Environment.GetEnvironmentVariable("RETOUCH_AI_TRACE") == "1";

    private static readonly object Gate = new();

    private static readonly string FilePath = System.IO.Path.Combine(
        System.IO.Path.GetTempPath(),
        "retouchstudio-ai-lifecycle-" +
        System.Diagnostics.Process.GetCurrentProcess().Id + ".log");

    public static string Id(object owner) =>
        System.Runtime.CompilerServices.RuntimeHelpers
            .GetHashCode(owner).ToString("x8");

    public static string Stack(int frames)
    {
        if (!Enabled)
        {
            return string.Empty;
        }
        try
        {
            var trace = new System.Diagnostics.StackTrace(1, false);
            var parts = new List<string>();
            for (var i = 1;
                 i <= frames && i < trace.FrameCount;
                 i++)
            {
                var method = trace.GetFrame(i)?.GetMethod();
                parts.Add(method is null
                    ? "?"
                    : $"{method.DeclaringType?.Name}.{method.Name}");
            }
            return string.Join("<-", parts);
        }
        catch (Exception)
        {
            return "stack-unavailable";
        }
    }

    public static void Log(string message)
    {
        if (!Enabled)
        {
            return;
        }
        try
        {
            var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}"
                + $"|T{Environment.CurrentManagedThreadId}|{message}"
                + Environment.NewLine;
            lock (Gate)
            {
                System.IO.File.AppendAllText(FilePath, line);
            }
        }
        catch (Exception)
        {
            // A diagnostic must never change program behavior.
        }
    }
}