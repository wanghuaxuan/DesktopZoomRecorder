using System.Windows;
using System.Windows.Controls;
using DesktopZoomRecorder.Services;

namespace DesktopZoomRecorder;

public sealed class PlaybackDeviceSelectionWindow : Window
{
    private readonly ComboBox _comboBox = new();

    public PlaybackDeviceSelectionWindow(IReadOnlyList<WasapiLoopbackRecorder.PlaybackDevice> devices, string? selectedDeviceId)
    {
        Title = "选择本机音频播放设备";
        Width = 420;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var root = new StackPanel { Margin = new Thickness(18) };
        root.Children.Add(new TextBlock
        {
            Text = "请选择要抓取声音的 Windows 播放设备。",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        });

        _comboBox.ItemsSource = devices;
        _comboBox.SelectedItem = devices.FirstOrDefault(device => device.Id == selectedDeviceId) ?? devices.FirstOrDefault();
        _comboBox.MinWidth = 340;
        _comboBox.Margin = new Thickness(0, 0, 0, 16);
        root.Children.Add(_comboBox);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        var okButton = new Button { Content = "确定", MinWidth = 76, Height = 30, Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
        okButton.Click += (_, _) =>
        {
            DialogResult = true;
            Close();
        };
        buttons.Children.Add(okButton);
        buttons.Children.Add(new Button { Content = "取消", MinWidth = 76, Height = 30, IsCancel = true });
        root.Children.Add(buttons);
        Content = root;
    }

    public WasapiLoopbackRecorder.PlaybackDevice? SelectedDevice => _comboBox.SelectedItem as WasapiLoopbackRecorder.PlaybackDevice;
}
