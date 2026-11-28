using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SevenEndpoint.Console.Services;
using Windows.Security.Credentials.UI;
using Windows.UI;

namespace SevenEndpoint.Console.Views;

/// <summary>How a verification ended. Cancelling is not a failed attempt — it
/// must not count towards the lockout.</summary>
public enum AuthOutcome
{
    Ok,
    Failed,
    Cancelled,
}

/// <summary>
/// The dialogs behind the Management section of Settings: proving a level,
/// setting the password, tuning the lockout policy, and choosing which methods
/// satisfy a level.
/// <para>
/// Built in code rather than XAML because every one of them is a few controls
/// on a stack, and they share the error-line / deferral plumbing that would
/// otherwise be copy-pasted four times.
/// </para>
/// </summary>
public static class AuthDialogs
{
    // ===================== gate =====================

    /// <summary>
    /// Enforces the policy for <paramref name="action"/>. True = the caller may
    /// proceed.
    /// <para>
    /// A policy pointing at a level with no usable method is treated as unset
    /// rather than as a hard stop: otherwise clearing the password while "exit"
    /// demands administrator would leave the console with no way out at all.
    /// The policy picker refuses to create that state in the first place.
    /// </para>
    /// </summary>
    public static async Task<bool> RequireAsync(XamlRoot? root, string action)
    {
        var level = AccessControl.LevelFor(action);
        if (level == AuthLevel.None) return true;
        if (AccessControl.SessionValid(level)) return true;

        if (!AccessControl.IsConfigured(level))
        {
            App.DevLog($"policy for '{action}' needs {level} but no method is configured; allowing");
            return true;
        }

        if (AccessControl.LockRemainingSeconds > 0)
        {
            // The full-screen disabled screen, not a dialog: a lockout the user
            // can click away is not a lockout.
            LockScreenHost.Show();
            return false;
        }

        var outcome = await VerifyAsync(root, level);
        switch (outcome)
        {
            case AuthOutcome.Ok:
                AccessControl.ResetFailures();
                AccessControl.OpenSession(level);
                return true;
            case AuthOutcome.Failed:
                // already counted inside VerifyAsync
                return false;
            default:
                return false;
        }
    }

    // ===================== verify =====================

    /// <summary>Asks for whatever the level needs, in its own always-on-top
    /// window. The window keeps the error line inside itself, so a wrong
    /// password is a correction rather than a fresh prompt.</summary>
    public static Task<AuthOutcome> VerifyAsync(XamlRoot? root, AuthLevel level) =>
        // The root is no longer needed: verification lives in a separate
        // window, which is also why it can be raised from the disabled screen.
        AuthWindow.ShowAsync(level);

    /// <summary>
    /// Windows Hello. Unpackaged builds may not be allowed to raise the consent
    /// prompt at all — that is reported as "not available" rather than as a
    /// failed attempt, which is why the method picker greys it out.
    /// </summary>
    public static async Task<bool> HelloAvailableAsync()
    {
        try
        {
            return await UserConsentVerifier.CheckAvailabilityAsync()
                   == UserConsentVerifierAvailability.Available;
        }
        catch
        {
            return false;
        }
    }

    public static async Task<bool> HelloAsync()
    {
        try
        {
            if (!await HelloAvailableAsync()) return false;
            var result = await UserConsentVerifier.RequestVerificationAsync(AuthStrings.T("AuthVerifyTitle"));
            return result == UserConsentVerificationResult.Verified;
        }
        catch (Exception ex)
        {
            App.DevLog("windows hello failed: " + ex.Message);
            return false;
        }
    }

    // ===================== password =====================

