using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace Isla.Settings;

/// <summary>
/// The frameless dark settings window. Every control is bound to <see cref="SettingsViewModel"/>,
/// which applies changes instantly; code-behind handles only view/window chrome actions.
/// </summary>
public partial class SettingsWindow : Window
{
    private const int DwmWindowCornerPreference = 33;
    private const int DwmRoundCorners = 2;

    private readonly Action openSettingsFile;
    private readonly Action? quitApp;

    public SettingsWindow(SettingsViewModel vm, Action openSettingsFile, Action? quitApp = null)
    {
        InitializeComponent();
        DataContext = vm;
        this.openSettingsFile = openSettingsFile;
        this.quitApp = quitApp;
        QuitButton.Visibility = quitApp is null ? Visibility.Collapsed : Visibility.Visible;
        KeyDown += OnWindowKeyDown;
        SourceInitialized += OnSourceInitialized;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            var preference = DwmRoundCorners;
            _ = DwmSetWindowAttribute(hwnd, DwmWindowCornerPreference, ref preference, sizeof(int));
        }
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private void OnOpenFileClick(object sender, RoutedEventArgs e) => openSettingsFile();

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnQuitClick(object sender, RoutedEventArgs e) => quitApp?.Invoke();

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
        }
    }

    // Pressing Enter in the world-clock box adds it, like clicking "Add".
    private void OnClockKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is SettingsViewModel vm && vm.AddClockCommand.CanExecute(null))
        {
            vm.AddClockCommand.Execute(null);
        }
    }

    // Typing '#' when a leading '#' already sits outside the selection keeps a single '#' and stable caret.
    private void OnHexPreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (sender is not System.Windows.Controls.TextBox box || !e.Text.StartsWith('#'))
        {
            return;
        }

        var beforeSelection = box.Text[..box.SelectionStart];
        if (beforeSelection.TrimStart().StartsWith('#'))
        {
            var insert = e.Text.TrimStart('#');
            var start = box.SelectionStart;
            box.Text = beforeSelection + insert + box.Text[(start + box.SelectionLength)..];
            box.CaretIndex = start + insert.Length;
            e.Handled = true;
        }
    }
}
