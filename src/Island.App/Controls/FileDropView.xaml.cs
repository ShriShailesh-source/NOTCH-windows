using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Island.Core.Intelligence;

namespace Island.App.Controls;

public partial class FileDropView : UserControl
{
    private UnifiedIntelligenceEngine? _engine;
    private string? _selectedPath;

    public event EventHandler? BackRequested;
    public event EventHandler? CollapseRequested;

    public FileDropView()
    {
        InitializeComponent();
    }

    public void Initialize(UnifiedIntelligenceEngine engine)
    {
        _engine = engine;
    }

    public void Render()
    {
        if (_engine is null) return;
        DroppedFilesPanel.Children.Clear();
        var items = _engine.FileDrop.GetRecent();
        foreach (var button in new[] { CopyBtn, MoveBtn, ZipBtn })
        {
            button.IsEnabled = items.Count > 0;
            button.Opacity = items.Count > 0 ? 1.0 : 0.4;
        }
        ZipBtn.Content = items.Count > 1 ? $"ZIP all {items.Count}" : "Create ZIP";
        // An empty shelf is one big drop target; the list and actions appear with the first file
        bool empty = items.Count == 0;
        Grid.SetRowSpan(DropTargetBorder, empty ? 4 : 1);
        FilesScroll.Visibility = ActionsRow.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        if (empty)
        {
            _selectedPath = null;
            return;
        }

        _selectedPath ??= items[0].FullPath;
        foreach (var item in items)
        {
            bool selected = string.Equals(item.FullPath, _selectedPath, StringComparison.OrdinalIgnoreCase);
            var card = new Border
            {
                Style = (Style)Application.Current.Resources["AuroraSurfaceCardStyle"],
                Background = (System.Windows.Media.Brush)Application.Current.Resources[selected ? "Brush.ElevatedCard" : "Brush.SurfaceCard"],
                Padding = new Thickness(11, 7, 11, 7),
                Margin = new Thickness(0, 0, 0, 5)
            };
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = item.FileName, Style = (Style)Application.Current.Resources["Type.Body"], FontSize = 12.2, FontWeight = FontWeights.Medium, TextTrimming = TextTrimming.CharacterEllipsis });
            string sizeNote = item.IsDirectory ? "Folder" : $"{item.SizeBytes / 1024.0:F1} KB";
            sp.Children.Add(new TextBlock { Text = $"{sizeNote} · {item.FullPath}", Style = (Style)Application.Current.Resources["Type.Caption"], FontSize = 10.5, TextTrimming = TextTrimming.CharacterEllipsis });
            Grid.SetColumn(sp, 0);
            g.Children.Add(sp);

