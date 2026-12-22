using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using BCCL.Core.App;
using BCCL.Core.App.Localization;
using Microsoft.Win32;

namespace BCCL;

public partial class CaptureSettings
{
    private static readonly (int Width, int Height)[] Presets = [(1280, 720), (1920, 1080), (2560, 1440), (3840, 2160), (7680, 4320)];
    private (int Width, int Height) customSize = (1920, 1080);
    private int customRate = 50, lastQuality = 1, lastRate;
    private bool recording, editing;
    private CaptureMode mode;

    public CaptureSettings()
    {
        InitializeComponent();
        DigitsOnly(DelayValue);
        EnableKeyboardClick(Browse, BrowseFolder);
        RefreshComboLabels();
        WeakLanguageChanged.Add(this, RefreshLanguage);
        Loaded += (_, _) => RefreshHotkey();
    }

    internal void Initialize(bool isRecording)
    {
        recording = isRecording;
        FrameRatePanel.Visibility = IncludeMicrophone.Visibility = recording ? Visibility.Visible : Visibility.Collapsed;
        if (recording)
        {
            FrameRate.SetResourceReference(ToolTipProperty, "Tools.Capture.FrameRate.Help");
            Quality.SetResourceReference(ToolTipProperty, "Tools.Capture.VideoQuality.Help");
        }
        else
            HideLauncher.SetResourceReference(ToolTipProperty, "Tools.Capture.HideLauncher.ScreenshotHelp");
        foreach (var option in new[] { HideLauncher, IncludePointer, IncludeMicrophone })
        {
            option.SetBinding(System.Windows.Automation.AutomationProperties.NameProperty,
                new Binding(nameof(MyCheckBox.Text)) { Source = option });
            option.Focusable = true;
            option.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Space) return;
                option.SetChecked(option.Checked != true, true);
                e.Handled = true;
            };
        }
        var configured = recording ? Config.Preference.CaptureVideoFolder : Config.Preference.CaptureImageFolder;
        if (string.IsNullOrWhiteSpace(configured))
        {
            var home = Environment.GetFolderPath(recording ? Environment.SpecialFolder.MyVideos : Environment.SpecialFolder.MyPictures);
            if (string.IsNullOrEmpty(home)) home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            configured = Path.Combine(home, "BCCL");
        }
        Folder.Text = configured;
        RefreshHotkey();
    }

    internal (int Width, int Height) OutputSize => Quality.SelectedIndex == 5 ? customSize : Presets[Math.Max(Quality.SelectedIndex, 0)];
    internal int? Fps => FrameRate.SelectedIndex switch { 1 => 60, 2 => 120, 3 => null, 4 => 500, 5 => customRate, _ => 30 };
    internal CaptureMode Mode => mode;
    internal bool HideLauncherWindow => HideLauncher.Checked == true;
    internal bool ShowPointer => IncludePointer.Checked == true;
    internal bool RecordMicrophone => IncludeMicrophone.Checked == true;

    internal bool TryGetDelay(out TimeSpan delay)
    {
        delay = TimeSpan.Zero;
        if (string.IsNullOrEmpty(DelayValue.Text)) return true;
        if (!long.TryParse(DelayValue.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var count)) return false;
        var milliseconds = count * (DelayUnit.SelectedIndex switch { 0 => 1L, 2 => 60_000L, _ => 1_000L });
        if (milliseconds > int.MaxValue) return false;
        delay = TimeSpan.FromMilliseconds(milliseconds);
        return true;
    }

    internal string GetFolder()
    {
        var path = Environment.ExpandEnvironmentVariables(Folder.Text.Trim().Trim('"'));
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException();
        return Path.GetFullPath(path);
    }

    private void FolderChanged(object sender, KeyboardFocusChangedEventArgs e)
    {
        try { GetFolder(); PersistFolder(); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { }
    }

    internal void PersistFolder()
    {
        if (recording) Config.Preference.CaptureVideoFolder = Folder.Text.Trim();
        else Config.Preference.CaptureImageFolder = Folder.Text.Trim();
    }

    private void BrowseClick(object sender, MouseButtonEventArgs e) => BrowseFolder();

    private void BrowseFolder()
    {
        var dialog = new OpenFolderDialog { Title = Lang.Text("Tools.Capture.SaveLocation") };
        if (Directory.Exists(Folder.Text)) dialog.InitialDirectory = Folder.Text;
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        Folder.Text = dialog.FolderName;
        PersistFolder();
    }

    private void QualityChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || editing || Quality.SelectedIndex < 0) return;
        if (Quality.SelectedIndex == 5 && !EditQuality()) { ResetSelection(Quality, lastQuality); return; }
        lastQuality = Quality.SelectedIndex;
    }

    private void FrameRateChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || editing || FrameRate.SelectedIndex < 0) return;
        if (FrameRate.SelectedIndex == 5 && !EditFrameRate()) { ResetSelection(FrameRate, lastRate); return; }
        lastRate = FrameRate.SelectedIndex;
        GameCaptureHelp.Visibility = Fps == 500 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CustomQualityClick(object sender, MouseButtonEventArgs e)
    {
        if (Quality.SelectedIndex != 5) return;
        e.Handled = true;
        EditQuality();
    }

    private void CustomFrameRateClick(object sender, MouseButtonEventArgs e)
    {
        if (FrameRate.SelectedIndex != 5) return;
        e.Handled = true;
        if (EditFrameRate()) GameCaptureHelp.Visibility = Fps == 500 ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool EditQuality()
    {
        Quality.IsDropDownOpen = false;
        var values = NumberDialog(Lang.Text("Tools.Capture.CustomQuality"), 8192,
            ("Tools.Capture.Width", customSize.Width), ("Tools.Capture.Height", customSize.Height));
        if (values is null) return false;
        customSize = (values[0], values[1]);
        return true;
    }

    private bool EditFrameRate()
    {
        FrameRate.IsDropDownOpen = false;
        var values = NumberDialog(Lang.Text("Tools.Capture.CustomFps"), 500, ("Tools.Capture.FrameRate", customRate));
        if (values is null) return false;
        customRate = values[0];
        return true;
    }

    private void ResetSelection(ComboBox box, int value)
    {
        editing = true;
        box.SelectedIndex = value;
        editing = false;
    }

    private static void RefreshLanguage(CaptureSettings settings) => ModBase.RunInUi(() =>
    {
        settings.RefreshComboLabels();
        settings.RefreshHotkey();
    });

    private void RefreshHotkey()
    {
        var gesture = CaptureHotkeys.Read(recording);
        var caption = CaptureHotkeys.Format(gesture);
        if (gesture is not null && Window.GetWindow(this) is FormMain { MediaHotkeys: { } hotkeys } && !hotkeys.IsRegistered(recording))
            caption = Lang.Text("Tools.Capture.Hotkey.Unavailable", caption);
        HotkeyButton.Content = caption;
        System.Windows.Automation.AutomationProperties.SetName(HotkeyButton, Lang.Text("Tools.Capture.Hotkey.Label") + " " + caption);
    }

    private void EditHotkey(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is not FormMain { MediaHotkeys: { } hotkeys } owner) return;
        var gesture = CaptureHotkeys.Read(recording);
        var panel = new StackPanel { Margin = new Thickness(18) };
        var dialog = CapturePicker.CreateDialog(owner, panel, Lang.Text(recording ? "Tools.Capture.Hotkey.RecordTitle" : "Tools.Capture.Hotkey.ScreenshotTitle"));
        var input = new MyTextBox { IsReadOnly = true, Text = CaptureHotkeys.Format(gesture), Height = 32, Margin = new Thickness(0, 0, 0, 8) };
        System.Windows.Automation.AutomationProperties.SetName(input, dialog.Title);
        panel.Children.Add(input);
        panel.Children.Add(new TextBlock { Text = Lang.Text("Tools.Capture.Hotkey.Help"), TextWrapping = TextWrapping.Wrap });
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 5, 0, 0) };
        error.SetResourceReference(TextBlock.ForegroundProperty, "ColorBrushRedLight");
        panel.Children.Add(error);
        input.PreviewKeyDown += (_, keyEvent) =>
        {
            var key = keyEvent.Key == Key.System ? keyEvent.SystemKey : keyEvent.Key;
            var modifiers = Keyboard.Modifiers;
            if (modifiers == ModifierKeys.None && key is Key.Escape or Key.Enter or Key.Tab ||
                key == Key.Tab && modifiers == ModifierKeys.Shift) return;
            keyEvent.Handled = true;
            if (keyEvent.IsRepeat || key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt) return;
            if (modifiers == ModifierKeys.None && key is Key.Back or Key.Delete) gesture = null;
            else if (CaptureHotkeys.CreateGesture(key, modifiers) is { } candidate) gesture = candidate;
            else
            {
                error.Text = Lang.Text("Tools.Capture.Hotkey.Invalid");
                error.Visibility = Visibility.Visible;
                return;
            }
            error.Visibility = Visibility.Collapsed;
            input.Text = CaptureHotkeys.Format(gesture);
        };
        CapturePicker.AddDialogButtons(dialog, panel, () => hotkeys.Save(recording, gesture));
        dialog.Loaded += (_, _) => input.Focus();
        hotkeys.BeginEdit();
        try { dialog.ShowDialog(); }
        finally
        {
            hotkeys.EndEdit();
            RefreshHotkey();
        }
    }

    private void RefreshComboLabels()
    {
        // WPF caches a combo item's display content when it is selected.
        editing = true;
        try
        {
            foreach (var box in new[] { Quality, FrameRate, DelayUnit })
            {
                var index = box.SelectedIndex;
                box.SelectedIndex = -1;
                foreach (ComboBoxItem item in box.Items)
                    if (item.Tag is string key) item.Content = Lang.Text(key);
                box.SelectedIndex = index;
            }
        }
        finally { editing = false; }
    }

    private int[]? NumberDialog(string title, int maximum, params (string Key, int Value)[] fields)
    {
        var panel = new StackPanel { Margin = new Thickness(18) };
        var dialog = CapturePicker.CreateDialog(Window.GetWindow(this), panel, title);
        var inputs = new List<MyTextBox>();
        foreach (var field in fields)
        {
            var label = new TextBlock { Text = Lang.Text(field.Key), Margin = new Thickness(0, 0, 0, 4) };
            var input = new MyTextBox { Text = field.Value.ToString(CultureInfo.InvariantCulture), Height = 30,
                MaxLength = 4, Margin = new Thickness(0, 0, 0, 10) };
            System.Windows.Automation.AutomationProperties.SetName(input, label.Text);
            DigitsOnly(input);
            inputs.Add(input);
            panel.Children.Add(label);
            panel.Children.Add(input);
        }
        var result = new int[inputs.Count];
        CapturePicker.AddDialogButtons(dialog, panel, () =>
        {
            for (var i = 0; i < inputs.Count; i++)
            {
                if (int.TryParse(inputs[i].Text, NumberStyles.None, CultureInfo.InvariantCulture, out result[i]) &&
                    result[i] >= 1 && result[i] <= maximum) continue;
                inputs[i].Focus();
                inputs[i].SelectAll();
                return Lang.Text("Tools.Capture.NumberRange", maximum);
            }
            return null;
        });
        dialog.Loaded += (_, _) => { inputs[0].Focus(); inputs[0].SelectAll(); };
        return dialog.ShowDialog() == true ? result : null;
    }

    private void ModeChecked(object sender, RoutedEventArgs e)
    {
        var button = (RadioButton)sender;
        mode = Enum.Parse<CaptureMode>((string)button.Tag);
        AnimateMode(button, 2);
        if (IsLoaded) HintService.Hint(Lang.Text("Tools.Capture.Selected", button.Content), HintType.Success);
    }

    private void ModeUnchecked(object sender, RoutedEventArgs e) => AnimateMode((RadioButton)sender, 0);

    private static void AnimateMode(RadioButton button, double value)
    {
        if (button.RenderTransform is not TranslateTransform transform)
        {
            transform = new TranslateTransform();
            button.RenderTransform = transform;
        }
        var from = transform.Y;
        transform.BeginAnimation(TranslateTransform.YProperty, null);
        transform.Y = value;
        if (button.IsLoaded && Config.Debug.AnimationSpeed < 30 && SystemParameters.ClientAreaAnimation)
            transform.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(from, value, TimeSpan.FromMilliseconds(130)) { FillBehavior = FillBehavior.Stop });
    }

    private static void DigitsOnly(TextBox box)
    {
        static bool Digits(string value) => value.All(char.IsAsciiDigit);
        box.PreviewTextInput += (_, e) => e.Handled = !Digits(e.Text);
        DataObject.AddPastingHandler(box, (_, e) =>
        {
            if (e.DataObject.GetData(DataFormats.UnicodeText) is not string text || !Digits(text)) e.CancelCommand();
        });
    }

    internal static void EnableKeyboardClick(MyButton button, Action click)
    {
        button.SetResourceReference(FocusVisualStyleProperty, SystemParameters.FocusVisualStyleKey);
        button.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Space)) return;
            e.Handled = true;
            if (!e.IsRepeat && button.IsEnabled) click();
        };
    }
}
