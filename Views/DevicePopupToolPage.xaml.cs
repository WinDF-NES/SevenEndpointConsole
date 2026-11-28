using System;
using System.IO;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SevenEndpoint.Console.Services;
using SevenEndpoint.Console.ViewModels;

namespace SevenEndpoint.Console.Views;

/// <summary>
/// The device-popup settings — master switch, icon treatment, the two popup
/// sounds and one switch per device type — moved out of the developer page.
/// <para>
/// Everything here is rebuilt from <see cref="DevicePopups.Types"/> rather than
/// hand-written in XAML: adding a fourteenth device type must not mean editing
/// a template and forgetting one of the five controls on it.
/// </para>
/// </summary>
public sealed partial class DevicePopupToolPage : Page
{
    private bool _wired;

    public DevicePopupToolPage()
    {
        InitializeComponent();
        DataContext = MainWindow.Shell!.Vm;

        PopupMasterSwitch.IsOn = DevicePopups.Master;
        PopupMatteSwitch.IsOn = AppSettings.AutoMatte;

        BuildSoundRows();
        BuildPopupRows();
        _wired = true;
    }

    private void OnBackClick(object sender, RoutedEventArgs e) =>
        MainWindow.Shell?.OpenTag("dev");

    // ---------------- switches ----------------

    private void OnPopupMatteToggled(object sender, RoutedEventArgs e)
    {
        var on = PopupMatteSwitch.IsOn;
        AppSettings.SetAutoMatte(on);
        if (!_wired) return;

        App.DevLog($"popup icon auto matte = {on}");
        // The line under the rows describes what the next import will do, so it
        // switches to the description of the mode that is now active.
        SetImageHint(on ? "Dev_PopupImageHint" : "Dev_PopupMatteDesc", bad: false);
    }

    private void OnPopupMasterToggled(object sender, RoutedEventArgs e)
    {
        DevicePopups.SetMaster(PopupMasterSwitch.IsOn);
        App.DevLog($"device popups master = {PopupMasterSwitch.IsOn}");
        // The watcher is cheap and idempotent; turning the master on must not
        // require a restart before a plugged stick shows up.
        if (PopupMasterSwitch.IsOn) DeviceWatcher.Start();
    }

    // ---------------- sounds ----------------

    /// <summary>One row per popup sound event (insert / removal): the event
    /// name, what its source currently is, a preview button and a radio menu.</summary>
    private void BuildSoundRows()
    {
        SoundRows.Children.Clear();
        SoundRows.Children.Add(BuildSoundRow("insert", Localization.T("Dev_SoundInsert")));
        SoundRows.Children.Add(BuildSoundRow("remove", Localization.T("Dev_SoundRemove")));
    }

    private static string SoundSourceLabel(string src) =>
        src == PopupSounds.Default ? Localization.T("Dev_SoundDefault")
        : src == PopupSounds.Off ? Localization.T("Dev_SoundOff")
        : Path.GetFileName(src);

