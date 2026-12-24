using System;
using System.Windows;
using System.Windows.Media;

namespace Island.App.Services;

/// <summary>Message boxes the island knows about, so it doesn't close while one is waiting for an answer.</summary>
public static class Dialogs
{
    private static int _depth;

    public static bool IsOpen => _depth > 0;

    public static event EventHandler? Closed;

    public static MessageBoxResult Show(Visual source, string message, string title, MessageBoxButton buttons, MessageBoxImage image)
    {
        _depth++;
        try
        {
            var owner = PresentationSource.FromVisual(source)?.RootVisual as Window;
            return owner is { IsVisible: true }
                ? MessageBox.Show(owner, message, title, buttons, image)
                : MessageBox.Show(message, title, buttons, image);
        }
        finally
        {
            _depth--;
            Closed?.Invoke(null, EventArgs.Empty);
        }
    }
}
