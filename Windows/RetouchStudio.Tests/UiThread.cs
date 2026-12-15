using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace RetouchStudio.Tests;

/// <summary>
/// The harness's one UI thread, and the only place the real <c>Application</c> is built.
///
/// WPF allows a single application object per process, and everything that object makes belongs to
/// the thread that made it. Two suites each constructing an application is therefore not tidiness
/// but an impossibility: whichever arrived second either throws or reads a dispatcher whose thread
/// has already exited, which is why the live shell checks have to fall back to parsing the design
/// layer themselves. The window-load checks cannot fall back - loading the window needs the
/// resources App.xaml owns - so the thread is shared instead of duplicated.
///
/// The thread is background and stays live for the run. Nothing on it is ever shown: the checks
/// build objects and read them, which is what the headless order allows and what a XAML load
/// failure needs anyway, because a load failure happens before any pixel exists.
/// </summary>
internal static class UiThread
{
    private static readonly object Gate = new();
    private static Dispatcher? _dispatcher;

    /// <summary>Runs work on the UI thread, after the application object exists.</summary>
    internal static void Run(Action work) => Run<object?>(() =>
    {
        work();
        return null;
    });

    /// <summary>
    /// Posts async work to the UI thread and carries its completion back as a task.
    ///
    /// <see cref="Run"/> blocks the caller with a synchronous invoke, which an async body cannot
    /// use: the continuations of an <c>await</c> inside the work would queue on the very dispatcher
    /// the blocking invoke is holding, and the two would wait on each other until the timeout. The
    /// work posted here runs with the dispatcher free to pump, so a document open - which awaits
    /// decodes and resize tasks - progresses on the thread that owns the application's resources.
    /// Exceptions come back on the task rather than through the caller's stack.
    /// </summary>
    internal static Task RunAsync(Func<Task> work)
    {
        var dispatcher = Ensure();
        var completion = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        dispatcher.BeginInvoke(async () =>
        {
            try
            {
                EnsureApplication();
                await work();
                completion.TrySetResult();
            }
            catch (Exception error)
            {
                completion.TrySetException(error);
            }
        }, DispatcherPriority.Normal);
        return completion.Task;
    }

    /// <summary>
    /// Runs work on the UI thread and carries the result, and any exception, back to the caller.
    /// <see cref="Dispatcher.Invoke"/> blocks here and pumps there, so a check that hangs is a
    /// timeout rather than a harness that never returns.
    /// </summary>
    internal static T Run<T>(Func<T> work)
    {
        var dispatcher = Ensure();
        T result = default!;
        Exception? failure = null;
        try
        {
            // The generic overload, deliberately: Invoke(Delegate, DispatcherPriority, TimeSpan)
            // binds to the form that hands the callback an argument, and a zero-parameter lambda
            // invoked with one throws TargetParameterCountException inside the dispatcher operation,
            // which surfaces as an unhandled exception on this thread rather than as a failed check.
            dispatcher.Invoke(new Func<bool>(() =>
            {
                try
                {
                    EnsureApplication();
                    result = work();
                }
                catch (Exception error)
                {
                    failure = error;
                }
                return true;
            }), TimeSpan.FromMinutes(4));
        }
        catch (TimeoutException error)
        {
            failure = new TimeoutException(
                "the harness UI thread did not answer within four minutes", error);
        }

        if (failure is not null)
        {
            throw failure;
        }
        return result;
    }

    private static Dispatcher Ensure()
    {
        lock (Gate)
        {
            if (_dispatcher is not null)
            {
                return _dispatcher;
            }

            var ready = new ManualResetEventSlim();
            Dispatcher? captured = null;
            var thread = new Thread(() =>
            {
                captured = Dispatcher.CurrentDispatcher;
                ready.Set();
                Dispatcher.Run();
            })
            {
                IsBackground = true,
                Name = "retouch-harness-ui",
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            if (!ready.Wait(TimeSpan.FromSeconds(10)) || captured is null)
            {
                throw new TimeoutException("the harness UI thread never reported its dispatcher");
            }

            _dispatcher = captured;
            return _dispatcher;
        }
    }

    /// <summary>
    /// The application object, constructed and its markup read, on this thread. An application on
    /// its own has empty resources - <c>InitializeComponent</c> is what loads App.xaml - so a suite
    /// that only constructs it cannot resolve a key the markup defines. Doing it here means every
    /// suite that asks for the UI thread gets the same resources the real startup path builds.
    /// </summary>
    private static void EnsureApplication()
    {
        var app = Application.Current as global::RetouchStudio.App.App
                  ?? new global::RetouchStudio.App.App();
        if (!app.Resources.Contains("RsAccordion"))
        {
            app.InitializeComponent();
        }
    }
}
