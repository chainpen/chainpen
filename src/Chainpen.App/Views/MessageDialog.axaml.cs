using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Chainpen.App.Localization;

namespace Chainpen.App.Views;

/// <summary>Whether a message is about a problem (red warning icon) or just information (no icon).</summary>
public enum MessageTone
{
    Problem,
    Information,
}

public partial class MessageDialog : UserControl
{
    private readonly TaskCompletionSource _closed = new();

    public MessageDialog()
        : this(string.Empty, [], Strings.Common_Close)
    {
    }

    /// <param name="closeLabel">Names what closing does ("Got it", "Close"); never "OK".</param>
    /// <param name="tone">Information (About, "you're up to date") has no warning icon, so it doesn't read as an error.</param>
    public MessageDialog(string title, IReadOnlyList<string> paragraphs, string closeLabel, MessageTone tone = MessageTone.Problem)
    {
        InitializeComponent();
        Heading.Text = title;
        Icon.IsVisible = tone == MessageTone.Problem;
        foreach (string paragraph in paragraphs)
        {
            Lines.Children.Add(new TextBlock { Text = paragraph, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        }

        OkButton.Content = closeLabel;
        AttachedToVisualTree += (_, _) => OkButton.Focus();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                _closed.TrySetResult();
                e.Handled = true;
            }
        };
    }

    public Task Closed => _closed.Task;

    /// <summary>Whether it was closed with the second button (<see cref="AddSecondButton"/>).</summary>
    public bool ChoseSecond { get; private set; }

    /// <summary>A second way to close it, beside the main button, such as "Show changes on the page".</summary>
    public void AddSecondButton(string label)
    {
        SecondButton.Content = label;
        SecondButton.IsVisible = true;
    }

    private void OnSecond(object? sender, RoutedEventArgs e)
    {
        ChoseSecond = true;
        _closed.TrySetResult();
    }

    /// <summary>Rows of three columns above the paragraphs, such as a kind, a count and what can be done (FS-954, A4).</summary>
    /// <param name="after">How many paragraphs come before it.</param>
    public void AddTable(IReadOnlyList<(string Name, string Count, string Detail)> rows, int after = 0)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var table = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 16, RowSpacing = 6, Margin = new Avalonia.Thickness(0, 4, 0, 6) };
        for (int i = 0; i < rows.Count; i++)
        {
            table.RowDefinitions.Add(new RowDefinition(Avalonia.Controls.GridLength.Auto));
            (string name, string count, string detail) = rows[i];
            TextBlock[] cells =
            [
                new() { Text = name, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                new() { Text = count, TextAlignment = int.TryParse(count, out _) ? Avalonia.Media.TextAlignment.Right : Avalonia.Media.TextAlignment.Left },
                new() { Text = detail, Classes = { "muted" } },
            ];
            for (int column = 0; column < cells.Length; column++)
            {
                Grid.SetRow(cells[column], i);
                Grid.SetColumn(cells[column], column);
                table.Children.Add(cells[column]);
            }
        }

        Lines.Children.Insert(Math.Min(after, Lines.Children.Count), table);
    }

    private void OnClose(object? sender, RoutedEventArgs e) => _closed.TrySetResult();
}
