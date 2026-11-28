using System.Windows;
using System.Windows.Input;

namespace Isla.Settings;

/// <summary>
/// The settings window. Every control is bound to <see cref="SettingsViewModel"/>,
/// which applies changes instantly; this code-behind only handles two view details.
/// </summary>
public partial class SettingsWindow : Window
{
    private readonly Action openSettingsFile;

    public SettingsWindow(SettingsViewModel vm, Action openSettingsFile)
    {
        InitializeComponent();
        DataContext = vm;
        this.openSettingsFile = openSettingsFile;
    }

    private void OnOpenFileClick(object sender, RoutedEventArgs e) => openSettingsFile();

    // Pressing Enter in the world-clock box adds it, like clicking "Add".
    private void OnClockKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is SettingsViewModel vm && vm.AddClockCommand.CanExecute(null))
        {
            vm.AddClockCommand.Execute(null);
        }
    }
}
