using Avalonia;
using Avalonia.Threading;
using Modbot.Overlay;

namespace Modbot.Companion.App.Tests;

/// <summary>
/// Brings Avalonia up once for the whole test assembly, offscreen, on a thread of its own, with
/// the same theme and fonts the companion starts with.
/// </summary>
/// <remarks>
/// <para>A dedicated thread with a running dispatcher loop, for the reason the overlay's tests give:
/// Avalonia binds its UI thread to whoever starts it, and xUnit hands each test whatever pool
/// thread is free.</para>
/// <para>Not the companion's own application class. Starting that one starts the whole client —
/// the log reader, the pairings, the settings file — and these tests want the window and nothing
/// behind it.</para>
/// </remarks>
internal static class AvaloniaTestHost
{
    private sealed class TestApp : Application
    {
        public override void Initialize()
        {
            // The same theme as the companion: without one a templated control has no template,
            // and a slider with no template is not the slider the window really shows.
            Styles.Add(new Avalonia.Themes.Fluent.FluentTheme());
            RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
        }
    }

    private static readonly Lazy<Dispatcher> Ui = new(Start, LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Lock Turn = new();

    /// <summary>Runs <paramref name="work"/> on the Avalonia thread, one caller at a time.</summary>
    /// <remarks>
    /// One at a time because <c>RunJobs</c>, which the tests and the headless mouse and key presses
    /// call, runs whatever is waiting on the thread. Another test left waiting there would run whole
    /// in the middle of this one, and keyboard focus is shared: it took it from this one. A call
    /// from inside <paramref name="work"/> throws, because it would wait for its own turn to end.
    /// </remarks>
    public static void Run(Action work)
    {
        // Thrown before the wait: waiting here would hang this test and every one after it, with
        // nothing to say why.
        if (Ui.Value.CheckAccess())
            throw new InvalidOperationException("AvaloniaTestHost.Run was called from inside another Run.");

        lock (Turn)
            Ui.Value.Invoke(work);
    }

    private static Dispatcher Start()
    {
        var ready = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);

        var thread = new Thread(() =>
        {
            OverlayHost.ConfigureOffscreen<TestApp>()
                .ConfigureFonts(Brand.RegisterFonts)
                .SetupWithoutStarting();
            ready.SetResult(Dispatcher.UIThread);

            Dispatcher.UIThread.MainLoop(CancellationToken.None);
        })
        {
            IsBackground = true,
            Name = "avalonia-test-ui",
        };

        if (OperatingSystem.IsWindows())
            thread.SetApartmentState(ApartmentState.STA);

        thread.Start();

        return ready.Task.GetAwaiter().GetResult();
    }
}
