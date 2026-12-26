using System.Windows;
using Serpentine_Utility.ViewModels;

namespace Serpentine_Utility;

/// <summary>
/// Interaction logic for MainWindow.xaml: creates ViewModel, starts read services
/// (Xbox/XInput, Serpentine HID, optional serial) after loading the view
/// and stops them on window close.
/// </summary>
public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel = new();

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _viewModel;
        Loaded += (_, _) => _viewModel.Start();
        Closed += (_, _) => _viewModel.Stop();
    }

    // Device lists refresh on drop-down open — USB/BT devices
    // may have been connected since app start.
    private void HidCombo_DropDownOpened(object sender, EventArgs e) => _viewModel.RefreshDevices();

    private void SerialCombo_DropDownOpened(object sender, EventArgs e) => _viewModel.RefreshSerialPorts();
}
