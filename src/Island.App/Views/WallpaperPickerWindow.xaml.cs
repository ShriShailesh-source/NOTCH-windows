using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Island.App.Services;

namespace Island.App.Views;

public partial class WallpaperPickerWindow : Window
{
    private readonly WallpaperService _wallpaperService;
    private readonly IReadOnlyList<WallpaperPreset> _presets;
    private readonly List<Border> _rowBorders = new();
    private WallpaperPreset? _selected;

    public WallpaperPickerWindow(WallpaperService wallpaperService)
    {
        InitializeComponent();
        _wallpaperService = wallpaperService;
        _presets = _wallpaperService.GetPresets();
        _selected = _presets.FirstOrDefault();

        RenderPresetList();
        UpdateHeroPreview();
    }

    private void RenderPresetList()
    {
        PresetsListHost.Children.Clear();
        _rowBorders.Clear();

        foreach (var preset in _presets)
        {
            var row = new Border
            {
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(1.2),
                Padding = new Thickness(10, 8, 12, 8),
                Margin = new Thickness(0, 0, 0, 8),
                Cursor = Cursors.Hand,
                Tag = preset
            };
            row.SetResourceReference(Border.BackgroundProperty, "Brush.SurfaceCard");

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var thumbBorder = new Border
            {
                Width = 64,
                Height = 40,
                CornerRadius = new CornerRadius(7),
                ClipToBounds = true
            };
            if (File.Exists(preset.FilePath))
            {
                thumbBorder.Child = new Image
                {
                    Source = LoadThumbnail(preset.FilePath, 160),
                    Stretch = Stretch.UniformToFill
                };
            }
            Grid.SetColumn(thumbBorder, 0);
            grid.Children.Add(thumbBorder);

            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var title = new TextBlock
            {
                Text = preset.Title,
                Style = (Style)Application.Current.Resources["Type.Body"],
                FontWeight = FontWeights.SemiBold
            };
            var palette = new TextBlock
            {
                Text = preset.PaletteDescription,
                Style = (Style)Application.Current.Resources["Type.Caption"],
                FontSize = 10.5,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            info.Children.Add(title);
            info.Children.Add(palette);

            Grid.SetColumn(info, 2);
            grid.Children.Add(info);

            row.Child = grid;
            row.MouseLeftButtonUp += (_, _) =>
            {
                _selected = preset;
                UpdateSelectionHighlights();
                UpdateHeroPreview();
            };

            PresetsListHost.Children.Add(row);
            _rowBorders.Add(row);
        }

        UpdateSelectionHighlights();
    }

    private void UpdateSelectionHighlights()
    {
        var accent = (Brush)Application.Current.Resources["Brush.AccentPrimary"];
        var normal = (Brush)Application.Current.Resources["Brush.GlassBorder"];

        foreach (var border in _rowBorders)
        {
            bool isSel = ReferenceEquals(border.Tag, _selected);
            border.BorderBrush = isSel ? accent : normal;
            border.SetResourceReference(Border.BackgroundProperty, isSel ? "Brush.ElevatedCard" : "Brush.SurfaceCard");
        }
    }

    private void UpdateHeroPreview()
    {
        if (_selected is null) return;

        HeroTitleText.Text = _selected.Title;
        HeroSubtitleText.Text = _selected.Subtitle;

        if (File.Exists(_selected.FilePath))
            HeroPreviewImage.Source = LoadThumbnail(_selected.FilePath, 760);

        HeroSwatchesPanel.Children.Clear();
        foreach (var hex in _selected.Swatches)
        {
            var color = (Color)ColorConverter.ConvertFromString(hex);
            HeroSwatchesPanel.Children.Add(new Ellipse
            {
                Width = 13,
                Height = 13,
                Margin = new Thickness(0, 0, 7, 0),
                Fill = new SolidColorBrush(color),
                Stroke = (Brush)Application.Current.Resources["Brush.GlassBorder"],
                StrokeThickness = 1
            });
        }
    }

    private static BitmapImage LoadThumbnail(string path, int decodeWidth)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.DecodePixelWidth = decodeWidth;
        bmp.UriSource = new Uri(path, UriKind.Absolute);
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    private void OnApplyClicked(object sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        bool ok = _wallpaperService.ApplyWallpaper(_selected.FilePath);
        StatusText.Text = ok
            ? $"Applied \"{_selected.Title}\" to your Windows desktop."
            : "Could not apply wallpaper. Check logs for details.";
    }

    private void OnRestoreClicked(object sender, RoutedEventArgs e)
        => StatusText.Text = _wallpaperService.RestorePreviousWallpaper()
            ? "Your previous wallpaper is back."
            : "No previous wallpaper has been saved yet.";

    private void OnTitleBarDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
            DragMove();
    }

    private void OnCloseClicked(object sender, RoutedEventArgs e) => Close();
}
