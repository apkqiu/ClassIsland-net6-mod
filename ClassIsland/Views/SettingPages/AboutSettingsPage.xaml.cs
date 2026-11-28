using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using ClassIsland.Core.Abstractions.Controls;
using ClassIsland.Core.Attributes;
using ClassIsland.Core.Enums.SettingsWindow;
using ClassIsland.Services;
using ClassIsland.ViewModels.SettingsPages;
using MaterialDesignThemes.Wpf;
using Sentry;

namespace ClassIsland.Views.SettingPages;

/// <summary>
/// AboutSettingsPage.xaml 的交互逻辑
/// </summary>
[SettingsPageInfo("about", "关于 ClassIsland", PackIconKind.InfoCircleOutline, PackIconKind.InfoCircle, SettingsPageCategory.About)]
public partial class AboutSettingsPage : SettingsPageBase
{
    public AboutSettingsViewModel ViewModel { get; } = new();


    public SettingsService SettingsService { get; }

    public DiagnosticService DiagnosticService { get; }

    public AboutSettingsPage(SettingsService settingsService, DiagnosticService diagnosticService)
    {
        DataContext = this;
        SettingsService = settingsService;
        DiagnosticService = diagnosticService;
        InitializeComponent();
    }


    private void UIElement_OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!e.Handled)
        {
            // ListView拦截鼠标滚轮事件
            e.Handled = true;

            // 激发一个鼠标滚轮事件，冒泡给外层ListView接收到
            MouseWheelEventArgs eventArg = new(e.MouseDevice, e.Timestamp, e.Delta)
            {
                RoutedEvent = UIElement.MouseWheelEvent,
                Source = sender
            };
            UIElement? parent = ((System.Windows.Controls.Control)sender).Parent as UIElement;
            parent?.RaiseEvent(eventArg);
        }
    }


    private async void Sayings_OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (ViewModel.IsSayingBusy)
        {
            return;
        }

        if (ViewModel.SayingsCollection.Count <= 0)
        {
            var stream = Application.GetResourceStream(new Uri("/Assets/Tellings.txt", UriKind.Relative))?.Stream;
            if (stream == null)
            {
                return;
            }

            var sayings = await new StreamReader(stream).ReadToEndAsync();
            ObservableCollection<string> collection = new(sayings.Split("\r\n"));
            var countRaw = collection.Count;
            for (var i = 0; i < countRaw; i++)
            {
                var randomIndex = ViewModel.Random.Next(0, collection.Count - 1);
                ViewModel.SayingsCollection.Add(collection[randomIndex]);
                collection.RemoveAt(randomIndex);
            }
        }
        //Console.WriteLine(ViewModel.SayingsCollection.Count);
        if (ViewModel.SayingsCollection.Count > 0)
        {
            ViewModel.Sayings = ViewModel.SayingsCollection[0];
            ViewModel.SayingsCollection.RemoveAt(0);
        }
        SentrySdk.Metrics.Increment("views.settings.about.sayings.click");
    }
}