using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace PowerForge.Compiler.App;

/// <summary>Opens a file or folder by path when a native picker is unavailable.</summary>
public sealed partial class OpenPathWindow : Window
{
    /// <summary>Creates the path entry dialog.</summary>
    public OpenPathWindow() : this("Open path", "Script, module folder, or project file", "Open") { }

    internal OpenPathWindow(string title, string label, string action, string? suggestedPath = null)
    {
        InitializeComponent();
        Title = title;
        PathLabel.Text = label;
        AutomationProperties.SetName(PathField, label);
        OpenButton.Content = action;
        PathField.Text = suggestedPath;
        OpenButton.IsEnabled = !string.IsNullOrWhiteSpace(suggestedPath);
        Opened += (_, _) => PathField.Focus();
        PathField.TextChanged += (_, _) => OpenButton.IsEnabled = !string.IsNullOrWhiteSpace(PathField.Text);
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();

    private void OnOpen(object? sender, RoutedEventArgs e) => Close(PathField.Text?.Trim().Trim('"'));
}
