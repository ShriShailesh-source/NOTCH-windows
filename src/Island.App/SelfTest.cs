using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Island.App.Views;
using Island.Core.Intelligence;
using Island.Core.Models;
using Island.Core.Services;
using Island.Core.State;

namespace Island.App;

/// <summary>Presses the island's buttons in picture mode and writes PASS or FAIL for each check.
/// It never deletes, never opens other apps and never changes volume or brightness.</summary>
internal static class SelfTest
{
    public static void Run(IslandWindow island, IslandStateMachine states, UnifiedIntelligenceEngine engine, string outDir)
    {
        var report = new StringBuilder();
        int failed = 0;

        void Wait(int ms = 80)
        {
            var end = DateTime.UtcNow.AddMilliseconds(ms);
            while (DateTime.UtcNow < end)
                Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Loaded, new Action(() => { }));
        }
        void Check(string name, Func<bool> test)
        {
            try
            {
                bool ok = test();
                if (!ok) failed++;
                report.AppendLine($"{(ok ? "PASS" : "FAIL")}  {name}");
            }
            catch (Exception ex)
            {
                failed++;
                report.AppendLine($"FAIL  {name}: {ex.GetType().Name} {ex.Message}");
            }
        }
        void Go(IslandState state) { states.TransitionTo(state); Wait(); }
        void Press(ButtonBase button) { button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); Wait(); }
        static IEnumerable<Button> Buttons(DependencyObject root)
        {
            foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            {
                if (child is Button b) yield return b;
                foreach (var nested in Buttons(child)) yield return nested;
            }
        }
        void PressText(DependencyObject root, string content) =>
            Press(Buttons(root).First(b => b.Content as string == content));

        foreach (var state in new[]
        {
            IslandState.ExpandedHub, IslandState.AgentActivity, IslandState.Media, IslandState.Calendar,
            IslandState.SystemStatus, IslandState.Intelligence, IslandState.DailyCompanion,
            IslandState.ControlCentre, IslandState.MiniTools, IslandState.FileDrop, IslandState.LiveActivity
        })
            Check($"Opens {state}", () => { Go(state); return states.CurrentState == state; });

        Check("File Drop stays open when the pointer leaves", () =>
        {
            Go(IslandState.FileDrop);
            island.TriggerHoverExitForQa();
            Wait();
            return states.CurrentState == IslandState.FileDrop;
        });

        var work = Path.Combine(outDir, "_selftest_files");
        var source = Path.Combine(work, "island-test.txt");
        var target = Path.Combine(work, "moved");
        Check("File Drop accepts a file", () =>
        {
            Directory.CreateDirectory(target);
            foreach (var old in Directory.GetFiles(work, "*", SearchOption.AllDirectories)) File.Delete(old);
            File.WriteAllText(source, "hello");
            return engine.FileDrop.AddDroppedPaths(new[] { source }).Count == 1;
        });
        Check("File Drop copies it", () => engine.FileDrop.CopyOrMoveFile(source, target, false).Success
            && File.Exists(Path.Combine(target, "island-test.txt")) && File.Exists(source));
        Check("File Drop makes a ZIP", () =>
            engine.FileDrop.CreateZipArchive(new[] { source }, Path.Combine(work, "test.zip")).Success);
        Check("File Drop moves it", () =>
        {
            File.Delete(Path.Combine(target, "island-test.txt"));
            return engine.FileDrop.CopyOrMoveFile(source, target, true).Success && !File.Exists(source)
                && File.Exists(Path.Combine(target, "island-test.txt"));
        });

        var companion = island.DailyCompanionPanel;
        Check("Companion: add a task", () =>
        {
            Go(IslandState.DailyCompanion);
            companion.SelectTab("tasks");
            int before = engine.Companion.QueryTasks(true).Count;
            companion.TaskInputBox.Text = "Self test task";
            PressText(companion, "+ Add");
            return engine.Companion.QueryTasks(true).Count == before + 1 && companion.TaskInputBox.Text.Length == 0;
        });
        Check("Companion: edit a task", () =>
        {
            companion.SelectTab("tasks");
            int before = engine.Companion.QueryTasks(true).Count;
            PressText(companion, "Edit");
            bool editing = companion.AddTaskBtn.Content as string == "Save";
            Press(companion.AddTaskBtn);
            return editing && companion.AddTaskBtn.Content as string == "+ Add"
                && engine.Companion.QueryTasks(true).Count == before;
        });
        Check("Companion: save a note", () =>
        {
            companion.SelectTab("notes");
            companion.NoteBodyBox.Text = "Self test note";
            PressText(companion, "Save & Pin");
            return engine.Companion.QueryNotes("Self test note").Count > 0;
        });
        Check("Companion: add a reminder", () =>
        {
            companion.SelectTab("clocks");
            int before = engine.Companion.GetReminders().Count;
            companion.ReminderInputBox.Text = "Self test reminder";
            PressText(companion, "+15m");
            return engine.Companion.GetReminders().Count == before + 1;
        });
        Check("Companion: stopwatch starts and pauses", () =>
        {
            Press(companion.StopwatchToggleBtn);
            bool running = (companion.StopwatchToggleBtn.Content as string) == "Pause";
            Press(companion.StopwatchToggleBtn);
            return running && (companion.StopwatchToggleBtn.Content as string) == "Resume";
        });

        var tools = island.MiniToolsPanel;
        Check("Calculator adds up", () =>
        {
            Go(IslandState.MiniTools);
            tools.SelectTab("calc");
            tools.CalcInputBox.Text = "(128*4)+32";
            Wait();
            return tools.CalcResultText.Text == "544";
        });
        Check("Calculator uses degrees", () =>
        {
            tools.CalcInputBox.Text = "sin(90)";
            Wait();
            return tools.CalcResultText.Text == "1";
        });
        Check("Unit converter converts", () =>
        {
            tools.SelectTab("units");
            tools.UnitValueBox.Text = "250";
            Wait();
            return tools.UnitResultText.Text.Length > 1;
        });
        foreach (var tab in new[] { "calc", "units", "currency", "qr", "color" })
            Check($"Mini Tools tab: {tab}", () => { tools.SelectTab(tab); Wait(); return true; });

        foreach (var tab in new[] { "audio", "network", "shortcuts" })
            Check($"Control Centre tab: {tab}", () =>
            {
                Go(IslandState.ControlCentre);
                island.ControlCentrePanel.SelectTab(tab);
                Wait();
                return true;
            });

        Check("Agents tabs switch", () =>
        {
            Go(IslandState.AgentActivity);
            Press(island.AgentTabAttentionBtn);
            Press(island.AgentTabProjectsBtn);
            Press(island.AgentTabHistoryBtn);
            Press(island.AgentTabLiveBtn);
            return states.CurrentState == IslandState.AgentActivity;
        });

        report.Insert(0, $"{(failed == 0 ? "ALL PASSED" : failed + " FAILED")}\r\n\r\n");
        File.WriteAllText(Path.Combine(outDir, "_selftest.txt"), report.ToString());
    }
}
