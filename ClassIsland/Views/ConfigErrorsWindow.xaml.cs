using System.Windows;
using ClassIsland.Core;
using ClassIsland.Shared;
using ClassIsland.Shared.Models;
using CommunityToolkit.Mvvm.Input;

namespace ClassIsland.Views;

/// <summary>
/// ConfigErrorsWindow.xaml 的交互逻辑
/// </summary>
public partial class ConfigErrorsWindow
{
    public ConfigErrorsWindow()
    {
        InitializeComponent();
        DataContext = this;
    }

    [RelayCommand]
    private void CopyErrorDetails(ConfigError error)
    {
        Clipboard.SetDataObject(error.Exception.ToString(), false);
    }

    private async void ButtonRestoreBackups_OnClick(object sender, RoutedEventArgs e)
    {
        AppBase.Current.Restart(["-m", "-r"]);
    }
}