            var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            string pathCopy = item.FullPath;
            var expBtn = new Button { Style = (Style)Application.Current.Resources["PillTabButtonStyle"], Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(4, 0, 4, 0), Content = "Explorer" };
            expBtn.Click += (_, _) =>
            {
                try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{pathCopy}\"") { UseShellExecute = true }); } catch { }
            };
            var selBtn = new Button { Style = (Style)Application.Current.Resources["PillTabButtonStyle"], Padding = new Thickness(8, 2, 8, 2), Content = selected ? "Selected" : "Select" };
            selBtn.Click += (_, _) => { _selectedPath = pathCopy; Render(); };
            btns.Children.Add(expBtn);
            btns.Children.Add(selBtn);
            var rmBtn = new Button { Style = (Style)Application.Current.Resources["GhostIconButtonStyle"], Width = 22, Height = 22, Margin = new Thickness(4, 0, 0, 0), Content = "×", ToolTip = "Remove from shelf" };
            rmBtn.Click += (_, _) =>
            {
                _engine.FileDrop.RemoveDroppedPath(pathCopy);
                if (string.Equals(_selectedPath, pathCopy, StringComparison.OrdinalIgnoreCase))
                    _selectedPath = null;
                Render();
            };
            btns.Children.Add(rmBtn);
            Grid.SetColumn(btns, 1);
            g.Children.Add(btns);

            card.Child = g;
            EnableDragOut(card, pathCopy);
            DroppedFilesPanel.Children.Add(card);
        }
    }

    private bool _draggingOut;

    // Lets a shelf item be dragged into Explorer, a mail or a chat. Always a copy, so nothing is lost.
    private void EnableDragOut(Border card, string path)
    {
        System.Windows.Point? start = null;
        card.ToolTip = "Drag me out to drop a copy somewhere";
        card.Cursor = System.Windows.Input.Cursors.Hand;
        card.MouseLeftButtonDown += (_, e) => start = e.GetPosition(this);
        card.MouseLeftButtonUp += (_, _) => start = null;
        card.MouseMove += (_, e) =>
        {
            if (start is not { } from || e.LeftButton != System.Windows.Input.MouseButtonState.Pressed) return;
            var now = e.GetPosition(this);
            if (Math.Abs(now.X - from.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(now.Y - from.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            start = null;
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                FileDropStatusText.Text = "That file isn't there any more.";
                return;
            }
            _draggingOut = true;
            try { DragDrop.DoDragDrop(card, new DataObject(DataFormats.FileDrop, new[] { path }), DragDropEffects.Copy); }
            finally { _draggingOut = false; }
        };
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = !_draggingOut && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        e.Handled = true; // or the island behind would add it a second time
        if (_draggingOut || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
            AddPaths(paths);
    }

    internal bool ReceivedSinceWatch { get; set; }

    internal void AddPaths(string[] paths)
    {
        if (_draggingOut || _engine is null || paths.Length == 0) return;
        ReceivedSinceWatch = true;
        var added = _engine.FileDrop.AddDroppedPaths(paths);
        if (added.Count > 0) _selectedPath = added[0].FullPath;
        FileDropStatusText.Text = $"Added {added.Count} item(s).";
        Render();
    }

    private void OnCopyDownloadsClicked(object sender, RoutedEventArgs e) => TransferToDownloads(move: false);

    private void OnMoveDownloadsClicked(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedPath)) return;
        var res = Island.App.Services.Dialogs.Show(this,
            $"Move '{Path.GetFileName(_selectedPath)}' to your Downloads folder?",
            "ISLAND File Drop — Confirm Move",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (res == MessageBoxResult.Yes)
            TransferToDownloads(move: true);
    }

    private bool _transferring;

    private async void TransferToDownloads(bool move)
    {
        if (_transferring || _engine is null || string.IsNullOrWhiteSpace(_selectedPath)) return;
        var drop = _engine.FileDrop;
        var source = _selectedPath;
        _transferring = true;
        FileDropStatusText.Text = move ? "Moving…" : "Copying…";
        var dl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        var (ok, msg) = await Task.Run(() => drop.CopyOrMoveFile(source, dl, move, confirmedOverwrite: false));
        if (!ok && msg.Contains("already exists", StringComparison.OrdinalIgnoreCase))
        {
            var ow = Island.App.Services.Dialogs.Show(this, msg + "\n\nOverwrite existing file?", "Confirm Overwrite", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (ow == MessageBoxResult.Yes)
                (ok, msg) = await Task.Run(() => drop.CopyOrMoveFile(source, dl, move, confirmedOverwrite: true));
        }
        _transferring = false;
        FileDropStatusText.Text = msg;
        Render();
    }

    private async void OnCreateZipClicked(object sender, RoutedEventArgs e)
    {
        if (_transferring || _engine is null) return;
        var items = _engine.FileDrop.GetRecent().Select(r => r.FullPath).ToList();
        if (items.Count == 0)
        {
            FileDropStatusText.Text = "Drop at least one file or folder first.";
            return;
        }
        var dl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        var destZip = Path.Combine(dl, $"ISLAND-Drop-{DateTime.Now:yyyyMMdd-HHmm}.zip");
        var drop = _engine.FileDrop;
        _transferring = true;
        FileDropStatusText.Text = "Zipping…";
        var (ok, _, msg) = await Task.Run(() => drop.CreateZipArchive(items, destZip));
        _transferring = false;
        FileDropStatusText.Text = msg;
    }

    private void OnBackClicked(object sender, RoutedEventArgs e) => BackRequested?.Invoke(this, EventArgs.Empty);
    private void OnCollapseClicked(object sender, RoutedEventArgs e) => CollapseRequested?.Invoke(this, EventArgs.Empty);
}
