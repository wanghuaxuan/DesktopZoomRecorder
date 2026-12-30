using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DesktopZoomRecorder.Models;

namespace DesktopZoomRecorder;

public sealed class AudioDeviceSelectionWindow : Window
{
    private readonly ComboBox _systemAudioComboBox = new();
    private readonly ComboBox _microphoneComboBox = new();

    public AudioDeviceSelectionWindow(
        IReadOnlyList<AudioCaptureDevice> audioDevices,
        bool captureSystemAudio,
        bool captureMicrophone,
        AudioCaptureDevice? selectedSystemAudioDevice,
        AudioCaptureDevice? selectedMicrophoneDevice)
    {
        Title = "选择录音设备";
        Width = 440;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var root = new Grid
        {
            Margin = new Thickness(18)
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var messageText = captureSystemAudio
            ? "请选择录制时使用的 DirectShow 音频设备。本机音频需要选择“立体声混音”、loopback 或虚拟声卡设备；普通耳机/扬声器设备通常录不到正在播放的声音。"
            : "请选择录制时使用的 DirectShow 音频设备。";
        var message = new TextBlock
        {
            Text = messageText,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 14),
            Foreground = new SolidColorBrush(Color.FromRgb(31, 41, 55))
        };
        Grid.SetRow(message, 0);
        root.Children.Add(message);

        var form = new Grid();
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(form, 1);
        root.Children.Add(form);

        var row = 0;
        if (captureSystemAudio)
        {
            AddDeviceRow(form, row++, "本机音频", _systemAudioComboBox, audioDevices, selectedSystemAudioDevice);
        }

        if (captureMicrophone)
        {
            AddDeviceRow(form, row++, "麦克风", _microphoneComboBox, audioDevices, selectedMicrophoneDevice);
        }

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0)
        };

        var okButton = new Button
        {
            Content = "确定",
            MinWidth = 76,
            Height = 30,
            Margin = new Thickness(0, 0, 8, 0),
            IsDefault = true
        };
        okButton.Click += (_, _) =>
        {
            DialogResult = true;
            Close();
        };

        var cancelButton = new Button
        {
            Content = "取消",
            MinWidth = 76,
            Height = 30,
            IsCancel = true
        };

        buttons.Children.Add(okButton);
        buttons.Children.Add(cancelButton);
        Grid.SetRow(buttons, 2);
        root.Children.Add(buttons);

        Content = root;
    }

    public AudioCaptureDevice? SelectedSystemAudioDevice => _systemAudioComboBox.SelectedItem as AudioCaptureDevice;

    public AudioCaptureDevice? SelectedMicrophoneDevice => _microphoneComboBox.SelectedItem as AudioCaptureDevice;

    private static void AddDeviceRow(Grid form, int row, string label, ComboBox comboBox, IReadOnlyList<AudioCaptureDevice> audioDevices, AudioCaptureDevice? selectedDevice)
    {
        form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var labelBlock = new TextBlock
        {
            Text = label,
            Margin = new Thickness(0, 0, 12, 10),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetRow(labelBlock, row);
        Grid.SetColumn(labelBlock, 0);
        form.Children.Add(labelBlock);

        comboBox.MinWidth = 280;
        comboBox.Margin = new Thickness(0, 0, 0, 10);
        comboBox.ItemsSource = audioDevices;
        comboBox.DisplayMemberPath = nameof(AudioCaptureDevice.DisplayName);

        comboBox.SelectedItem = audioDevices.FirstOrDefault(device => string.Equals(device.InputName, selectedDevice?.InputName, StringComparison.OrdinalIgnoreCase))
                                ?? audioDevices.FirstOrDefault();
        Grid.SetRow(comboBox, row);
        Grid.SetColumn(comboBox, 1);
        form.Children.Add(comboBox);
    }
}