    private Grid BuildSoundRow(string which, string title)
    {
        var removal = which == "remove";

        var row = new Grid { Margin = new Thickness(0, 5, 0, 5) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var status = new TextBlock
        {
            Text = SoundSourceLabel(removal ? AppSettings.PopupSoundRemove : AppSettings.PopupSoundInsert),
            FontSize = 12,
            Foreground = Palette.Brush("Muted"),
            Margin = new Thickness(0, 2, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        var head = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        head.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Palette.Brush("Text"),
        });
        head.Children.Add(status);

        var preview = SmallButton(Localization.T("Dev_SoundPreview"), "DevSoundPreview_" + which);
        preview.Margin = new Thickness(0, 0, 8, 0);
        preview.Click += (s, e) => PopupSounds.Play(removal);

        // The source switcher is a radio flyout: the checked item is the
        // setting, so the menu and the status line can never disagree.
        var menu = new MenuFlyout();
        foreach (var item in new (string Key, string Value)[]
                 {
                     ("Dev_SoundUseDefault", PopupSounds.Default),
                     ("Dev_SoundOffItem", PopupSounds.Off),
                 })
        {
            var radio = new RadioMenuFlyoutItem
            {
                Text = Localization.T(item.Key),
                Tag = item.Value,
                GroupName = "sound_" + which,
                IsChecked = (removal ? AppSettings.PopupSoundRemove : AppSettings.PopupSoundInsert) == item.Value,
            };
            radio.Click += (s, e) =>
            {
                AppSettings.SetPopupSound(which, item.Value);
                App.DevLog($"popup sound {which} = {item.Value}");
                status.Text = SoundSourceLabel(item.Value);
            };
            menu.Items.Add(radio);
        }

        var pickItem = new MenuFlyoutItem { Text = Localization.T("Dev_SoundPick") };
        pickItem.Click += async (s, e) =>
        {
            var file = await PickSoundAsync();
            if (file is null) return;
            AppSettings.SetPopupSound(which, file.Path);
            App.DevLog($"popup sound {which} = '{file.Path}'");
            status.Text = SoundSourceLabel(file.Path);
        };
        menu.Items.Add(pickItem);

        var more = SmallButton("⋯", "DevSoundSource_" + which);
        more.Padding = new Thickness(8, 2, 8, 5);
        // No right margin: unlike the device rows there is no switch behind it,
        // so the button itself has to end on the card's inner edge.
        AutomationProperties.SetName(more, title);
        more.Flyout = menu;

        Grid.SetColumn(head, 0);
        Grid.SetColumn(preview, 1);
        Grid.SetColumn(more, 2);
        row.Children.Add(head);
        row.Children.Add(preview);
        row.Children.Add(more);
        return row;
    }

    private static async System.Threading.Tasks.Task<Windows.Storage.StorageFile?> PickSoundAsync()
    {
        var shell = MainWindow.Shell;
        if (shell is null) return null;

        var picker = new Windows.Storage.Pickers.FileOpenPicker
        {
            SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.MusicLibrary,
        };
        WinRT.Interop.InitializeWithWindow.Initialize(
            picker, WinRT.Interop.WindowNative.GetWindowHandle(shell));

        foreach (var ext in new[] { ".wav", ".mp3", ".wma", ".m4a", ".flac", ".aac" })
        {
            picker.FileTypeFilter.Add(ext);
        }

        return await picker.PickSingleFileAsync();
    }

    // ---------------- device rows ----------------

    private readonly System.Collections.ObjectModel.ObservableCollection<DeviceRow> _rows = new();

    private void BuildPopupRows()
    {
        _rows.Clear();
        SetImageHint(AppSettings.AutoMatte ? "Dev_PopupImageHint" : "Dev_PopupMatteDesc", bad: false);

        foreach (var type in DevicePopups.Types)
        {
            _rows.Add(new DeviceRow
            {
                Key = type.Key,
                Kind = type.Kind,
                Name = Localization.T("Popup_Type_" + type.Key),
                Enabled = type.Enabled,
                HasCustom = NotifyIcons.HasCustom(type.Key),
            });
        }

        PopupList.ItemsSource = _rows;
    }

    private static DeviceRow? RowOf(object sender) =>
        (sender as FrameworkElement)?.DataContext as DeviceRow;

    // Import runs the picture through the same matte/scale pass the shipped set
    // went through, so a random screenshot ends up looking like it belongs next
    // to the others.
    private async void OnPickImage(object sender, RoutedEventArgs e)
    {
        var row = RowOf(sender);
        if (row is null) return;

        var file = await PickImageAsync();
        if (file is null) return;

        bool ok;
        try
        {
            ok = await NotifyIcons.ImportAsync(row.Key, file.Path, AppSettings.AutoMatte);
        }
        catch (System.Exception ex)
        {
            App.DevLog("popup: import failed — " + ex.Message);
            ok = false;
        }

        if (!ok)
        {
            SetImageHint("Dev_PopupImageFail", bad: true);
            return;
        }

        row.Refresh();
        SetImageHint("Dev_PopupImageDone", bad: false);
    }

    private void OnResetImage(object sender, RoutedEventArgs e)
    {
        var row = RowOf(sender);
        if (row is null) return;

        NotifyIcons.Reset(row.Key);
        App.DevLog($"popup: image {row.Key} back to default");
        row.Refresh();
        SetImageHint("Dev_PopupImageResetDone", bad: false);
    }

    private void OnTestPopup(object sender, RoutedEventArgs e)
    {
        var row = RowOf(sender);
        if (row is not null) DevicePopups.ShowTest(row.Kind);
    }

    private void OnTypeToggled(object sender, RoutedEventArgs e)
    {
        var row = RowOf(sender);
        if (row is null) return;

        var on = (sender as ToggleSwitch)?.IsOn == true;
        DevicePopups.SetEnabled(row.Key, on);
        App.DevLog($"popup {row.Key} = {on}");
    }

    private static Button SmallButton(string text, string automationId)
    {
        var button = new Button
        {
            Content = text,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetAutomationId(button, automationId);
        return button;
    }

    private static async System.Threading.Tasks.Task<Windows.Storage.StorageFile?> PickImageAsync()
    {
        var shell = MainWindow.Shell;
        if (shell is null) return null;

        var picker = new Windows.Storage.Pickers.FileOpenPicker
        {
            SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.PicturesLibrary,
            ViewMode = Windows.Storage.Pickers.PickerViewMode.Thumbnail,
        };
        // A desktop picker without an owner window shows up behind everything.
        WinRT.Interop.InitializeWithWindow.Initialize(
            picker, WinRT.Interop.WindowNative.GetWindowHandle(shell));

        foreach (var ext in new[] { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff" })
        {
            picker.FileTypeFilter.Add(ext);
        }

        return await picker.PickSingleFileAsync();
    }

    private void SetImageHint(string key, bool bad)
    {
        PopupImageHint.Text = Localization.T(key);
        PopupImageHint.Foreground = Palette.Brush(bad ? "Bad" : "Muted");
    }
}

/// <summary>
/// One device type on the popup page. The thumbnail and the "restore" button are
/// rebuilt from disk when an import or a reset lands, so the row carries both.
/// </summary>
public sealed class DeviceRow : System.ComponentModel.INotifyPropertyChanged
{
    public string Key { get; init; } = "";
    public DevicePopupKind Kind { get; init; }
    public string Name { get; init; } = "";
    public bool Enabled { get; init; }
    public bool HasCustom { get; set; }

    public ImageSource? Icon => NotifyIcons.Load(Key);

    public Visibility ResetVisibility => HasCustom ? Visibility.Visible : Visibility.Collapsed;

    // The image and the reset button are the only values that change while the
    // page is open; everything else is fixed at build time.
    public ViewModels.StringsViewModel Strings => ViewModels.StringsViewModel.Instance;

    public void Refresh()
    {
        HasCustom = NotifyIcons.HasCustom(Key);
        Raise(nameof(Icon));
        Raise(nameof(ResetVisibility));
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    private void Raise(string name) =>
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(name));
}
