using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Island.Core.Intelligence;

namespace Island.App.Views;

public partial class CommandCentreWindow : Window
{
    private readonly Func<string, QuickCommandResult> _evaluator;
    private readonly Action<string, string?> _actionDispatcher;
    private QuickCommandResult _currentResult = new();
    private int _selectedIndex = -1;
    private readonly List<(Button Btn, string ActionKind, string? Target)> _resultRows = new();

    public CommandCentreWindow(
        Func<string, QuickCommandResult> evaluator,
        Action<string, string?> actionDispatcher)
    {
        InitializeComponent();
        _evaluator = evaluator;
        _actionDispatcher = actionDispatcher;
        Loaded += (_, _) =>
        {
            PositionNearTopCenter();
            RefreshResults(string.Empty);
            QueryTextBox.Focus();
        };
    }

    private void PositionNearTopCenter()
    {
        var work = SystemParameters.WorkArea;
        Left = work.Left + ((work.Width - Width) / 2.0);
        Top = work.Top + 68.0;
    }

    private void OnQueryTextChanged(object sender, TextChangedEventArgs e)
        => RefreshResults(QueryTextBox.Text);

    private void RefreshResults(string query)
    {
        _currentResult = _evaluator(query);
        HeadlineText.Text = _currentResult.Headline;
        DetailText.Text = _currentResult.Detail;
        ConfirmationBanner.Visibility = _currentResult.RequiresConfirmation
            ? Visibility.Visible
            : Visibility.Collapsed;
        ConfirmPromptText.Text = _currentResult.ConfirmationPrompt ?? "Confirm action?";

        ResultsPanel.Children.Clear();
        _resultRows.Clear();
        _selectedIndex = _currentResult.Items.Count > 0 ? 0 : -1;

        for (int idx = 0; idx < _currentResult.Items.Count; idx++)
        {
            var item = _currentResult.Items[idx];
            var btn = new Button
            {
                Style = (Style)Application.Current.Resources["SecondaryGlassButtonStyle"],
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 0, 6)
            };

            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = item.Label,
                Style = (Style)Application.Current.Resources["Type.Body"],
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            if (!string.IsNullOrWhiteSpace(item.Detail))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = item.Detail,
                    Style = (Style)Application.Current.Resources["Type.Caption"],
                    FontSize = 11.5,
                    Margin = new Thickness(0, 1, 0, 0),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }

            btn.Content = stack;
            var itemAction = item.ActionKind ?? _currentResult.ActionKind ?? string.Empty;
            var itemTarget = item.TargetPath ?? _currentResult.ActionTarget;
            btn.Click += (_, _) =>
            {
                if (!string.IsNullOrWhiteSpace(itemAction))
                    DispatchAndClose(itemAction, itemTarget);
            };
            _resultRows.Add((btn, itemAction, itemTarget));
            ResultsPanel.Children.Add(btn);
        }
        UpdateRowHighlight();
    }

    private void UpdateRowHighlight()
    {
        for (int i = 0; i < _resultRows.Count; i++)
        {
            _resultRows[i].Btn.BorderBrush = i == _selectedIndex
                ? (System.Windows.Media.Brush)Application.Current.Resources["Brush.AccentPrimary"]
                : (System.Windows.Media.Brush)Application.Current.Resources["Brush.GlassBorder"];
        }
    }

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
        else if (e.Key == Key.Down && _resultRows.Count > 0)
        {
            e.Handled = true;
            _selectedIndex = (_selectedIndex + 1) % _resultRows.Count;
            UpdateRowHighlight();
        }
        else if (e.Key == Key.Up && _resultRows.Count > 0)
        {
            e.Handled = true;
            _selectedIndex = _selectedIndex <= 0 ? _resultRows.Count - 1 : _selectedIndex - 1;
            UpdateRowHighlight();
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            // The first Enter confirms; after Cancel it brings the question back
            if (_currentResult.RequiresConfirmation && ConfirmationBanner.Visibility != Visibility.Visible)
            {
                ConfirmationBanner.Visibility = Visibility.Visible;
                return;
            }
            if (_selectedIndex >= 0 && _selectedIndex < _resultRows.Count &&
                !string.IsNullOrWhiteSpace(_resultRows[_selectedIndex].ActionKind))
            {
                var row = _resultRows[_selectedIndex];
                DispatchAndClose(row.ActionKind, row.Target);
                return;
            }
            if (!string.IsNullOrWhiteSpace(_currentResult.ActionKind))
                DispatchAndClose(_currentResult.ActionKind!, _currentResult.ActionTarget);
        }
    }

    private void OnConfirmActionClicked(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_currentResult.ActionKind))
            DispatchAndClose(_currentResult.ActionKind!, _currentResult.ActionTarget);
    }

    private void OnCancelActionClicked(object sender, RoutedEventArgs e)
        => ConfirmationBanner.Visibility = Visibility.Collapsed;

    private void DispatchAndClose(string actionKind, string? target)
    {
        Close();
        _actionDispatcher(actionKind, target);
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        try
        {
            if (IsVisible)
                Close();
        }
        catch
        {
        }
    }
}