    /// <summary>Set / change / remove the password. Returns true when something changed.</summary>
    public static async Task<bool> PasswordSettingsAsync(XamlRoot root)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = AuthStrings.T("PwdTitle"),
            PrimaryButtonText = Localization.T("Action_OK"),
            CloseButtonText = Localization.T("Action_Cancel"),
            SecondaryButtonText = AccessControl.HasPassword ? AuthStrings.T("PwdRemove") : null,
            DefaultButton = ContentDialogButton.Primary,
        };
        ShellTheme.ApplyTo(dialog);

        var body = new StackPanel { Spacing = 10, MinWidth = 320 };

        PasswordBox? current = null;
        if (AccessControl.HasPassword)
        {
            current = new PasswordBox
            {
                PlaceholderText = AuthStrings.T("PwdCur"),
                VerticalContentAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0),
            };
            body.Children.Add(current);
        }

        var next = new PasswordBox
        {
            PlaceholderText = AuthStrings.T("PwdNew"),
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        var confirm = new PasswordBox
        {
            PlaceholderText = AuthStrings.T("PwdConfirm"),
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        var error = new TextBlock
        {
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
            Foreground = new SolidColorBrush(Color.FromArgb(255, 0xC4, 0x2B, 0x1C)),
        };

        body.Children.Add(next);
        body.Children.Add(confirm);
        body.Children.Add(error);

        // The same escape hatch the verification window offers, in the place
        // people go while they still remember the old password — and the only
        // way back once they do not. It closes this card and hands over to the
        // window, because two surfaces each asking to be in front is how a
        // reset ends up half-typed behind the dialog that opened it.
        var openReset = false;
        var forgot = new HyperlinkButton
        {
            Content = AuthStrings.T("ForgotPassword"),
            Padding = new Thickness(0),
            FontSize = 12.5,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 2, 0, 0),
        };
        AutomationProperties.SetName(forgot, AuthStrings.T("ForgotPassword"));
        forgot.Click += (s, e) => { openReset = true; dialog.Hide(); };
        body.Children.Add(forgot);

        dialog.Content = body;

        var changed = false;

        dialog.PrimaryButtonClick += (s, e) =>
        {
            if (next.Password != confirm.Password)
            {
                e.Cancel = true;
                error.Text = AuthStrings.T("PwdMismatch");
                error.Visibility = Visibility.Visible;
                return;
            }

            if (!AccessControl.SetPassword(current?.Password ?? "", next.Password, out var key))
            {
                e.Cancel = true;
                error.Text = AuthStrings.T(key);
                error.Visibility = Visibility.Visible;
                return;
            }

            changed = true;
        };

        // Removing the password is the one action that needs the password: it is
        // the whole difference between "I may change this" and "anyone who walks
        // up to an unlocked section may take the lock off the machine".
        dialog.SecondaryButtonClick += (s, e) =>
        {
            if (AccessControl.HasPassword
                && (current is null || !AccessControl.CheckPassword(current.Password)))
            {
                e.Cancel = true;
                error.Text = AuthStrings.T("PwdWrong");
                error.Visibility = Visibility.Visible;
                current?.Focus(FocusState.Programmatic);
                return;
            }

            AccessControl.RemovePassword();
            changed = true;
        };

        try
        {
            await dialog.ShowAsync();
        }
        catch
        {
            return false;
        }

        if (openReset) return (await AuthWindow.ShowResetAsync()) || changed;
        return changed;
    }

    // ===================== lockout policy =====================

    /// <summary>
    /// Failed attempts and lockout length. There is no "authorization lifetime"
    /// row any more: verification lasts until the page it was raised on is left,
    /// so there is nothing for the owner to tune.
    /// <para>
    /// Preset lists, not free number entry. A NumberBox in a ContentDialog lays
    /// its compact spin buttons out in a flyout that lands in the wrong place —
    /// the row rendered as a floating panel over the dialog — and its Text→Value
    /// commit races the OK click, which is how "changed 5 to 3" once saved 5.
    /// Both problems disappear when the value can only come from a list.
    /// </para>
    /// </summary>
    public static async Task<bool> LimitsAsync(XamlRoot root)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = AuthStrings.T("Limits"),
            PrimaryButtonText = Localization.T("Action_OK"),
            CloseButtonText = Localization.T("Action_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        ShellTheme.ApplyTo(dialog);

        var tries = PresetRow(AuthStrings.T("LimitsTries"), AppSettings.FailLimit,
                              new[] { 1, 3, 5, 10, 0 });
        // -1 is "permanently disabled": the screen stays up until a recovery
        // drive clears it. It is deliberately at the far end of the list, past
        // every finite duration, because that is how severe it is.
        var lockMinutes = PresetRow(AuthStrings.T("LimitsLock"), AppSettings.LockMinutes,
                                    new[] { 1, 5, 15, 30, 60, AppSettings.LockMinutesForever });

        var body = new StackPanel { Spacing = 12, MinWidth = 340 };
        body.Children.Add(tries.Row);
        body.Children.Add(lockMinutes.Row);
        dialog.Content = body;

        var saved = false;
        dialog.PrimaryButtonClick += (s, e) =>
        {
            AppSettings.SetLimits(tries.Value(), lockMinutes.Value());
            saved = true;
        };

        try
        {
            await dialog.ShowAsync();
        }
        catch
        {
            return false;
        }
        return saved;
    }

    /// <summary>One label + preset drop-down. 0 is rendered as "no limit" and
    /// keeps that meaning on the way out; -1 as "permanently disabled" — the
    /// settings store keeps both.</summary>
    private static (Grid Row, Func<int> Value) PresetRow(string label, int current, int[] presets)
    {
        var values = presets.ToList();
        // A file written by an older build (or edited by hand) may hold a value
        // outside the list. Keep it as an extra entry rather than silently
        // rewriting the owner's policy to the nearest preset.
        if (!values.Contains(current))
        {
            values.Add(current);
            // Sorted, except that "permanently disabled" keeps its place at the
            // far end: a plain sort puts -1 first, which reads as the mildest
            // option in the list when it is the most severe one.
            values.Sort((a, b) => Rank(a).CompareTo(Rank(b)));
        }

        var texts = values
            .Select(v => v == 0
                ? AuthStrings.T("Opt_Unlimited")
                : v == AppSettings.LockMinutesForever
                    ? AuthStrings.T("Opt_Forever")
                    : v.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .ToList();

        var selected = Math.Max(0, values.IndexOf(current));
        var picker = new Controls.PickerMenu
        {
            AccessibleName = label,
            // The shell's own drop-down, not a ComboBox: the built-in template
            // positions its list against the XAML root and always flips upward
            // here, which in a dialog would drop the list over the box.
            PickerWidth = 132,
        };
        picker.SetItems(texts, selected, index => selected = index);

        return (Row(label, picker), () => values[Math.Clamp(selected, 0, values.Count - 1)]);
    }

    /// <summary>Sort key for the preset list: durations in minutes, with the
    /// permanent arming pushed past every one of them.</summary>
    private static int Rank(int value) =>
        value == AppSettings.LockMinutesForever ? int.MaxValue : value;

    // ===================== quiet hours =====================

    /// <summary>
    /// The daily window in which the console stays disabled. Both ends are
    /// half-hour drop-downs: a typed clock would need parsing, validation and a
    /// time zone story for every keystroke, and the schedule only ever needs
    /// half-hour resolution.
    /// </summary>
    public static async Task<bool> QuietAsync(XamlRoot root)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = AuthStrings.T("Quiet"),
            PrimaryButtonText = Localization.T("Action_OK"),
            CloseButtonText = Localization.T("Action_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        ShellTheme.ApplyTo(dialog);

        var enable = new ToggleSwitch
        {
            IsOn = AppSettings.QuietEnabled,
            OnContent = "",
            OffContent = "",
            MinWidth = 0,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(enable, AuthStrings.T("QuietEnable"));

        var start = ClockRow(AuthStrings.T("QuietStart"), AppSettings.QuietStart);
        var end = ClockRow(AuthStrings.T("QuietEnd"), AppSettings.QuietEnd);

        var note = new TextBlock
        {
            Text = AuthStrings.T("QuietNote"),
            FontSize = 11.5,
            Opacity = 0.75,
            TextWrapping = TextWrapping.Wrap,
        };

        var body = new StackPanel { Spacing = 12, MinWidth = 400 };
        body.Children.Add(Row(AuthStrings.T("QuietEnable"), enable));
        body.Children.Add(start.Row);
        body.Children.Add(end.Row);
        body.Children.Add(note);
        dialog.Content = body;

        void SyncEnabled()
        {
            start.Picker.IsEnabled = enable.IsOn;
            end.Picker.IsEnabled = enable.IsOn;
            note.Opacity = enable.IsOn ? 0.75 : 0.45;
        }
        enable.Toggled += (s, e) => SyncEnabled();
        SyncEnabled();

        var saved = false;
        dialog.PrimaryButtonClick += (s, e) =>
        {
            var from = start.Value();
            var to = end.Value();
            if (from == to)
            {
                // start == end would read as a window of zero length, and the
                // engine treats it as "off" — silently discarding the schedule
                // the user just typed. Push the end half an hour instead so the
                // switch always means something.
                to = ShiftHalfHour(from);
            }
            AppSettings.SetQuietHours(enable.IsOn, from, to);
            saved = true;
        };

        try
        {
            await dialog.ShowAsync();
        }
        catch
        {
            return false;
        }
        return saved;
    }

    private static (Grid Row, Controls.PickerMenu Picker, Func<string> Value) ClockRow(string label, string current)
    {
        var options = new List<string>();
        for (int half = 0; half < 48; half++)
        {
            options.Add($"{half / 2:00}:{(half % 2 == 0 ? "00" : "30")}");
        }

        var normalised = NormalizeClock(current, options);
        var selected = Math.Max(0, options.IndexOf(normalised));
        var picker = new Controls.PickerMenu
        {
            AccessibleName = label,
            PickerWidth = 112,
        };
        picker.SetItems(options, selected, index => selected = index);

        return (Row(label, picker), picker, () =>
            options[Math.Clamp(selected, 0, options.Count - 1)]);
    }

    /// <summary>Label on the left, control on the right — the shape every row in
    /// these dialogs uses.</summary>
    private static Grid Row(string label, FrameworkElement control)
    {
        var row = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
            ColumnSpacing = 12,
        };
        row.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        });
        Grid.SetColumn(control, 1);
        row.Children.Add(control);
        return row;
    }

    /// <summary>Snaps a stored "HH:mm" onto the half-hour grid the picker offers.</summary>
    private static string NormalizeClock(string value, List<string> options)
    {
        if (TimeSpan.TryParse(value, out var parsed))
        {
            var minutes = ((parsed.Hours * 60) + parsed.Minutes) / 30 * 30;
            var snapped = $"{minutes / 60:00}:{minutes % 60:00}";
            if (options.Contains(snapped)) return snapped;
        }
        return options[0];
    }

    private static string ShiftHalfHour(string clock)
    {
        if (!TimeSpan.TryParse(clock, out var time)) return "00:30";
        var total = (int)time.TotalMinutes + 30;
        total = ((total % (24 * 60)) + (24 * 60)) % (24 * 60);
        return $"{total / 60:00}:{total % 60:00}";
    }

    // ===================== method picker =====================

    /// <summary>
    /// Chooses which methods satisfy <paramref name="level"/>. A password has to
    /// exist before the password box can be ticked, and a key has to be bound
    /// before the USB box can — checked on OK rather than by disabling the box,
    /// so the reason is stated instead of the option just being dead.
    /// <para>
    /// Any combination is allowed: with one level left in the product, the
    /// "tick the ways you accept" model is the whole point — password alone,
    /// key alone, or both for someone who wants a second factor.
    /// </para>
    /// </summary>
    public static async Task<bool> MethodsAsync(XamlRoot root, AuthLevel level)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = AuthStrings.T("AuthAddTitle"),
            PrimaryButtonText = Localization.T("Action_OK"),
            CloseButtonText = Localization.T("Action_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        ShellTheme.ApplyTo(dialog);

        var body = new StackPanel { Spacing = 10, MinWidth = 340 };

        var pwd = new CheckBox
        {
            Content = AuthStrings.T("M_Pwd"),
            IsChecked = AccessControl.MethodsFor(level).Contains(AuthMethod.Password),
            Padding = new Thickness(8, 0, 0, 1),
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        var usb = new CheckBox
        {
            Content = AuthStrings.T("M_Usb"),
            IsChecked = AccessControl.MethodsFor(level).Contains(AuthMethod.UsbKey),
            Padding = new Thickness(8, 0, 0, 1),
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        var hello = new CheckBox
        {
            Content = AuthStrings.T("M_Hello"),
            IsChecked = AccessControl.MethodsFor(level).Contains(AuthMethod.WindowsHello),
            Padding = new Thickness(8, 0, 0, 1),
            VerticalContentAlignment = VerticalAlignment.Center,
        };

        var usbLine = new TextBlock
        {
            Text = AccessControl.HasUsbKey
                ? AuthStrings.T("AuthUsbBound") + ": " + AccessControl.UsbLabel
                : AuthStrings.T(AccessControl.RemovableDrives().Count > 0 ? "AuthUsbNone" : "AuthNoUsb"),
            FontSize = 11.5,
            Opacity = 0.8,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(28, -4, 0, 0),
        };

        var bindButton = new Button
        {
            Content = AuthStrings.T("AuthUsbBind"),
            Margin = new Thickness(28, 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        // The drive chooser expands inside the dialog instead of popping up.
        // A second ContentDialog on the same XamlRoot throws, and a Flyout —
        // whichever way it is anchored — ends up floating over the method
        // checkboxes or the dialog's own buttons, because the button sits near
        // the bottom of a short dialog. Inline growth has neither problem.
        var pickPanel = new StackPanel { Spacing = 2 };
        var pickHost = new ScrollViewer
        {
            Content = pickPanel,
            MaxHeight = 210,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(28, 2, 0, 0),
            Visibility = Visibility.Collapsed,
        };

        bindButton.Click += (s, e) =>
        {
            if (pickHost.Visibility == Visibility.Visible)
            {
                pickHost.Visibility = Visibility.Collapsed;
                return;
            }

            var drives = AccessControl.RemovableDrives();
            if (drives.Count == 0)
            {
                usbLine.Text = AuthStrings.T("AuthNoUsb");
                return;
            }

            // Asked every time, even with a single stick attached: binding writes
            // a file onto whatever drive it is pointed at, and "the one that
            // happens to be plugged in" is not the same thing as the drive the
            // user meant.
            pickPanel.Children.Clear();
            pickPanel.Children.Add(new TextBlock
            {
                Text = AuthStrings.T("AuthUsbWrite"),
                FontSize = 11.5,
                Opacity = 0.75,
                TextWrapping = TextWrapping.Wrap,
                HorizontalAlignment = HorizontalAlignment.Left,
                MaxWidth = 300,
                Margin = new Thickness(0, 0, 0, 6),
            });

            foreach (var drive in drives)
            {
                var row = new Button
                {
                    Content = new TextBlock { Text = drive.Display, FontSize = 13 },
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Padding = new Thickness(10, 6, 10, 6),
                };
                row.Click += (rs, re) =>
                {
                    pickHost.Visibility = Visibility.Collapsed;
                    if (AccessControl.BindUsb(drive.Root, out var label))
                    {
                        usbLine.Text = AuthStrings.T("AuthUsbBound") + ": " + label;
                        usb.IsChecked = true;
                    }
                    else
                    {
                        usbLine.Text = AuthStrings.T("AuthUsbFail");
                    }
                };
                pickPanel.Children.Add(row);
            }

            pickHost.Visibility = Visibility.Visible;
        };

        var error = new TextBlock
        {
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
            Foreground = new SolidColorBrush(Color.FromArgb(255, 0xC4, 0x2B, 0x1C)),
        };

        body.Children.Add(pwd);
        body.Children.Add(usb);
        body.Children.Add(usbLine);
        body.Children.Add(bindButton);
        body.Children.Add(pickHost);
        body.Children.Add(hello);
        body.Children.Add(error);

        var helloNote = new TextBlock
        {
            Text = AuthStrings.T("AuthHelloUnavailable"),
            FontSize = 11.5,
            Opacity = 0.8,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(28, -4, 0, 0),
            Visibility = Visibility.Collapsed,
        };
        body.Children.Add(helloNote);

        dialog.Content = body;

        // Asked once when the dialog opens: the answer comes from the platform,
        // so it cannot change while the dialog is up.
        var helloOk = await HelloAvailableAsync();
        hello.IsEnabled = helloOk;
        if (!helloOk)
        {
            hello.IsChecked = false;
            helloNote.Visibility = Visibility.Visible;
        }

        var saved = false;
        dialog.PrimaryButtonClick += (s, e) =>
        {
            var picked = new List<AuthMethod>();
            if (pwd.IsChecked == true) picked.Add(AuthMethod.Password);
            if (usb.IsChecked == true) picked.Add(AuthMethod.UsbKey);
            if (hello.IsChecked == true) picked.Add(AuthMethod.WindowsHello);

            if (picked.Count == 0)
            {
                e.Cancel = true;
                error.Text = AuthStrings.T("AuthNeedOne");
                error.Visibility = Visibility.Visible;
                return;
            }

            if (picked.Contains(AuthMethod.Password) && !AccessControl.HasPassword)
            {
                e.Cancel = true;
                error.Text = AuthStrings.T("PwdNeedSet");
                error.Visibility = Visibility.Visible;
                return;
            }

            if (picked.Contains(AuthMethod.UsbKey) && !AccessControl.HasUsbKey)
            {
                e.Cancel = true;
                error.Text = AuthStrings.T("AuthNoUsb");
                error.Visibility = Visibility.Visible;
                return;
            }

            AccessControl.SetMethods(level, picked);
            saved = true;
        };

        try
        {
            await dialog.ShowAsync();
        }
        catch
        {
            return false;
        }
        return saved;
    }

    // ===================== recovery drive =====================

    /// <summary>
    /// Makes a recovery drive: writes one hidden, encrypted, randomly named file
    /// to the chosen removable volume. Nothing on the stick is labelled.
    /// <para>
    /// This is not the USB unlock key. The key proves who you are and is bound to
    /// one machine; the recovery drive is a last resort that lifts a lockout on
    /// any machine running this console, whether or not that machine already has
    /// a key or a recovery drive of its own.
    /// </para>
    /// </summary>
    public static async Task<bool> RecoveryAsync(XamlRoot root)
    {
        var drives = AccessControl.RemovableDrives();

        var dialog = new ContentDialog
        {
            XamlRoot = root,
            // No ellipsis in a dialog title: that mark belongs to the row that
            // opens the dialog, not to the thing itself.
            Title = AuthStrings.T("RecoveryMakeTitle"),
            PrimaryButtonText = AuthStrings.T("RecoveryWrite"),
            CloseButtonText = Localization.T("Action_Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        ShellTheme.ApplyTo(dialog);

        var body = new StackPanel { Spacing = 12, MinWidth = 392 };
        body.Children.Add(new TextBlock
        {
            Text = AuthStrings.T("RecoveryDesc"),
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 19,
            Opacity = 0.78,
        });

        // Said where the key is made, not where it fails: the drive is bound to
        // this PC, so carrying it to another machine is not a spare key.
        body.Children.Add(new TextBlock
        {
            Text = AuthStrings.T("RecoveryBoundNotice"),
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 17,
            Opacity = 0.62,
        });

        string? chosenRoot = null;

        if (drives.Count == 0)
        {
            body.Children.Add(new TextBlock
            {
                Text = AuthStrings.T("RecoveryNoDrive"),
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 0xC4, 0x2B, 0x1C)),
            });
            dialog.IsPrimaryButtonEnabled = false;
        }
        else
        {
            body.Children.Add(new TextBlock
            {
                Text = AuthStrings.T("RecoveryPick"),
                FontSize = 12,
                Opacity = 0.62,
            });

            // A plain RadioButtons list showed one long string per drive and
            // nothing else: no letter, no room left, no sign that a stick already
            // carries a key that is about to be replaced. Rows instead — a dot,
            // the name, and the numbers that decide which stick to pick.
            var rows = new List<(Button Row, Border Dot, string Root, bool HasKey)>();
            var listPanel = new StackPanel { Spacing = 6 };

            // A stick that already carries a key is not just "about to be
            // overwritten": what is on it is the last way back into a machine
            // that has been locked out, so it has to be removable from here as
            // well. Three states share one panel — warning, "really remove?",
            // and the outcome — because a second ContentDialog on the same
            // XamlRoot throws, and a nested prompt is exactly what that would
            // need. The dialog stays open either way: taking a key off is not a
            // reason to lose the list.
            var warn = new TextBlock { FontSize = 11.5, TextWrapping = TextWrapping.Wrap };
            var amber = new SolidColorBrush(Color.FromArgb(255, 0xE0, 0x9B, 0x2D));
            var green = new SolidColorBrush(Color.FromArgb(255, 0x3F, 0xB9, 0x50));
            var red = new SolidColorBrush(Color.FromArgb(255, 0xC4, 0x2B, 0x1C));

            static Button SmallButton(string text) => new()
            {
                Content = text,
                FontSize = 12,
                MinHeight = 0,
                Padding = new Thickness(10, 4, 10, 4),
                CornerRadius = new CornerRadius(4),
            };

            var removeKey = SmallButton(AuthStrings.T("RecoveryRemove"));
            var reallyRemove = SmallButton(AuthStrings.T("RecoveryRemoveDo"));
            var keepKey = SmallButton(AuthStrings.T("RecoveryRemoveKeep"));

            // The only control in this dialog that deletes something that may be
            // the owner's last way back into a locked machine. Plain grey next
            // to a plain grey "keep it" made the two a coin toss.
            reallyRemove.Foreground = new SolidColorBrush(Color.FromArgb(255, 0xE0, 0x6C, 0x5A));

            var warnButtons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                Margin = new Thickness(0, 5, 0, 0),
            };

            var warnPanel = new StackPanel { Spacing = 0, Visibility = Visibility.Collapsed };
            warnPanel.Children.Add(warn);
            warnPanel.Children.Add(warnButtons);

            var chosenIndex = -1;

            // 0 nothing to say · 1 key present · 2 confirm · 3 removed · 4 failed
            void ShowKeyState(int state)
            {
                warnPanel.Visibility = state == 0 ? Visibility.Collapsed : Visibility.Visible;
                warnButtons.Children.Clear();
                switch (state)
                {
                    case 1:
                        warn.Text = AuthStrings.T("RecoveryOverwrite");
                        warn.Foreground = amber;
                        warnButtons.Children.Add(removeKey);
                        break;
                    case 2:
                        warn.Text = AuthStrings.T("RecoveryRemoveConfirm");
                        warn.Foreground = amber;
                        warnButtons.Children.Add(reallyRemove);
                        warnButtons.Children.Add(keepKey);
                        break;
                    case 3:
                        warn.Text = AuthStrings.T("RecoveryRemoved");
                        warn.Foreground = green;
                        break;
                    case 4:
                        warn.Text = AuthStrings.T("RecoveryRemoveFail");
                        warn.Foreground = red;
                        warnButtons.Children.Add(removeKey);
                        break;
                }
            }

            removeKey.Click += (s, e) => ShowKeyState(2);
            keepKey.Click += (s, e) =>
                ShowKeyState(chosenIndex >= 0 && rows[chosenIndex].HasKey ? 1 : 0);
            reallyRemove.Click += (s, e) =>
            {
                if (chosenIndex < 0 || chosenIndex >= rows.Count) return;
                var (row, dot, root, _) = rows[chosenIndex];
                if (AccessControl.RemoveRecoveryDrive(root) > 0)
                {
                    // The row must stop offering the action it just performed,
                    // or the next click would "remove" a key that is gone.
                    rows[chosenIndex] = (row, dot, root, false);
                    ShowKeyState(3);
                }
                else
                {
                    ShowKeyState(4);
                }
            };

            var accent = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
            var quietBorder = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
            var quietDot = new SolidColorBrush(Color.FromArgb(0x59, 0xFF, 0xFF, 0xFF));

            void Select(int index)
            {
                for (var i = 0; i < rows.Count; i++)
                {
                    var on = i == index;
                    var (row, dot, _, _) = rows[i];
                    row.BorderBrush = on ? accent : quietBorder;
                    row.Background = on
                        ? new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF))
                        : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                    dot.Background = on ? accent : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                    dot.BorderBrush = on ? accent : quietDot;
                }
                if (index >= 0 && index < rows.Count)
                {
                    chosenRoot = rows[index].Root;
                    chosenIndex = index;
                    ShowKeyState(rows[index].HasKey ? 1 : 0);
                }
            }

            for (var i = 0; i < drives.Count; i++)
            {
                var drive = drives[i];
                var index = i;
                var hasKey = AccessControl.HasRecoveryMarker(drive.Root);

                var dot = new Border
                {
                    Width = 13,
                    Height = 13,
                    CornerRadius = new CornerRadius(6.5),
                    BorderThickness = new Thickness(1.5),
                    VerticalAlignment = VerticalAlignment.Center,
                };

                var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
                text.Children.Add(new TextBlock
                {
                    Text = drive.DisplayName,
                    FontSize = 13.5,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
                text.Children.Add(new TextBlock
                {
                    Text = drive.CapacityLine,
                    FontSize = 11.5,
                    Opacity = 0.6,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });

                var content = new Grid { ColumnSpacing = 10 };
                content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(dot, 0);
                Grid.SetColumn(text, 1);
                content.Children.Add(dot);
                content.Children.Add(text);

                var row = new Button
                {
                    Content = content,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Padding = new Thickness(12, 9, 12, 9),
                    MinHeight = 0,
                    CornerRadius = new CornerRadius(6),
                    BorderThickness = new Thickness(1),
                    BorderBrush = quietBorder,
                    Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                };
                AutomationProperties.SetName(row, drive.DisplayName);
                row.Click += (s, e) => Select(index);

                rows.Add((row, dot, drive.Root, hasKey));
                listPanel.Children.Add(row);
            }

            body.Children.Add(new ScrollViewer
            {
                Content = listPanel,
                MaxHeight = 240,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            });
            body.Children.Add(warnPanel);

            Select(0);
        }

        dialog.Content = body;

        var created = false;
        string createdLabel = "";
        var failed = false;

        dialog.PrimaryButtonClick += (s, e) =>
        {
            if (chosenRoot is null) return;
            if (AccessControl.CreateRecoveryDrive(chosenRoot, out var label))
            {
                created = true;
                createdLabel = label;
                AppSettings.MarkRecoveryMade();
            }
            else
            {
                failed = true;
                e.Cancel = true;
            }
        };

        try
        {
            await dialog.ShowAsync();
        }
        catch
        {
            return false;
        }

        if (failed)
        {
            await InfoAsync(root, AuthStrings.T("Recovery"), AuthStrings.T("RecoveryFailed"));
        }
        else if (created)
        {
            await InfoAsync(root, AuthStrings.T("Recovery"),
                            string.Format(AuthStrings.T("RecoveryCreated"), createdLabel));
        }

        return created;
    }

    private static async Task InfoAsync(XamlRoot root, string title, string text)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = title,
            Content = new TextBlock
            {
                Text = text,
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap,
            },
            CloseButtonText = Localization.T("Action_OK"),
            DefaultButton = ContentDialogButton.Close,
        };
        ShellTheme.ApplyTo(dialog);
        try { await dialog.ShowAsync(); } catch { }
    }
}
