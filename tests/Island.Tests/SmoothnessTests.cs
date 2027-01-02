using System.Windows;
using System.Windows.Controls;
using Island.App.Animation;
using Island.App.Services;
using Island.Core.Models;
using Island.Core.State;
using Xunit;

namespace Island.Tests;

/// <summary>An open panel must not hold up the pointer, the window or the processor.</summary>
public sealed class SmoothnessTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("island-smooth").FullName;
    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } }

    [Fact]
    public void AClickOutside_IsNoticedOnce_AndAButtonAlreadyHeldIsNot() => IslandRig.Run(_dir, r =>
    {
        bool down = true;
        int outside = 0;
        bool inside = false;
        using var monitor = new OutsideClickMonitor(() => Volatile.Read(ref down));
        monitor.Start((_, _) => inside, () => outside++);
        r.Wait(150);
        Assert.Equal(0, outside); // still held from opening the panel

        void Click() { Volatile.Write(ref down, false); r.Wait(100); Volatile.Write(ref down, true); r.Wait(200); }
        Click();
        Assert.Equal(1, outside);
        inside = true;
        Click();
        Assert.Equal(1, outside);
        inside = false;
        monitor.Stop();
        Assert.False(monitor.IsWatching);
        Click();
        Assert.Equal(1, outside);
    });

    [Fact]
    public void TheLight_ComesToRest_AndMovesAgainWhenStirred() => WpfTestHost.Run(() =>
    {
        var light = new EdgeLiquid { Width = 300, Height = 200 };
        var window = new Window { Content = new Grid { Children = { light } }, Left = -5000, Top = -5000, Width = 320, Height = 240,
            WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false, ShowInTaskbar = false };
        window.Show();
        try
        {
            light.Active = true;
            Assert.True(light.IsFlowing);
            WaitUntil(() => !light.IsFlowing);
            Assert.False(light.IsFlowing);
            light.Stir();
            Assert.True(light.IsFlowing);
            light.Visibility = Visibility.Collapsed;
            Assert.False(light.IsFlowing);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void OnlyTheNewestOfManyChanges_IsMade() => IslandRig.Run(_dir, r =>
    {
        var done = new List<int>();
        var changes = new LatestOnly();
        for (int i = 1; i <= 20; i++)
        {
            int value = i;
            changes.Post(() => { Thread.Sleep(30); lock (done) done.Add(value); });
        }
        r.WaitFor(() => { lock (done) return done.Contains(20); });
        Assert.Equal([1, 20], done);
    });

    [Fact]
    public void OpeningTheControlCentre_DoesNotWaitForWindows() => IslandRig.Run(_dir, r =>
    {
        r.States.TransitionTo(IslandState.ControlCentre); // the first time also loads its code
        r.Wait(500);
        r.States.TransitionTo(IslandState.Compact);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        r.States.TransitionTo(IslandState.ControlCentre);
        Assert.True(watch.ElapsedMilliseconds < 150, $"took {watch.ElapsedMilliseconds} ms");
    });

    [Fact]
    public void TextUsesOneSmallSetOfSizes()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Island.sln"))) dir = dir.Parent;
        string[] allowed = ["10", "11", "12", "13", "14", "16", "20", "24", "30", "40", "72"]; // 72 is the one big number on the Stealth home screen
        var odd = Directory.EnumerateFiles(Path.Combine(dir!.FullName, "src", "Island.App"), "*.xaml", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar))
            .SelectMany(f => System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(f), "FontSize(?:=|\" Value=)\"([0-9.]+)\"")
                .Select(m => m.Groups[1].Value).Where(size => !allowed.Contains(size)).Select(size => $"{Path.GetFileName(f)}: {size}"));
        Assert.Empty(odd);
    }

    private static void WaitUntil(Func<bool> so)
    {
        for (int i = 0; i < 200 && !so(); i++)
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
            timer.Start();
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }
    }
}
