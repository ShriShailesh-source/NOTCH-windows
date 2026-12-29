using System.Windows;
using System.Windows.Threading;
using Island.App.Themes;
using Island.Core.Models;

namespace Island.Tests;

internal static class WpfTestHost
{
    private static readonly object InitSync = new();
    private static readonly object OneAtATime = new();
    private static Dispatcher? _dispatcher;

    public static void Run(Action action)
    {
        EnsureStarted();
        if (_dispatcher!.CheckAccess())
        {
            action();
            return;
        }
        // All windows share one thread, so a test that waits would otherwise run another one inside its wait and be held up by it
        lock (OneAtATime)
            RunOnWindowThread(action);
    }

    private static void RunOnWindowThread(Action action)
    {
        Exception? captured = null;
        _dispatcher!.Invoke(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });

        if (captured is not null)
            throw new InvalidOperationException("STA UI test failed", captured);
    }

    private static void EnsureStarted()
    {
        if (_dispatcher is not null)
            return;

        lock (InitSync)
        {
            if (_dispatcher is not null)
                return;

            using var ready = new ManualResetEventSlim(false);
            var thread = new Thread(() =>
            {
                if (Application.Current is null)
                {
                    var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary
                    {
                        Source = new Uri("pack://application:,,,/ISLAND;component/Themes/SharedStyles.xaml", UriKind.Absolute)
                    });
                }

                ThemePalette.ForTheme(IslandThemeId.ObsidianGlass, IslandAccentId.IceBlue, 0.96)
                    .ApplyToResourceDictionary(Application.Current!.Resources, 1.0);

                _dispatcher = Dispatcher.CurrentDispatcher;
                ready.Set();
                Dispatcher.Run();
            })
            {
                IsBackground = true
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            ready.Wait(TimeSpan.FromSeconds(15));
        }
    }
}
