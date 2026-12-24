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
        if (items.Count == 0)
        {
            _selectedPath = null;
            DroppedFilesPanel.Children.Add(new TextBlock
            {
                Text = "Drop any file into the shelf above to act on it quickly.",
                Style = (Style)Application.Current.Resources["Type.Caption"],
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 14, 0, 0)
            });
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
            var selBtn = new Button { Style = (Style)Application.Current.Resources["PillTabButtonStyle"], Padding = new Thickness(8, 2, 8, 2), Content = selected ? "Active" : "Select" };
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
            DroppedFilesPanel.Children.Add(card);
        }
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        if (_engine is null || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0)
        {
            var added = _engine.FileDrop.AddDroppedPaths(paths);
            if (added.Count > 0) _selectedPath = added[0].FullPath;
            FileDropStatusText.Text = $"Added {added.Count} item(s).";
            Render();
        }
    }

    private void OnCopyDownloadsClicked(object sender, RoutedEventArgs e) => TransferToDownloads(move: false);

    private void OnMoveDownloadsClicked(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedPath)) return;
        var res = MessageBox.Show(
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
            var ow = MessageBox.Show(msg + "\n\nOverwrite existing file?", "Confirm Overwrite", MessageBoxButton.YesNo, MessageBoxImage.Warning);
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
