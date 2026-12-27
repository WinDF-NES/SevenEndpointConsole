using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.WinUI.Controls;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using SevenEndpoint.Console.Services;
using SevenEndpoint.Console.ViewModels;

namespace SevenEndpoint.Console.Views;

public sealed partial class SettingsPage : Page
{
    private readonly ConsoleViewModel _vm;

    public SettingsPage()
    {
        InitializeComponent();
        _vm = MainWindow.Shell!.Vm;

        _vm.SettingRows.CollectionChanged += OnSettingRowsChanged;
        Loaded += (s, e) =>
        {
            BuildGeneral();
            BuildDisplay();
            BuildSettings();
            BuildManage();
            // The section can be locked from outside this page (window hidden,
            // minimised). Without a timer nothing else would rebuild the cards,
            // so the page returns from the tray still showing an unlocked
            // section that the service has already closed. Listen for that.
            AccessControl.ManagementLockChanged += OnManageLockChanged;
            AppSettings.FlagChanged += OnStoredFlagChanged;
            // The fleet console can flip anti-kill remotely; mirror it into the
            // local toggle live instead of waiting for a page rebuild.
            AppSettings.AntiKillChanged += OnAntiKillChanged;
        };

        // Leaving the section locks it, so coming back asks again instead of
        // showing the policy to whoever sits down next.
        Unloaded += (s, e) =>
        {
            AccessControl.ManagementLockChanged -= OnManageLockChanged;
            AppSettings.FlagChanged -= OnStoredFlagChanged;
            AppSettings.AntiKillChanged -= OnAntiKillChanged;
            _vm.SettingRows.CollectionChanged -= OnSettingRowsChanged;
            AccessControl.LockManagement();
            // The uptime ticker must not outlive the page (nor the window it
            // dispatches on): the shell re-creates this page on every language
            // or theme change, and a leaked timer would keep writing into a
            // detached tree.
            _engineTick?.Stop();
            _engineTick = null;
            _cloud.Dispose();
        };

        // The way back to the mask without walking off the page. LockManagement
        // raises ManagementLockChanged, which rebuilds the cards; calling
        // BuildManage as well would paint the masked state twice.
        ManageLockNow.Click += (s, e) => AccessControl.LockManagement();
    }

    private bool _manageRenderedUnlocked;

    /// <summary>Re-masks (or un-masks) the section when the lock state changes
    /// while the page is on screen. Compares against what the cards currently
    /// show, so an ordinary in-page edit — which calls TouchManagement and then
    /// rebuilds itself — does not rebuild twice.</summary>
    private void OnManageLockChanged()
    {
        var unlocked = AccessControl.ManagementUnlocked;
        if (unlocked == _manageRenderedUnlocked) return;
        if (DispatcherQueue is null) return;
        DispatcherQueue.TryEnqueue(() =>
        UiSafe.Run("SettingsPage.xaml.cs:74", () => {
            if (AccessControl.ManagementUnlocked != _manageRenderedUnlocked) BuildManage();
        }));
    }

    private static string T(string key) => Localization.T(key);

    // ===================== display: language / theme / accent =====================

    private void BuildDisplay()
    {
        DisplayPanel.Children.Clear();

        // ---- language ----
        // Plain language names: every registered language now has a full table,
        // so status marks in the list are noise rather than information.
        var langNames = Localization.Languages.Select(l => l.Name).ToList();
        var langIndex = 0;
        for (int i = 0; i < Localization.Languages.Count; i++)
        {
            if (Localization.Languages[i].Id == Localization.Current)
            {
                langIndex = i;
            }
        }
        var lang = new Controls.PickerMenu { AccessibleName = T("Set_Language") };
        // Stable id: the button's automation name is the row label, which is
        // translated — a UI test (or a screen-reader macro) cannot key off it.
        lang.AutomationId = "SetLanguagePicker";
        lang.SetItems(langNames, langIndex, OnLanguagePicked);

        // Say so when the chosen language has no table yet. Without this the
        // console silently keeps showing English and the picker looks broken
        // rather than "not translated yet".
        var langDesc = T("Set_LanguageDesc");
        if (!Localization.HasTable(Localization.Current))
        {
            langDesc += "  " + T("Set_LanguageFallback");
        }

        // ---- theme ----
        var theme = new Controls.PickerMenu { AccessibleName = T("Set_Appearance") };
        theme.SetItems(new[] { T("Set_ThemeFollow"), T("Set_ThemeLight"), T("Set_ThemeDark") },
                       (int)AppSettings.Theme, OnThemePicked);

        // ---- window material (Mica / Mica Alt / acrylic / none) ----
        var backdrop = new Controls.PickerMenu { AccessibleName = T("Set_Backdrop") };
        backdrop.SetItems(BackdropOptionKeys.Select(T).ToList(),
                          (int)AppSettings.Backdrop, OnBackdropPicked);

        // ---- echo cave visibility (off by default) ----
        var cave = new ToggleSwitch
        {
            // Locked off by policy: greyed out and forced off on every build.
            IsEnabled = false,
            IsOn = false,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            OnContent = "",
            OffContent = "",
            MinWidth = 0,
        };
        AppSettings.SetCaveVisible(false);

        // ---- country / region ----
        // Reachable outside the first-run flow so the choice is not a one-way
        // door. Changing it here goes through the same gate as first run: a
        // region switch clears the stored acknowledgement, and a restricted one
        // has to be accepted again.
        SettingsCard? regionCard = null;
        var region = BuildRegionPicker(() =>
        {
            // The row says what the chosen place costs, right where the choice
            // was made — not just in a dialog that appears once and leaves.
            if (regionCard is not null) regionCard.Description = DescribeRegionState();
        });
        regionCard = NewCard(T("Set_Region"), DescribeRegionState(), region);

        // ---- accent: the Windows 48-colour grid + a custom picker ----
        DisplayPanel.Children.Add(NewCard(T("Set_Language"), langDesc, lang));
        DisplayPanel.Children.Add(regionCard);
        DisplayPanel.Children.Add(NewCard(T("Set_Appearance"), T("Set_AppearanceDesc"), theme));
        DisplayPanel.Children.Add(NewCard(T("Set_Backdrop"), T("Set_BackdropDesc"), backdrop));
        DisplayPanel.Children.Add(NewCard(T("Set_Cave"), T("Set_CaveDesc"), cave));
        DisplayPanel.Children.Add(NewAccentExpander());
    }

    /// <summary>Labels of the material combo, in <see cref="BackdropKind"/> order.</summary>
    private static readonly string[] BackdropOptionKeys =
    {
        "Backdrop_Mica", "Backdrop_MicaAlt", "Backdrop_Acrylic", "Backdrop_None",
    };

    /// <summary>
    /// What the region row says. Unrestricted places keep the plain description;
    /// a restricted one names the capabilities it loses, so the cost of the
    /// choice is on the row instead of buried in the one-time gate dialog.
    /// </summary>
    private string DescribeRegionState()
    {
        var limited = RegionPolicy.DescribeDisabled(AppSettings.Region);
        return string.IsNullOrEmpty(limited) ? T("Set_RegionDesc") : limited;
    }

    /// <summary>
    /// Country / region picker. An AutoSuggestBox, not a ComboBox: ~250 entries
    /// cannot be scanned in a drop-down, and the same control is used by the
    /// first-run flow, so the two places stay consistent.
    /// </summary>
    private FrameworkElement BuildRegionPicker(Action? onPicked)
    {
        var rows = Regions.All
            .Select(r => new RegionEntry(r, Regions.DisplayName(r.Id)))
            .ToList();

        var box = new AutoSuggestBox
        {
            MinWidth = 240,
            MaxWidth = 300,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            ItemsSource = rows,
            TextMemberPath = "Name",
            PlaceholderText = T("Oobe_RegionSearch"),
        };
        AutomationProperties.SetName(box, T("Set_Region"));

        if (!string.IsNullOrEmpty(AppSettings.Region))
        {
            box.Text = Regions.DisplayName(AppSettings.Region);
        }

        box.TextChanged += (s, args) =>
        {
            if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
            var q = box.Text ?? "";
            box.ItemsSource = string.IsNullOrWhiteSpace(q)
                ? rows
                : rows.Where(r => r.Matches(q)).ToList();
        };

        box.SuggestionChosen += async (s, args) =>
        {
            if (args.SelectedItem is not RegionEntry entry) return;

            // SetRegion drops any stored acknowledgement when the place
            // changes, so a restricted pick re-asks instead of coasting on an
            // acceptance given somewhere else.
            AppSettings.SetRegion(entry.Region.Id);
            box.Text = entry.Name;

            if (RegionPolicy.CurrentBlocksUse && !AppSettings.RiskAccepted)
            {
                var allowed = await RegionGate.ShowAsync(XamlRoot, entry.Region.Id);
                if (!allowed)
                {
                    Environment.Exit(0);
                    return;
                }
                AppSettings.SetRiskAccepted(true);
            }

            onPicked?.Invoke();
            _ = MainWindow.Shell?.ShowRestartNoticeAsync();
        };

        return box;
    }

    private sealed class RegionEntry
    {
        public RegionEntry(RegionOption region, string name)
        {
            Region = region;
            Name = name;
        }

        public RegionOption Region { get; }
        public string Name { get; }

        /// <summary>
        /// What the suggestion list draws. AutoSuggestBox uses
        /// <c>TextMemberPath</c> only for the text it writes back after a pick —
        /// the rows themselves render <c>ToString()</c>, which without this is
        /// the type name ("…OobeFlow+RegionRow") on every line.
        /// </summary>
        public override string ToString() => Name;

        public bool Matches(string query) =>
            Region.Id.Contains(query, StringComparison.OrdinalIgnoreCase)
            || Name.Contains(query, StringComparison.OrdinalIgnoreCase)
            || Region.EnglishName.Contains(query, StringComparison.OrdinalIgnoreCase)
            || Region.ChineseName.Contains(query, StringComparison.OrdinalIgnoreCase)
            // Any translated name matches: typing "ドイツ" in the English UI
            // (or "Germany" in the Japanese one) lands on the same region.
            || RegionNames.MatchesAny(Region.Id, query);
    }

    /// <summary>
    /// The real native SettingsExpander. The full-width picker goes into
    /// ItemsHeader — the template hosts it in a plain ContentPresenter inside
    /// the expanded area. (Items themselves must be SettingsCards: the toolkit
    /// style selector force-applies a SettingsCard style to every item, which
    /// throws a stowed exception for a raw panel.)
    /// </summary>
    private SettingsExpander NewAccentExpander()
    {
        // The rainbow switch is needed by the picker's callback (picking a
        // swatch is a decision against the wheel), so it is declared before the
        // picker and wired after both exist.
        ToggleSwitch? rainbowSwitch = null;

        // Picking a swatch has to end the wheel *before* the colour is written.
        // This used to run afterwards: the switch flip then repainted the
        // accent from AppSettings.Accent — still the old colour at that point —
        // and the swatch the user had just clicked looked like it did nothing.
        void ExitRainbow()
        {
            App.DevLog($"pick wants the wheel off (flag={AppSettings.AccentRainbow} switch={rainbowSwitch?.IsOn})");
            if (!AppSettings.AccentRainbow) return;

            AppSettings.SetAccentRainbow(false);
            if (rainbowSwitch is null) return;
            _suppressRainbow = true;
            try
            {
                rainbowSwitch.IsOn = false;
            }
            finally
            {
                _suppressRainbow = false;
            }
            App.DevLog($"wheel off (flag={AppSettings.AccentRainbow} switch={rainbowSwitch.IsOn})");
        }

        var picker = Controls.AccentPicker.Build(XamlRoot, applied: null, beforeApply: ExitRainbow);

        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(picker);

        // Gated on the rainbow switch on the hidden page — its own switch, not
        // the "show developer options" one, so hiding the other developer rows
        // cannot silently take the colours (and their off switch) away.
        if (AppSettings.RainbowDev)
        {
            // The two rows are built before either is added: the switch has to
            // be able to reach the slider, and the slider row comes second.
            Slider? rainbowSpeed = null;
            var switchRow = NewRainbowSwitch(
                t => rainbowSwitch = t,
                on =>
                {
                    App.DevLog($"speed slider enabled={on}");
                    if (rainbowSpeed is not null) rainbowSpeed.IsEnabled = on;
                });
            var speedRow = NewRainbowSpeed(s => rainbowSpeed = s);

            content.Children.Add(NewHairline());
            content.Children.Add(switchRow);
            content.Children.Add(speedRow);
        }

        // That ContentPresenter has no background and no padding of its own, so
        // an expanded row used to spill its swatches straight onto the page
        // background while every other block sat on a card. The picker is given
        // the card it is missing, with the same brushes as the rows above it.
        var body = new Border
        {
            Background = ThemeBrush("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = ThemeBrush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(16, 10, 16, 14),
            Margin = new Thickness(0, 0, 0, 2),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Child = content,
        };
        // AccentPalette.Apply recolours the shared brushes in place, so every
        // {ThemeResource} consumer repaints by itself — no page rebuild (and no
        // full-window flash) is needed.
        // Shared with the OOBE flow; repaints its own selection in place.

        var expander = new SettingsExpander
        {
            Header = T("Set_Accent"),
            Description = T("Set_AccentDesc"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(expander, "AccentExpander");
        expander.ItemsHeader = body;
        return expander;
    }

    /// <summary>Guard so the switch being flipped by code (a swatch pick ends
    /// the effect) does not run the toggle handler a second time.</summary>
    private bool _suppressRainbow;

    private Border NewHairline() => new()
    {
        Height = 1,
        Background = ThemeBrush("CardStrokeColorDefaultBrush"),
        Margin = new Thickness(0, 2, 0, 0),
        HorizontalAlignment = HorizontalAlignment.Stretch,
    };

    /// <summary>One label-and-control row inside the accent card, laid out like
    /// the SettingsCard rows above it: text on the left, control on the right.</summary>
    private Grid NewInlineRow(string title, string description, FrameworkElement control)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 14,
            Foreground = ThemeBrush("Text"),
            TextWrapping = TextWrapping.Wrap,
        });
        text.Children.Add(new TextBlock
        {
            Text = description,
            FontSize = 12,
            Foreground = ThemeBrush("Muted"),
            TextWrapping = TextWrapping.Wrap,
        });

        control.VerticalAlignment = VerticalAlignment.Center;
        control.Margin = new Thickness(12, 0, 0, 0);
        Grid.SetColumn(text, 0);
        Grid.SetColumn(control, 1);
        grid.Children.Add(text);
        grid.Children.Add(control);
        return grid;
    }

    private FrameworkElement NewRainbowSwitch(Action<ToggleSwitch> capture, Action<bool> onStateChanged)
    {
        var toggle = new ToggleSwitch
        {
            IsOn = AppSettings.AccentRainbow,
            OnContent = "",
            OffContent = "",
            MinWidth = 0,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(toggle, T("Set_AccentRainbow"));
        AutomationProperties.SetAutomationId(toggle, "RainbowSwitch");

        toggle.Toggled += (s, e) =>
        {
            App.DevLog($"rainbow toggle on={toggle.IsOn} suppressed={_suppressRainbow}");
            CrossfadeKnob(toggle, toggle.IsOn);
            // The speed slider follows the switch even when this flip is the
            // picker's doing, so it is wired above the suppress guard.
            onStateChanged(toggle.IsOn);
            if (_suppressRainbow) return;

            AppSettings.SetAccentRainbow(toggle.IsOn);
            if (toggle.IsOn)
            {
                AccentPalette.StartRainbow(AppSettings.RainbowSpeed);
            }
            else
            {
                // Hand the user their swatch back instead of freezing on
                // whatever hue the last frame happened to be.
                AccentPalette.Apply(AppSettings.Accent, animate: true);
            }
        };

        capture(toggle);
        return NewInlineRow(T("Set_AccentRainbow"), T("Set_AccentRainbowDesc"), toggle);
    }

    /// <summary>
    /// Eases the switch knob from dark to white (and back) instead of letting it
    /// snap.
    /// <para>
    /// The stock template draws the knob as two stacked ellipses — one grey for
    /// off, one white for on — and flips their opacities on a discrete key
    /// frame, so the position glides while the colour jumps. Fading the layer
    /// that is leaving over 180 ms reveals the one that arrived underneath it,
    /// which reads as a colour transition without touching the template.
    /// </para>
    /// <para>
    /// Only the leaving layer is animated, never both: two half-transparent
    /// ellipses stacked on the accent-coloured track cancel each other out and
    /// punch a dark hole through the middle of the fade.
    /// </para>
    /// </summary>
    private static void CrossfadeKnob(ToggleSwitch toggle, bool on)
    {
        var white = TemplatePart(toggle, "SwitchKnobOn");
        var grey = TemplatePart(toggle, "SwitchKnobOff");
        if (white is null || grey is null)
        {
            App.DevLog("rainbow knob: template parts not found");
            return;
        }

        // The visual state has already applied the target opacities by the time
        // Toggled runs, so the outgoing layer starts from fully visible and is
        // pulled back to transparent over the animation.
        var leaving = on ? grey : white;

        var anim = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            From = 1,
            To = 0,
            Duration = new Duration(TimeSpan.FromMilliseconds(180)),
            EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase
            {
                EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut,
            },
        };

        var board = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(anim, leaving);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(anim, "Opacity");
        board.Children.Add(anim);
        board.Begin();

        App.DevLog($"rainbow knob fade out -> {(on ? "white" : "grey")} remains");
    }

    /// <summary>
    /// Finds a template child by name. The control's name scope belongs to the
    /// template, so <c>FindName</c> from outside cannot see these elements.
    /// </summary>
    private static FrameworkElement? TemplatePart(DependencyObject root, string name)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is FrameworkElement element && element.Name == name) return element;
            if (TemplatePart(child, name) is { } nested) return nested;
        }
        return null;
    }

    private FrameworkElement NewRainbowSpeed(Action<Slider> capture)
    {
        var slider = new Slider
        {
            Minimum = AppSettings.RainbowSpeedMin,
            Maximum = AppSettings.RainbowSpeedMax,
            StepFrequency = 1,
            Value = AppSettings.RainbowSpeed,
            Width = 180,
            // Seeded from the saved flag and then kept in sync by the switch:
            // testing this only at build time left the slider dead for the rest
            // of the session when the wheel was turned on afterwards.
            IsEnabled = AppSettings.AccentRainbow,
            VerticalAlignment = VerticalAlignment.Center,
            // Tick marks on a 1…20 scale would just be noise at this width.
            TickFrequency = 1,
            TickPlacement = TickPlacement.None,
        };
        AutomationProperties.SetName(slider, T("Set_RainbowSpeed"));
        AutomationProperties.SetAutomationId(slider, "RainbowSpeedSlider");
        AutomationProperties.SetHelpText(slider, T("Set_AccentRainbowDesc"));

        slider.ValueChanged += (s, e) =>
        {
            var speed = (int)Math.Round(e.NewValue);
            App.DevLog($"rainbow speed -> {speed} (old {e.OldValue:0})");
            AppSettings.SetRainbowSpeed(speed);
            // Restarting is how a speed change lands without a second timer:
            // the wheel keeps its current hue, only the step size changes.
            if (AppSettings.AccentRainbow) AccentPalette.StartRainbow(speed);
        };

        capture(slider);
        return NewInlineRow(T("Set_RainbowSpeed"), T("Set_RainbowSpeedDesc"), slider);
    }

    private void OnLanguagePicked(int index)
    {
        if (index < 0 || index >= Localization.Languages.Count) return;

        var id = Localization.Languages[index].Id;
        AppSettings.SetLanguage(id);
        // Fires Localization.Changed, which makes MainWindow rebuild this page —
        // and rewrites the Explorer entry, whose label is the menu's language.
        Localization.SetLanguage(id);
        _ = MainWindow.Shell?.ShowRestartNoticeAsync();
    }

    private void OnThemePicked(int index)
    {
        var mode = (ThemeMode)index;
        AppSettings.SetTheme(mode);
        // ActualThemeChanged -> ReloadChrome rebuilds the rows with new brushes.
        MainWindow.Shell?.ApplyThemeMode(mode);
    }

    private void OnBackdropPicked(int index)
    {
        var kind = (BackdropKind)index;
        AppSettings.SetBackdrop(kind);
        // Swaps SystemBackdrop live; no page rebuild needed (nothing else reads it).
        MainWindow.Shell?.ApplyBackdrop(kind);
    }

    // ===================== settings rows (rebuilt when the payload changes) =====================

    private void OnSettingRowsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => BuildSettings();

    private void BuildSettings()
    {
        SettingsPanel.Children.Clear();

        // Grouped, not one long list. The security switches are four different
        // promises — what leaves the machine, what is watched, what happens to a
        // verdict, and what is never reported — and a flat list of fourteen
        // toggles made the reader work that out from each subtitle.
        foreach (var (groupKey, labelKey) in SettingsMeta.Groups)
        {
            var rows = _vm.SettingRows.Where(r => r.Group == groupKey).ToList();
            // The cloud group has no generic rows left at all — every switch in
            // it is drawn by hand — so "no rows" must not skip its heading.
            if (rows.Count == 0 && groupKey != CloudGroup) continue;

            SettingsPanel.Children.Add(NewGroupHeader(T(labelKey)));

            // The cloud group leads with the engine the rest of its rows depend
            // on: model first (which engine), then the master switch with its
            // scan type, then what it does to a download, then the Explorer entry.
            if (groupKey == CloudGroup)
            {
                SettingsPanel.Children.Add(NewCard(T("Set_ScanModel"), T("Set_ScanModelDesc"), NewModelCombo()));
                SettingsPanel.Children.Add(NewCloudEngineCard());
                foreach (var card in NewCloudRowCards())
                {
                    SettingsPanel.Children.Add(card);
                }
            }

            foreach (var row in rows)
            {
                SettingsPanel.Children.Add(NewToggleCard(row));
            }
        }

        // A switch this build has never heard of (a newer engine's flag) has no
        // heading to belong to; it still gets drawn, just without a title.
        foreach (var row in _vm.SettingRows.Where(r => string.IsNullOrEmpty(r.Group)))
        {
            SettingsPanel.Children.Add(NewToggleCard(row));
        }

        ApplyEngineEnabledState();
        // Before the first paint, so a page opened with privacy already on never
        // flashes "自适应" for a frame.
        ApplyPrivacyModeLock();

        BuildProtectionRules();
    }

    // ===================== protection rules =====================

    /// <summary>
    /// The protection-rules section: the system-protection switches first
    /// (each one arms a real runtime service), then the permission-chain
    /// watchers — moved here from the permissions page, where they sat three
    /// screens away from every other switch that governs behaviour. All rules
    /// default to on: a security product that ships with its guards off is a
    /// checkbox, not a guard.
    /// </summary>
    private void BuildProtectionRules()
    {
        ProtectionPanel.Children.Clear();

        // ---- system protection (flag-backed, read at the arming sites) ----
        ProtectionPanel.Children.Add(NewCard(T("Rule_Ransom"), T("Rule_RansomDesc"),
            RuleToggle("rule_ransom", T("Rule_Ransom"))));
        ProtectionPanel.Children.Add(NewCard(T("Rule_Keyboard"), T("Rule_KeyboardDesc"),
            RuleToggle("rule_keyboard", T("Rule_Keyboard"))));
        ProtectionPanel.Children.Add(NewCard(T("Rule_SelfProtect"), T("Rule_SelfProtectDesc"),
            RuleToggle("rule_selfprotect", T("Rule_SelfProtect"))));
        ProtectionPanel.Children.Add(NewCard(T("Rule_LockHarden"), T("Rule_LockHardenDesc"),
            RuleToggle("rule_lockharden", T("Rule_LockHarden"))));
        ProtectionPanel.Children.Add(NewCard(T("Rule_Fortress"), T("Rule_FortressDesc"),
            RuleToggle("rule_fortress", T("Rule_Fortress"))));
        var grantPolicy = new Button
        {
            Content = T("Rule_PolicyGrantBtn"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(grantPolicy, T("Rule_PolicyGrantBtn"));
        grantPolicy.Click += async (s, e) =>
        {
            var err = await Task.Run(() => LockHardening.GrantPolicyAccess());
            var msg = err is null
                ? T("Rule_PolicyGrantOk")
                : string.Format(T("Rule_PolicyGrantFail"), err);
            try
            {
                var dlg = new ContentDialog
                {
                    Title = T("Rule_PolicyGrant"),
                    Content = msg,
                    CloseButtonText = T("Rule_OfflineOkBtn"),
                    XamlRoot = XamlRoot,
                };
                ShellTheme.ApplyTo(dlg);
                await dlg.ShowAsync();
            }
            catch
            {
                App.DevLog("policy grant result: " + msg);
            }
        };
        ProtectionPanel.Children.Add(NewCard(T("Rule_PolicyGrant"), T("Rule_PolicyGrantDesc"), grantPolicy));
        BuildOfflineCards();
        // Process anti-kill: shared with the fleet console's "Enable anti-kill"
        // policy — one persisted field, so a hard-killed client restarts straight
        // away (no crash-diagnostics recovery) wherever the switch was flipped.
        ProtectionPanel.Children.Add(NewCard(T("Rule_AntiKill"), T("Rule_AntiKillDesc"),
            NewAntiKillToggle()));

        // ---- permission-chain watchers ----
        ProtectionPanel.Children.Add(NewGroupHeader(T("Set_PermHeader")));
        foreach (var (key, labelKey) in WatcherMetas)
        {
            ProtectionPanel.Children.Add(NewCard(T(labelKey), T(labelKey + "Desc"),
                NewToggle(PermValue(key), on => AppSettings.SetPermWatcher(key, on),
                    T(labelKey))));
        }

        // ---- remote management (fleet client master switch) ----
        // Off by default: the client must never heartbeat, enforce a policy or
        // stream the screen unless the user armed it here (or just joined a team).
        ProtectionPanel.Children.Add(NewGroupHeader(T("Set_FleetHeader")));
        ProtectionPanel.Children.Add(NewCard(T("Set_Fleet"), T("Set_FleetDesc"),
            NewFleetToggle()));
    }

    // ===================== offline / Safe Mode protection =====================

    private bool _offlineBusy;

    private void BuildOfflineCards()
    {
        ProtectionPanel.Children.Add(NewGroupHeader(T("Set_OfflineHeader")));

        var statusText = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _offlineStatusText = statusText;
        var probe = new Button
        {
            Content = T("Rule_OfflineProbeElevated"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _offlineProbeButton = probe;
        probe.Click += async (_, _) =>
        {
            if (!BeginOfflineBusy()) return;
            try
            {
                await RefreshOfflineStatusAsync(elevated: true);
            }
            finally { EndOfflineBusy(); }
        };

        var statusRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };
        statusRow.Children.Add(statusText);
        statusRow.Children.Add(probe);
        ProtectionPanel.Children.Add(NewCard(T("Rule_OfflineStatus"),
            T("Rule_OfflineStatusDesc"), statusRow));

        var bitLockerBtn = new Button
        {
            Content = T("Rule_BitLockerBtn"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _bitLockerButton = bitLockerBtn;
        bitLockerBtn.Click += async (_, _) => await ShowBitLockerDialogAsync();
        ProtectionPanel.Children.Add(NewCard(T("Rule_BitLocker"),
            T("Rule_BitLockerDesc"), bitLockerBtn));

        var guardBtn = new Button
        {
            Content = T("Rule_SafeBootInstall"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _safeBootGuardButton = guardBtn;
        guardBtn.Click += async (_, _) =>
        {
            if (!BeginOfflineBusy()) return;
            try
            {
                var on = !OfflineGuard.ServiceInstalled();
                var err = await Task.Run(() => Elevation.Run("offline-safeboot", new { On = on }));
                if (err is not null)
                {
                    await ShowOfflineMessageAsync(T("Rule_OfflineResult"), err);
                }
                else
                {
                    await ShowOfflineMessageAsync(T("Rule_OfflineResult"), T("Rule_OfflineOk"));
                }
                // Elevated probe so the result shows real BitLocker state
                // instead of "requires administrator authorisation".
                await RefreshOfflineStatusAsync(elevated: true);
            }
            finally { EndOfflineBusy(); }
        };
        ProtectionPanel.Children.Add(NewCard(T("Rule_SafeBootGuard"),
            T("Rule_SafeBootGuardDesc"), guardBtn));

        _ = RefreshOfflineStatusAsync(elevated: false);
    }

    private bool BeginOfflineBusy(bool showBusyText = true)
    {
        if (_offlineBusy) return false;
        _offlineBusy = true;
        SetOfflineButtonsEnabled(false);
        if (showBusyText && _offlineStatusText is not null)
            _offlineStatusText.Text = T("Rule_OfflineBusy");
        return true;
    }

    private void EndOfflineBusy()
    {
        _offlineBusy = false;
        SetOfflineButtonsEnabled(true);
    }

    private void SetOfflineButtonsEnabled(bool enabled)
    {
        if (_offlineProbeButton is not null) _offlineProbeButton.IsEnabled = enabled;
        if (_bitLockerButton is not null) _bitLockerButton.IsEnabled = enabled;
        if (_safeBootGuardButton is not null) _safeBootGuardButton.IsEnabled = enabled;
    }

    private async Task RefreshOfflineStatusAsync(bool elevated)
    {
        try
        {
            OfflineGuard.Status status;
            if (elevated)
            {
                status = await Task.Run(() =>
                {
                    var result = Elevation.RunResult("offline-probe", new { });
                    if (!result.Ok) throw new InvalidOperationException(result.Message);
                    return System.Text.Json.JsonSerializer.Deserialize<OfflineGuard.Status>(result.Message)
                           ?? new OfflineGuard.Status();
                });
            }
            else
            {
                status = await Task.Run(() => OfflineGuard.Probe());
            }

            if (_offlineStatusText is not null)
                _offlineStatusText.Text = OfflineGuard.Summarize(status);
            if (_safeBootGuardButton is not null)
                _safeBootGuardButton.Content = T(status.GuardServiceInstalled
                    ? "Rule_SafeBootRemove" : "Rule_SafeBootInstall");
        }
        catch (Exception ex)
        {
            App.DevLog("offline probe failed: " + ex.Message);
            if (_offlineStatusText is not null)
                _offlineStatusText.Text = string.Format(T("Rule_OfflineProbeFail"), ex.Message);
        }
    }

    private async Task ShowBitLockerDialogAsync()
    {
        if (!BeginOfflineBusy(showBusyText: false)) return;
        try
        {
            var pin = new PasswordBox { MaxLength = 20, PlaceholderText = "4-20", Width = 180 };
            var pinConfirm = new PasswordBox { MaxLength = 20, PlaceholderText = "4-20", Width = 180 };
            var recovery = new TextBox
            {
                Text = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "Documents", "SevenEndpoint-BitLocker-Recovery.txt"),
                Width = 420,
            };
            var panel = new StackPanel { Spacing = 10 };
            panel.Children.Add(new TextBlock
            {
                Text = T("Rule_BitLockerWarn"),
                TextWrapping = TextWrapping.Wrap,
            });
            panel.Children.Add(new TextBlock { Text = T("Rule_BitLockerPinLabel") });
            panel.Children.Add(pin);
            panel.Children.Add(new TextBlock { Text = T("Rule_BitLockerPinConfirm") });
            panel.Children.Add(pinConfirm);
            panel.Children.Add(new TextBlock { Text = T("Rule_BitLockerPathLabel") });
            panel.Children.Add(recovery);

            var dialog = new ContentDialog
            {
                Title = T("Rule_BitLockerTitle"),
                Content = panel,
                PrimaryButtonText = T("Rule_BitLockerBtn"),
                CloseButtonText = T("Rule_OfflineCancel"),
                XamlRoot = XamlRoot,
            };
            ShellTheme.ApplyTo(dialog);
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

            var pinValue = (pin.Password ?? "").Trim();
            var confirmValue = (pinConfirm.Password ?? "").Trim();
            if (!System.Text.RegularExpressions.Regex.IsMatch(pinValue, @"^[0-9]{4,20}$"))
            {
                await ShowOfflineMessageAsync(T("Rule_OfflineResult"), T("Rule_BitLockerBadPin"));
                return;
            }
            if (!string.Equals(pinValue, confirmValue, StringComparison.Ordinal))
            {
                await ShowOfflineMessageAsync(T("Rule_OfflineResult"), T("Rule_BitLockerPinMismatch"));
                return;
            }

            var path = (recovery.Text ?? "").Trim();
            Elevation.OpResult result;
            try
            {
                result = await Task.Run(() => Elevation.RunResult("offline-bitlocker",
                    new { Pin = pinValue, RecoveryPath = path }, 600_000));
            }
            catch (Exception ex)
            {
                result = new Elevation.OpResult { Message = ex.Message };
            }

            await ShowOfflineMessageAsync(T("Rule_OfflineResult"),
                result.Ok ? (string.IsNullOrWhiteSpace(result.Message) ? T("Rule_OfflineOk") : result.Message)
                          : result.Message);
            await RefreshOfflineStatusAsync(elevated: true);
        }
        finally
        {
            EndOfflineBusy();
        }
    }

    private async Task ShowOfflineMessageAsync(string title, string message)
    {
        try
        {
            var dialog = new ContentDialog
            {
                Title = title,
                Content = message,
                CloseButtonText = T("Rule_OfflineOkBtn"),
                XamlRoot = XamlRoot,
            };
            ShellTheme.ApplyTo(dialog);
            await dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            App.DevLog("offline dialog failed: " + ex.Message);
        }
    }

    /// <summary>The fleet master switch. Turning it off stops the engine and
    /// lifts every restriction the cloud policy had applied (process sweeps,
    /// feature locks, remote desktop, input injection).</summary>
    private ToggleSwitch NewFleetToggle()
    {
        var toggle = new ToggleSwitch
        {
            IsOn = AppSettings.FleetEnabled,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, T("Set_Fleet"));
        toggle.Toggled += (_, _) => _ = OnFleetToggleChanged(toggle);
        return toggle;
    }

    /// <summary>Master-switch change. Turning it ON arms the engine. Turning it
    /// OFF while joined cannot be instant: disabling auto-leaves the team, and
    /// leaving is a verified handshake with the admin — so file the leave
    /// request, bounce the switch back on and send the user to the fleet page
    /// to enter the code. Enforcement continues until the leave is verified.</summary>
    private async System.Threading.Tasks.Task OnFleetToggleChanged(ToggleSwitch toggle)
    {
        var on = toggle.IsOn;
        if (on == AppSettings.FleetEnabled) return;
        var joined = !string.IsNullOrEmpty(AppSettings.FleetToken)
                     && !string.IsNullOrEmpty(AppSettings.FleetTeamCode);

        if (on)
        {
            AppSettings.SetFleetEnabled(true);
            App.GuardSync("fleet.policy.start",
                () => Services.FleetPolicy.Start(DispatcherQueue));
            return;
        }

        if (!joined)
        {
            // No membership to unwind — a plain disable is safe and instant.
            Services.FleetPolicy.Disable();
            AppSettings.SetFleetEnabled(false);
            return;
        }

        // Keep the switch armed while the handshake runs; a pending leave
        // that silently stripped enforcement would defeat the whole point.
        toggle.IsOn = true;
        try
        {
            var (ok, error, requestId) = await Services.FleetClient.RequestLeave();
            if (!ok)
            {
                await ShowFleetDialog(T("Set_FleetLeaveFailTitle"), error);
                return;
            }
            // The request id persists in settings, so the fleet page picks the
            // handshake up even after a restart.
            AppSettings.SetFleetLeaveRequestId(requestId);
        }
        catch (Exception ex)
        {
            await ShowFleetDialog(T("Set_FleetLeaveFailTitle"), ex.Message);
            return;
        }
        await ShowFleetDialog(T("Set_FleetLeaveTitle"), T("Set_FleetLeaveBody"));
        MainWindow.Shell?.OpenTag("fleet");
    }

    private async System.Threading.Tasks.Task ShowFleetDialog(string title, string body)
    {
        try
        {
            var dlg = new ContentDialog
            {
                Title = title,
                Content = body,
                CloseButtonText = T("Plug_Close") == "Plug_Close" ? "知道了" : T("Plug_Close"),
                XamlRoot = XamlRoot,
            };
            ShellTheme.ApplyTo(dlg);
            Services.ShellTheme.ApplyTo(dlg);
            await dlg.ShowAsync();
        }
        catch { }
    }

    /// <summary>Watcher list in the same order the permissions page used:
    /// camera, microphone, autoruns, network, system, file associations,
    /// browser, scheduled tasks.</summary>
    private static readonly (string Key, string LabelKey)[] WatcherMetas =
    {
        ("cam", "Perm_WatchCam"),
        ("mic", "Perm_WatchMic"),
        ("autorun", "Perm_WatchAutorun"),
        ("network", "Perm_WatchNetwork"),
        ("system", "Perm_WatchSystem"),
        ("assoc", "Perm_WatchAssoc"),
        ("browser", "Perm_WatchBrowser"),
        ("tasks", "Perm_WatchTasks"),
    };

    private static bool PermValue(string key) => key switch
    {
        "cam" => AppSettings.PermCam,
        "mic" => AppSettings.PermMic,
        "autorun" => AppSettings.PermAutoRun,
        "network" => AppSettings.PermNetwork,
        "system" => AppSettings.PermSystem,
        "assoc" => AppSettings.PermAssoc,
        "browser" => AppSettings.PermBrowser,
        "tasks" => AppSettings.PermTasks,
        _ => true,
    };

    private static ToggleSwitch RuleToggle(string flag, string automationName)
        => NewToggle(AppSettings.Flag(flag, true), on => AppSettings.SetFlag(flag, on),
            automationName);

    private const string CloudGroup = "cloud";

    /// <summary>A heading inside a section: one ramp step below the section
    /// title, so the page reads as one section with four parts rather than four
    /// sections that all shout. Styled from XAML so the colour is a theme brush,
    /// and marked as a heading so a screen reader can jump between groups.</summary>
    private TextBlock NewGroupHeader(string text)
    {
        var heading = new TextBlock
        {
            Text = text,
            Style = (Style)Resources["GroupHeaderStyle"],
        };
        AutomationProperties.SetHeadingLevel(heading, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level3);
        return heading;
    }

    /// <summary>The cloud engine's satellite rows. They live next to the engine
    /// rather than in the general section: every one of them is dead weight while
    /// the engine is off, and they were three screens away from the switch that
    /// governs them.</summary>
    private IEnumerable<FrameworkElement> NewCloudRowCards()
    {
        // ---- download guard ----
        // Idempotent: switching it on starts the watcher (or confirms it is
        // running); switching it off only stops new files from being picked up.
        ToggleSwitch? guardSwitch = null;
        guardSwitch = NewToggle(AppSettings.CloudGuard, on =>
        {
            if (_suppressToggle || guardSwitch is null)
            {
                return;
            }
            AppSettings.SetCloudGuard(on);
            if (on)
            {
                DownloadGuard.Start();
            }
        }, T("Set_CloudGuard"), showState: true);
        _guardSwitch = guardSwitch;

        yield return NewCard(T("Set_CloudGuard"), T("Set_CloudGuardDesc"), guardSwitch);

        // ---- what happens to a malicious verdict ----
        var decisions = new[]
        {
            T("Decision_Ask"),
            T("Decision_Keep"),
            T("Decision_Delete"),
            T("Decision_Quarantine"),
        };
        var decisionCombo = NewNativeCombo(decisions, null, (int)AppSettings.Decision,
            T("Set_MalwareDecision"),
            index =>
            {
                if (index < 0 || index > (int)AppSettings.MalwarePolicy.Quarantine)
                {
                    return;
                }
                AppSettings.SetDecision((AppSettings.MalwarePolicy)index);
            });
        _decisionCombo = decisionCombo;
        yield return NewCard(T("Set_MalwareDecision"), T("Set_MalwareDecisionDesc"), decisionCombo);

        // ---- Explorer right-click entry ----
        // Writes under HKCU only, and the label follows the UI language, so the
        // key is rewritten here and on every launch. The engine's own
        // "menu_scan" flag rides along: it is the same decision, and the engine
        // still reads it.
        ToggleSwitch? contextSwitch = null;
        contextSwitch = NewToggle(AppSettings.ContextScan, on =>
        {
            if (_suppressToggle || contextSwitch is null)
            {
                return;
            }
            AppSettings.SetContextScan(on);
            AppSettings.SetFlag("menu_scan", on);
            ExplorerMenu.Apply();
        }, T("Set_ContextScan"), showState: true);
        _contextSwitch = contextSwitch;

        yield return NewCard(T("Set_ContextScan"), T("Set_ContextScanDesc"), contextSwitch);
    }

    private Controls.PickerMenu NewModelCombo()
    {
        var labels = SettingsMeta.ModelOptions.Select(o => o.Label).ToList();
        var current = Array.FindIndex(SettingsMeta.ModelOptions, o => o.Key == _vm.ScanModel);

        var picker = new Controls.PickerMenu { AccessibleName = T("Set_ScanModel") };
        picker.SetItems(labels, current < 0 ? 0 : current, OnScanModelPicked);
        return picker;
    }

    private SettingsCard NewToggleCard(SettingRow row)
    {
        var toggle = new ToggleSwitch
        {
            IsOn = row.Value,
            IsEnabled = !row.Forced,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            OnContent = "",
            OffContent = "",
            MinWidth = 0,
        };
        toggle.Toggled += async (s, e) =>
        {
            if (_suppressToggle)
            {
                return;
            }
            await OnToggleChangedAsync(row, toggle, toggle.IsOn);
        };

        return NewCard(row.Label, row.Desc, toggle);
    }

    /// <summary>Guards the programmatic snap-back in OnToggleChangedAsync from re-entering.</summary>
    private bool _suppressToggle;

    private async Task OnToggleChangedAsync(SettingRow row, ToggleSwitch toggle, bool value)
    {
        // The policy switch in the Management section is what decides whether
        // this is a no-op; by default nothing is protected.
        if (!await GateAsync(AccessControl.ActSettings))
        {
            _suppressToggle = true;
            toggle.IsOn = !value;
            _suppressToggle = false;
            return;
        }

        var ok = await _vm.ApplyFlagAsync(row, value);
        if (!ok)
        {
            _suppressToggle = true;
            toggle.IsOn = !value; // server rejected; snap back
            _suppressToggle = false;
            return;
        }

        // 隐私保护 decides whether a scan may upload at all, so the scan type
        // row follows it live. The hook is AppSettings.FlagChanged rather than
        // this method: the switch is also written by engine payloads and demo
        // data, and a rebuild can hand the handler a different row object.
        // (Keeping the call here as a fallback made the "off" direction miss.)
    }

    private void OnScanModelPicked(int index)
        => App.Guard("settings.model", () => ScanModelPickedCore(index));

    private async Task ScanModelPickedCore(int index)
    {
        if (index < 0 || index >= SettingsMeta.ModelOptions.Length)
        {
            return;
        }
        if (!await GateAsync(AccessControl.ActSettings))
        {
            return;
        }
        await _vm.SetScanModelAsync(SettingsMeta.ModelOptions[index].Key);
        // on failure the model stays on the server's value; the next poll rebuild resets the picker
    }

    // ===================== console section =====================

    /// <summary>
    /// The everyday console switches. Everything else that used to live in the
    /// "console" section (engine API address, demo data) is a troubleshooting
    /// knob, so it moved behind developer mode.
    /// </summary>
    private void BuildGeneral()
    {
        GeneralPanel.Children.Clear();

        // ---- start with Windows ----
        // The registry is the source of truth, so a refused write must snap the
        // switch back instead of leaving it lying about the startup state.
        ToggleSwitch? autoRunSwitch = null;
        autoRunSwitch = NewToggle(AppSettings.AutoRun, on =>
        {
            if (_suppressToggle || autoRunSwitch is null)
            {
                return;
            }
            if (!AppSettings.SetAutoRun(on))
            {
                _suppressToggle = true;
                autoRunSwitch.IsOn = !on;
                _suppressToggle = false;
            }
        }, T("Set_AutoRun"));

        GeneralPanel.Children.Add(NewCard(T("Set_AutoRun"), T("Set_AutoRunDesc"), autoRunSwitch));

        // ---- removable-drive float ----
        ToggleSwitch? usbFloatSwitch = null;
        usbFloatSwitch = NewToggle(AppSettings.UsbFloat, on =>
        {
            if (_suppressToggle || usbFloatSwitch is null) return;
            AppSettings.SetUsbFloat(on);
            if (!on)
            {
                // Turning the feature off also disarms the auto-scan: leaving
                // an invisible scan running would be worse than not scanning.
                AppSettings.SetUsbAutoScan(false);
                _suppressToggle = true;
                if (_usbAutoScanSwitch is not null) _usbAutoScanSwitch.IsOn = false;
                _suppressToggle = false;
                MainWindow.Shell?.CloseUsbFloat();
            }
            if (_usbAutoScanSwitch is not null) _usbAutoScanSwitch.IsEnabled = on;
        }, T("Set_UsbFloat"), showState: true);
        GeneralPanel.Children.Add(NewCard(T("Set_UsbFloat"), T("Set_UsbFloatDesc"), usbFloatSwitch));
        _usbFloatSwitch = usbFloatSwitch;

        ToggleSwitch? usbAutoScanSwitch = null;
        usbAutoScanSwitch = NewToggle(AppSettings.UsbAutoScan, on =>
        {
            if (_suppressToggle || usbAutoScanSwitch is null) return;
            AppSettings.SetUsbAutoScan(on);
        }, T("Set_UsbAutoScan"), showState: true);
        GeneralPanel.Children.Add(NewCard(T("Set_UsbAutoScan"), T("Set_UsbAutoScanDesc"), usbAutoScanSwitch));
        _usbAutoScanSwitch = usbAutoScanSwitch;
        _usbAutoScanSwitch.IsEnabled = AppSettings.UsbFloat;
        usbFloatSwitch.Toggled += (s, e) =>
        {
            if (_usbAutoScanSwitch is not null) _usbAutoScanSwitch.IsEnabled = usbFloatSwitch.IsOn;
        };
    }

    private ToggleSwitch? _usbFloatSwitch;
    private ToggleSwitch? _usbAutoScanSwitch;
    private ToggleSwitch? _antiKillSwitch;

    /// <summary>One shared anti-kill switch — the fleet console writes the same
    /// AppSettings field. Reflect a remote flip into the visible toggle without
    /// raising Toggled (which would echo the change back through SetAntiKill).</summary>
    private void OnAntiKillChanged(bool on)
    {
        if (_antiKillSwitch is null) return;
        UiSafe.Run("settings.antiKill", () =>
        {
            if (_antiKillSwitch.IsOn != on) _antiKillSwitch.IsOn = on;
        });
    }

    /// <summary>Local half of the shared anti-kill switch. Writing the field is
    /// enough: AppSettings.AntiKillChanged arms/disarms the guard process.</summary>
    private ToggleSwitch NewAntiKillToggle()
    {
        var toggle = new ToggleSwitch { IsOn = AppSettings.AntiKill };
        AutomationProperties.SetName(toggle, T("Rule_AntiKill"));
        toggle.Toggled += (_, _) => AppSettings.SetAntiKill(toggle.IsOn);
        _antiKillSwitch = toggle;
        return toggle;
    }

    // ===================== cloud engine card =====================

    private ToggleSwitch? _guardSwitch;
    private ToggleSwitch? _contextSwitch;
    private ComboBox? _decisionCombo;
    /// <summary>The scan type lives inside the engine card, so it goes inert with
    /// the engine like the two rows below it do.</summary>
    private ComboBox? _scanTypeCombo;

    /// <summary>The scan type row itself, kept so its second line can be repainted
    /// when 隐私保护 flips: that switch changes what every mode is allowed to do,
    /// and a description that ignored it would describe an upload that can no
    /// longer happen.</summary>
    private SettingsCard? _scanTypeCard;

    private string[] ScanModeHints() => new[]
    {
        T("Set_ScanModeAdaptiveDesc"),
        T("Set_ScanModeQuickDesc"),
        T("Set_ScanModeFullDesc"),
    };

    private string ScanTypeHint(int index)
    {
        var hints = ScanModeHints();
        var text = index >= 0 && index < hints.Length ? hints[index] : "";
        if (AppSettings.PrivacyOnly) text += "  ·  " + T("Set_PrivacyOnlyHash");
        return text;
    }

    private TextBlock? _offlineStatusText;
    private Button? _offlineProbeButton;
    private Button? _bitLockerButton;
    private Button? _safeBootGuardButton;

    private TextBlock? _engineStatusText;
    private Border? _engineStrip;
    private Button? _engineRefresh;
    private DispatcherQueueTimer? _engineTick;
    /// <summary>Seconds since the engine started, counted up locally between
    /// refreshes so the strip keeps moving instead of freezing on the last
    /// /api/health answer.</summary>
    private long _engineUptimeSec;
    /// <summary>Last /api/health answer — the ticker repaints the same line with
    /// a larger uptime, so it must not lose the dims/threshold.</summary>
    private CloudEngineInfo? _engineInfo;

    private readonly CloudScanClient _cloud = new();

    /// <summary>
    /// The "SevenEngine" card from the product shots: an on/off switch in the
    /// header, and — when expanded — a live status strip plus the scan-type
    /// choice. Everything here is wired to the real cloud: the strip is
    /// /api/health, the picker writes <see cref="AppSettings.ScanMode"/>, and
    /// the switch gates both the manual page and the download guard.
    /// </summary>
    private FrameworkElement NewCloudEngineCard()
    {
        ToggleSwitch? engineSwitch = null;
        engineSwitch = NewToggle(AppSettings.CloudEngine, on =>
        {
            if (_suppressToggle || engineSwitch is null)
            {
                return;
            }
            AppSettings.SetCloudEngine(on);
            // The engine's own "cloud_scan" flag is the same decision: it has no
            // row of its own any more, so it rides along with this switch
            // instead of being left behind saying "off" while the engine runs.
            AppSettings.SetFlag("cloud_scan", on);
            // Turning the engine back on must wake whatever was idle: the guard
            // is idempotent, the strip needs a fresh answer.
            if (on)
            {
                if (AppSettings.CloudGuard) DownloadGuard.Start();
                _ = RefreshEngineAsync();
            }
            else
            {
                _engineTick?.Stop();
                _engineTick = null;
                RenderEngineStrip(null, EngineState.Off);
            }
            ApplyEngineEnabledState();
            // The scan type row answers to two switches, so it re-checks both.
            ApplyPrivacyModeLock();
        }, "SevenEngine", showState: true);

        var expander = new SettingsExpander
        {
            Header = "SevenEngine",
            Description = T("Set_CloudEngineDesc"),
            Content = engineSwitch,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            IsExpanded = true,
        };

        expander.ItemsHeader = BuildEngineStrip();

        // ---- scan type: a native ComboBox, hints as native tooltips ----
        // Everything in this row is stock WinUI: the drop-down is the framework's
        // own ComboBox (not the hand-built PickerMenu the rest of the shell uses
        // for its long lists) and each option explains itself through a plain
        // ToolTip, which is the bubble the product shots show.
        var modeDescs = ScanModeHints();
        var typeCombo = NewNativeCombo(
            new[] { T("Set_ScanModeAdaptive"), T("Set_ScanModeQuick"), T("Set_ScanModeFull") },
            modeDescs,
            (int)AppSettings.ScanMode,
            T("Set_ScanType"),
            index =>
            {
                // Selecting the hash-only option on the user's behalf (privacy
                // turned on) must not be written back as their own choice.
                if (_suppressModeWrite) return;
                if (index < 0 || index > (int)AppSettings.CloudScanMode.Full) return;
                AppSettings.SetScanMode((AppSettings.CloudScanMode)index);
                // The drop-down only shows the bare label, so the row says what
                // the chosen mode actually does.
                if (_scanTypeCard is not null) _scanTypeCard.Description = ScanTypeHint(index);
            });
        var typeCard = NewCard(T("Set_ScanType"), ScanTypeHint((int)AppSettings.ScanMode), typeCombo);
        _scanTypeCard = typeCard;
        // SettingsExpander indents its items to nest them under the header, but
        // this row is a full card like the ones on the page: left on that
        // indent it hangs 40px short of the card above it, which reads as a row
        // that forgot to reach the edge.
        //
        // Cancelling the indent alone lines its text up with the page cards —
        // not quite with the header right above it. Measured off a 2x
        // screenshot every card starts at x=227 and its title's first bright
        // pixel at 289, and so does the expander header, while this nested row
        // lands on 294: its content is inset half a dip further than the
        // header's. Trimming the card's padding to close that gap is worse than
        // the gap itself — any explicit Padding pushes the header presenter past
        // the item host's left clip and the title loses its first glyph (the row
        // reads "描类型"), so the row keeps the padding the toolkit gives it.
        typeCard.Margin = new Thickness(-ExpanderItemIndent, 0, 0, 0);
        _scanTypeCombo = typeCombo;
        expander.Items.Add(typeCard);

        // A closed card still has to tell the truth: pull the current state and
        // keep counting the uptime while the page is on screen.
        _ = RefreshEngineAsync();
        return expander;
    }

    private enum EngineState { Checking, Healthy, Offline, Off }

    private Border BuildEngineStrip()
    {
        _engineStatusText = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var badge = new FontIcon
        {
            Glyph = "\uE73E", // CheckMark; swapped for a warning glyph when not healthy
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        };
        _engineBadge = badge;

        _engineRefresh = new Button
        {
            Content = T("Set_Refresh"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(_engineRefresh, T("Set_Refresh"));
        _engineRefresh.Click += async (s, e) => await RefreshEngineAsync();

        var grid = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
            Padding = new Thickness(14, 8, 12, 8),
        };
        grid.Children.Add(badge);
        Grid.SetColumn(_engineStatusText, 1);
        grid.Children.Add(_engineStatusText);
        Grid.SetColumn(_engineRefresh, 2);
        grid.Children.Add(_engineRefresh);

        _engineStrip = new Border
        {
            Child = grid,
            CornerRadius = new CornerRadius(4),
            Margin = new Thickness(0, 0, 0, 4),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        RenderEngineStrip(null, EngineState.Checking);
        return _engineStrip;
    }

    private FontIcon? _engineBadge;

    /// <summary>Paints the strip. Colours are literal rather than theme brushes:
    /// "healthy" is a green that no accent or theme dictionary carries, and the
    /// page can be light or dark, so both variants are spelled out.</summary>
    private void RenderEngineStrip(CloudEngineInfo? info, EngineState state)
    {
        if (_engineStrip is null || _engineStatusText is null || _engineBadge is null) return;

        bool dark = ActualTheme == ElementTheme.Dark;
        (Windows.UI.Color bg, Windows.UI.Color border, Windows.UI.Color fg) = state switch
        {
            EngineState.Healthy => dark
                ? (Windows.UI.Color.FromArgb(0xFF, 0x18, 0x2C, 0x1E), Windows.UI.Color.FromArgb(0xFF, 0x2C, 0x4B, 0x33), Windows.UI.Color.FromArgb(0xFF, 0x9F, 0xE6, 0xB0))
                : (Windows.UI.Color.FromArgb(0xFF, 0xE8, 0xF6, 0xEA), Windows.UI.Color.FromArgb(0xFF, 0xBF, 0xE3, 0xC7), Windows.UI.Color.FromArgb(0xFF, 0x1B, 0x5E, 0x20)),
            EngineState.Offline => dark
                ? (Windows.UI.Color.FromArgb(0xFF, 0x2E, 0x1E, 0x1B), Windows.UI.Color.FromArgb(0xFF, 0x4D, 0x33, 0x2C), Windows.UI.Color.FromArgb(0xFF, 0xF3, 0xB0, 0x9A))
                : (Windows.UI.Color.FromArgb(0xFF, 0xFD, 0xEC, 0xE8), Windows.UI.Color.FromArgb(0xFF, 0xF2, 0xC9, 0xBE), Windows.UI.Color.FromArgb(0xFF, 0x8A, 0x2D, 0x14)),
            _ => dark
                ? (Windows.UI.Color.FromArgb(0xFF, 0x24, 0x24, 0x26), Windows.UI.Color.FromArgb(0xFF, 0x3A, 0x3A, 0x3D), Windows.UI.Color.FromArgb(0xFF, 0xB4, 0xB4, 0xB8))
                : (Windows.UI.Color.FromArgb(0xFF, 0xF3, 0xF3, 0xF3), Windows.UI.Color.FromArgb(0xFF, 0xE0, 0xE0, 0xE0), Windows.UI.Color.FromArgb(0xFF, 0x42, 0x42, 0x42)),
        };

        _engineStrip.Background = new SolidColorBrush(bg);
        _engineStrip.BorderBrush = new SolidColorBrush(border);
        _engineStrip.BorderThickness = new Thickness(1);
        _engineStatusText.Foreground = new SolidColorBrush(fg);
        _engineBadge.Foreground = new SolidColorBrush(fg);
        _engineBadge.Glyph = state switch
        {
            EngineState.Healthy => "\uE73E",   // check mark
            EngineState.Offline => "\uE7BA",   // warning triangle
            EngineState.Off => "\uE7E8",       // power / paused
            _ => "\uE895",                     // sync
        };
        if (_engineRefresh is not null)
        {
            _engineRefresh.IsEnabled = state != EngineState.Off;
            _engineRefresh.Visibility = state == EngineState.Off ? Visibility.Collapsed : Visibility.Visible;
        }

        _engineStatusText.Text = state switch
        {
            EngineState.Checking => "SevenEngine · " + T("Cloud_Checking"),
            EngineState.Off => "SevenEngine · " + T("Set_EngineOff"),
            EngineState.Offline => "SevenEngine · " + T("Cloud_Offline") + " · " + T("Set_EngineOfflineHint"),
            _ => "SevenEngine · " + T("Cloud_Ready") +
                 " · " + (info?.Engine ?? "-") +
                 " · " + T("Cloud_Dims") + " " + (info?.FeatureDim ?? 0) +
                 " · " + T("Cloud_Threshold") + " " + (info?.Threshold ?? 0) +
                 " · " + string.Format(T("Set_UptimeSeconds"), _engineUptimeSec),
        };
    }

    /// <summary>One /api/health round trip; also (re)starts the uptime ticker so
    /// the seconds keep climbing between refreshes.</summary>
    private async Task RefreshEngineAsync()
    {
        if (!AppSettings.CloudEngine)
        {
            RenderEngineStrip(null, EngineState.Off);
            return;
        }

        RenderEngineStrip(null, EngineState.Checking);
        var info = await _cloud.GetHealthAsync(TimeSpan.FromSeconds(8));
        if (!AppSettings.CloudEngine)
        {
            RenderEngineStrip(null, EngineState.Off);
            return;
        }

        if (info is null)
        {
            _engineInfo = null;
            _engineTick?.Stop();
            _engineTick = null;
            RenderEngineStrip(null, EngineState.Offline);
            return;
        }

        _engineInfo = info;
        _engineUptimeSec = info.UptimeSec;
        RenderEngineStrip(info, EngineState.Healthy);
        StartEngineTick();
    }

    private void StartEngineTick()
    {
        if (_engineTick is not null) return;
        _engineTick = DispatcherQueue?.CreateTimer();
        if (_engineTick is null) return;
        _engineTick.Interval = TimeSpan.FromSeconds(1);
        _engineTick.Tick += (s, e) =>
        {
            if (!AppSettings.CloudEngine || _engineInfo is null) return;
            _engineUptimeSec++;
            RenderEngineStrip(_engineInfo, EngineState.Healthy);
        };
        _engineTick.Start();
    }

    /// <summary>Rows below the engine are inert while it is off; greying them is
    /// the only way to say that without a second explanation card.</summary>
    private void ApplyEngineEnabledState()
    {
        var on = AppSettings.CloudEngine;
        if (_guardSwitch is not null) _guardSwitch.IsEnabled = on;
        if (_contextSwitch is not null) _contextSwitch.IsEnabled = on;
        if (_decisionCombo is not null) _decisionCombo.IsEnabled = on;
        if (_scanTypeCombo is not null) _scanTypeCombo.IsEnabled = on && !AppSettings.PrivacyOnly;
    }

    /// <summary>
    /// Keeps the scan-type row honest about 隐私保护. The client already caps
    /// every mode to hash-only while privacy is on, so leaving the drop-down on
    /// 自适应/完整 let the row promise uploads that never happen. Here the row
    /// shows the mode that is actually in force, and greys out instead of
    /// offering choices that would be silently overruled.
    ///
    /// The stored mode is deliberately left alone: it is the user's preference,
    /// and it comes back the moment privacy is switched off.
    /// </summary>
    /// <summary>
    /// Any switch that the UI did not write itself — an engine payload, demo
    /// data, the OOBE flow — still has to reach the rows that depend on it.
    /// Marshalled because <see cref="AppSettings.SetFlag"/> can be called from a
    /// poll thread.
    /// </summary>
    private void OnStoredFlagChanged(string key, bool value)
    {
        if (key != "privacy_enabled") return;
        var queue = DispatcherQueue;
        if (queue is null) ApplyPrivacyModeLock();
        else queue.TryEnqueue(ApplyPrivacyModeLock);
    }

    private void ApplyPrivacyModeLock()
    {
        if (_scanTypeCombo is null)
        {
            App.DevLog("privacy lock: no combo yet");
            return;
        }

        var privacy = AppSettings.PrivacyOnly;
        App.DevLog($"privacy lock: enter privacy={privacy} engine={AppSettings.CloudEngine}");

        _suppressModeWrite = true;
        try
        {
            _scanTypeCombo.SelectedIndex = privacy
                ? (int)AppSettings.CloudScanMode.Quick
                : (int)AppSettings.ScanMode;
        }
        finally
        {
            _suppressModeWrite = false;
        }

        _scanTypeCombo.IsEnabled = !privacy && AppSettings.CloudEngine;
        if (_scanTypeCard is not null) _scanTypeCard.Description = ScanTypeHint(_scanTypeCombo.SelectedIndex);
        App.DevLog($"privacy lock: privacy={privacy} engine={AppSettings.CloudEngine} enabled={_scanTypeCombo.IsEnabled} index={_scanTypeCombo.SelectedIndex}");
    }

    /// <summary>Set while the page writes the mode itself, so the combo's
    /// SelectionChanged does not mistake it for a user pick.</summary>
    private bool _suppressModeWrite;

    /// <summary>
    /// A stock <see cref="ComboBox"/>. The items carry the label only: the control's
    /// selection box is a one-line box, so a second line of explanation inside it
    /// overflowed the border and ran under the chevron. The explanation lives in
    /// the row description, which is where a reader looks anyway.
    /// </summary>
    private static ComboBox NewNativeCombo(IReadOnlyList<string> labels,
        IReadOnlyList<string>? descriptions, int selected, string accessibleName, Action<int> onPicked)
    {
        var box = new ComboBox
        {
            MinWidth = 250,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(box, accessibleName);

        for (int i = 0; i < labels.Count; i++)
        {
            // Plain string content: one line, so the closed control stays the
            // height the rest of the rows are.
            var item = new ComboBoxItem { Content = labels[i] };
            var desc = descriptions is not null && i < descriptions.Count ? descriptions[i] : null;
            AutomationProperties.SetName(item, labels[i]);
            // The explanation is still reachable for a screen reader even though
            // it is not drawn inside the drop-down.
            if (!string.IsNullOrEmpty(desc)) AutomationProperties.SetHelpText(item, desc);
            box.Items.Add(item);
        }

        // SelectedIndex is set before the handler is attached, so building the
        // row never counts as a user pick (that would write the setting again).
        box.SelectedIndex = selected >= 0 && selected < labels.Count ? selected : 0;

        box.SelectionChanged += (s, e) =>
        {
            if (box.SelectedIndex < 0) return;
            onPicked(box.SelectedIndex);
        };
        return box;
    }

    /// <summary>A borderless on/off switch; the shared shell style for setting rows.</summary>
    /// <param name="automationName">
    /// Accessible name for the switch. The row label lives in a sibling TextBlock, so
    /// without this a screen reader (and UI automation) only sees an anonymous toggle.
    /// </param>
    private static ToggleSwitch NewToggle(bool isOn, Action<bool> onChanged, string? automationName = null,
        bool showState = false)
    {
        var toggle = new ToggleSwitch
        {
            IsOn = isOn,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            MinWidth = 0,
        };
        // Empty content is the shell's house style for a bare pill. The cloud
        // switches keep the framework's own "开/关" labels instead: those rows
        // are the ones a user has to be certain about before switching them off.
        if (!showState)
        {
            toggle.OnContent = "";
            toggle.OffContent = "";
        }
        if (!string.IsNullOrEmpty(automationName))
        {
            AutomationProperties.SetName(toggle, automationName);
        }
        toggle.Toggled += (s, e) => onChanged(toggle.IsOn);
        return toggle;
    }

    /// <summary>
    /// The native toolkit card: icon slot, header/description typography, hover
    /// states and the two-column content layout all come from the system
    /// template instead of a hand-built Border+Grid.
    /// </summary>
    /// <summary>How far SettingsExpander pushes its items in from the left edge
    /// of the expander card. Cancelled per row when a nested card has to line up
    /// with the full-width cards on the page instead of nest under the header.
    /// Measured off a screenshot: 37.5 is what makes the row's text sit exactly
    /// where the sibling cards' text does.</summary>
    private const double ExpanderItemIndent = 37.5;

    private static SettingsCard NewCard(string label, string desc, FrameworkElement content)
    {
        return new SettingsCard
        {
            Header = label,
            Description = desc,
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
    }

    // ===================== management: access control =====================

    /// <summary>
    /// Local access control. One row per thing that is protected — the password,
    /// the lockout rules, the quiet hours, the administrator's methods, the
    /// recovery key — plus one folded card for what each action demands.
    /// <para>
    /// Once any method is configured the whole block is masked until the
    /// section is unlocked, so the state of the protection is not readable by
    /// whoever walks up to the machine. It re-masks when the page is left and
    /// when the idle window runs out.
    /// </para>
    /// </summary>
    private void BuildManage()
    {
        ManageHeader.Text = AuthStrings.T("Mgmt");
        ManageDesc.Text = AuthStrings.T("MgmtDesc");
        ManageHeader.Visibility = Visibility.Visible;
        ManageDesc.Visibility = Visibility.Visible;
        ManagePanel.Margin = new Thickness(0);
        ManagePanel.Children.Clear();

        // With no method configured there is nothing to verify against, so the
        // section stays open — masking it would only dead-end on "unlock" with
        // no key to give. Once a method exists it masks, and then every page
        // switch puts the mask back.
        var required = ManagementLevel();
        _manageRenderedUnlocked = required == AuthLevel.None || AccessControl.ManagementUnlocked;

        // Only when there is something to re-lock: an unconfigured section was
        // never masked, so offering "lock now" there would do nothing visible.
        var lockNow = AuthStrings.T("MgmtLockNow");
        if (!string.Equals(ManageLockNow.Content as string, lockNow, StringComparison.Ordinal))
        {
            ManageLockNow.Content = lockNow;
            AutomationProperties.SetName(ManageLockNow, lockNow);
        }
        ManageLockNow.Visibility = _manageRenderedUnlocked && required != AuthLevel.None
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (!_manageRenderedUnlocked)
        {
            ManagePanel.Children.Add(NewLockedCard(required));
            return;
        }

        // Ordered by what it protects rather than by the order the rows were
        // written in: who you are (password, methods), then what being disabled
        // means (attempts, window), then how to get back in, then who may do
        // any of it. The old order put the method row after the quiet window,
        // which split the identity pair in half.
        ManagePanel.Children.Add(NewLinkCard(
            AuthStrings.T("PwdSet"),
            // "已设置 / 未设置" rather than "密码": the header already says what
            // the row is about, so repeating the word told the reader nothing.
            // What they need from the right-hand side is whether it is armed.
            AccessControl.HasPassword ? AuthStrings.T("Set") : AuthStrings.T("NotSet"),
            AccessControl.ActAuth,
            OpenPasswordDialogAsync));

        // One level, one row: the console has a single administrator. The
        // methods behind it are a set, so password + key + Hello can all be
        // ticked at once.
        ManagePanel.Children.Add(NewMethodCard());

        ManagePanel.Children.Add(NewLinkCard(
            AuthStrings.T("Limits"),
            LimitsSummaryText(),
            AccessControl.ActLimits,
            OpenLimitsDialogAsync));

        ManagePanel.Children.Add(NewLinkCard(
            AuthStrings.T("Quiet"),
            QuietSummaryText(),
            AccessControl.ActQuiet,
            OpenQuietDialogAsync));

        // The way back in. A recovery key is not the unlock key: the key proves
        // who you are, the stick gets a machine nobody can prove anything on back
        // to a usable state.
        ManagePanel.Children.Add(NewLinkCard(
            AuthStrings.T("Recovery"),
            RecoverySummaryText(),
            AccessControl.ActAuth,
            OpenRecoveryDialogAsync));

        ManagePanel.Children.Add(NewPolicyCard());
    }

    /// <summary>The lockout row's status line.</summary>
    private static string LimitsSummaryText()
    {
        // "失败 0 次后锁定 5 分钟" is not a policy, it is noise: with no attempt
        // limit there is no lockout to describe, whatever the duration says.
        if (AppSettings.FailLimit <= 0) return AuthStrings.T("Opt_Unlimited");
        return AppSettings.LockMinutes == AppSettings.LockMinutesForever
            ? string.Format(AuthStrings.T("LimitsSummaryForever"), AppSettings.FailLimit)
            : string.Format(AuthStrings.T("LimitsSummary"),
                            AppSettings.FailLimit, AppSettings.LockMinutes);
    }

    /// <summary>The recovery row's status line. "Ready" used to mean "a stick
    /// was made once, months ago" — which reads as "the stick is in the machine
    /// right now". Those are different states and the row says which one.</summary>
    private static string RecoverySummaryText()
    {
        if (AccessControl.RecoveryPresent()) return AuthStrings.T("RecoveryReady");
        return AppSettings.RecoveryMade
            ? AuthStrings.T("RecoveryMadeOnly")
            : AuthStrings.T("RecoveryNone");
    }

    /// <summary>The quiet-hours row's right-hand status line.</summary>
    private static string QuietSummaryText()
    {
        return AppSettings.QuietEnabled
            ? string.Format(AuthStrings.T("QuietSummary"), QuietHours.Window)
            : AuthStrings.T("NotSet");
    }

    /// <summary>Which level the section itself asks for: administrator once any
    /// method is set up, otherwise nothing — locking an empty section would only
    /// teach the wrong lesson about where the lock lives.</summary>
    private static AuthLevel ManagementLevel() =>
        AccessControl.IsConfigured(AuthLevel.Admin) ? AuthLevel.Admin : AuthLevel.None;

    private SettingsCard NewLockedCard(AuthLevel required)
    {
        var unlock = new Button
        {
            Content = AuthStrings.T("MgmtUnlock"),
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        unlock.Click += async (s, e) =>
        {
            var outcome = await AuthDialogs.VerifyAsync(XamlRoot, required);
            if (outcome == AuthOutcome.Ok)
            {
                AccessControl.TouchManagement();
                AccessControl.OpenSession(required);
                BuildManage();
            }
            // A failure is already counted inside the verification window;
            // counting it again here would halve the configured allowance.
        };

        return new SettingsCard
        {
            Header = AuthStrings.T("MgmtLocked"),
            // No seconds/minutes in this line any more: the section simply stays
            // open until the page is left, so there is nothing to count down.
            Description = AuthStrings.T("MgmtLockedDesc"),
            Content = unlock,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Right,
        };
    }

    /// <summary>The dialog rows: a whole card that opens a dialog, with the current
    /// state on the right so the dialog is not the only way to find out. Each row
    /// names the policy action that guards it, so "may change the lockout rules"
    /// and "may change who has to authenticate" can be handed out separately.
    /// <para>
    /// The labels carry no trailing ellipsis. That mark is the Win32-menu way of
    /// promising a dialog; here the card already draws an action icon, and the
    /// same string is reused verbatim as the dialog's own title, where dots are
    /// plainly wrong.
    /// </para></summary>
    private SettingsCard NewLinkCard(string label, string status, string action, Func<Task> open)
    {
        var right = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        right.Children.Add(new TextBlock
        {
            Text = status,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        });
        // No chevron here: SettingsCard already draws its own ActionIcon when
        // IsClickEnabled is set, and two of them read as a broken control.

        var card = new SettingsCard
        {
            Header = label,
            Content = right,
            IsClickEnabled = true,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Right,
        };
        AutomationProperties.SetName(card, label);

        // Tapped rather than Click: the toolkit's Click event is not part of its
        // documented surface, and IsClickEnabled already gives the row its
        // pointer-over and pressed states.
        card.Tapped += async (s, e) =>
        {
            if (!await GateAsync(action)) return;
            await open();
            // Working in the section is activity: it must not lock mid-edit.
            AccessControl.TouchManagement();
            BuildManage();
        };
        return card;
    }

    private SettingsCard NewMethodCard()
    {
        const AuthLevel level = AuthLevel.Admin;

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var configured = AccessControl.MethodsFor(level).Count > 0;

        buttons.Children.Add(new TextBlock
        {
            Text = AccessControl.DescribeMethods(level),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        });

        buttons.Children.Add(LinkButton(
            configured ? AuthStrings.T("Edit") : AuthStrings.T("Add"),
            configured ? "\uE70F" : "\uE710",
            async () =>
            {
                if (!await GateAsync(AccessControl.ActAuth)) return;
                if (await AuthDialogs.MethodsAsync(XamlRoot, level))
                {
                    AccessControl.TouchManagement();
                    BuildManage();
                }
            }));

        if (configured)
        {
            var clear = LinkButton(AuthStrings.T("Clear"), "\uE74D", async () =>
            {
                if (!await GateAsync(AccessControl.ActAuth)) return;
                if (await ConfirmClearAsync(level))
                {
                    AccessControl.SetMethods(level, Array.Empty<AuthMethod>());
                    AccessControl.TouchManagement();
                    BuildManage();
                }
            });
            buttons.Children.Add(clear);
        }

        var header = AuthStrings.T("AdminAuth");
        var card = new SettingsCard
        {
            Header = header,
            Description = AuthStrings.T("AdminAuthDesc"),
            Content = buttons,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Right,
        };
        // Named like the dialog rows: a screen reader, and any UI automation, would
        // otherwise see a card whose only label is a child TextBlock.
        AutomationProperties.SetName(card, header);
        return card;
    }

    private static Button LinkButton(string text, string glyph, Func<Task> onClick)
    {
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        content.Children.Add(new FontIcon
        {
            FontFamily = (FontFamily)Application.Current.Resources["SymbolThemeFontFamily"],
            Glyph = glyph,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
        });
        content.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var button = new Button
        {
            Content = content,
        };
        AutomationProperties.SetName(button, text);
        button.Click += async (s, e) => await onClick();
        return button;
    }

    private async Task<bool> ConfirmClearAsync(AuthLevel level)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = level == AuthLevel.User ? AuthStrings.T("UserAuth") : AuthStrings.T("AdminAuth"),
            Content = new TextBlock
            {
                Text = AuthStrings.T("AuthClearConfirm"),
                TextWrapping = TextWrapping.Wrap,
                FontSize = 14,
            },
            PrimaryButtonText = Localization.T("Action_OK"),
            CloseButtonText = Localization.T("Action_Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        ShellTheme.ApplyTo(dialog);
        try
        {
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// What each action demands: one card, one row per action, one tick each.
    /// Two states are all the product has — nothing to prove, or administrator —
    /// so a two-entry drop-down was a menu to say yes or no; a tick says it
    /// directly, and eight ticks fit in the space of three drop-downs.
    /// <para>
    /// Built by hand rather than with a SettingsExpander: its expanded area is a
    /// bare ContentPresenter with no card surface, which left these rows flat on
    /// the page background instead of on a card like every other block here.
    /// </para>
    /// </summary>
    private FrameworkElement NewPolicyCard()
    {
        var rows = new StackPanel();

        foreach (var action in AccessControl.Actions)
        {
            var name = AccessControl.ActionName(action);

            var tick = new CheckBox
            {
                IsChecked = AccessControl.LevelFor(action) == AuthLevel.Admin,
                MinWidth = 0,
                Padding = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            AutomationProperties.SetName(tick, name);

            var key = action;
            tick.Click += async (s, e) => await OnPolicyTickedAsync(key, tick);

            var row = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                    new ColumnDefinition { Width = GridLength.Auto },
                },
                Padding = new Thickness(16, 1, 12, 1),
                MinHeight = 34,
            };
            row.Children.Add(new TextBlock
            {
                Text = name,
                FontSize = 14,
                VerticalAlignment = VerticalAlignment.Center,
            });
            Grid.SetColumn(tick, 1);
            row.Children.Add(tick);
            rows.Children.Add(row);
        }

        var list = new StackPanel { Visibility = Visibility.Collapsed };
        list.Children.Add(InnerDivider());
        list.Children.Add(rows);
        list.Children.Add(new Border { Height = 8 });

        return FoldCard(AuthStrings.T("Policy"), AuthStrings.T("PolicyDesc"), list, expanded: false);
    }

    /// <summary>One hairline between two rows of the same card.</summary>
    private static Border InnerDivider() => new()
    {
        Height = 1,
        Margin = new Thickness(16, 0, 16, 0),
        Background = ThemeBrush("DividerStrokeColorDefaultBrush"),
    };

    /// <summary>
    /// Card surface, header, fold. The chevron flips so the state is readable
    /// without opening it.
    /// </summary>
    private FrameworkElement FoldCard(string title, string desc, StackPanel body, bool expanded = true)
    {
        // ThemeBrush() on a themed key can hand back the other theme's value
        // (the merged dictionaries settle on Dark), which made the secondary
        // text white on a light card — invisible. Resolve the grey from the
        // page's own theme instead so it always contrasts with the surface.
        // ARGB, not RGB: #9E000000 is semi-transparent BLACK (the light-theme
        // secondary text), #C5FFFFFF semi-transparent WHITE (dark theme).
        Brush secondaryText() => new SolidColorBrush(ActualTheme == ElementTheme.Dark
            ? Windows.UI.Color.FromArgb(0xC5, 0xFF, 0xFF, 0xFF)
            : Windows.UI.Color.FromArgb(0x9E, 0x00, 0x00, 0x00));

        var chevron = new FontIcon
        {
            Glyph = expanded ? "\uE70E" : "\uE70D",
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = secondaryText(),
        };

        var titles = new StackPanel { Spacing = 2 };
        titles.Children.Add(new TextBlock { Text = title, FontSize = 14 });
        if (!string.IsNullOrEmpty(desc))
        {
            titles.Children.Add(new TextBlock
            {
                Text = desc,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Foreground = secondaryText(),
            });
        }

        var head = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
            Padding = new Thickness(16, 11, 16, 11),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        head.Children.Add(titles);
        Grid.SetColumn(chevron, 1);
        head.Children.Add(chevron);

        var stack = new StackPanel();
        stack.Children.Add(head);
        stack.Children.Add(body);

        var card = new Border
        {
            // Semi-transparent on purpose: this card must let the window's
            // Mica/Acrylic backdrop show through, exactly like the native
            // SettingsCard rows beside it. An opaque fill (the old 0xFF grey)
            // killed the material and made this one card read as a dead flat
            // block. Take the alpha/colour straight from the theme's Panel
            // brush values (light #B3FFFFFF, dark #0DFFFFFF) instead of via
            // ThemeBrush(): the merged dictionaries can hand back the other
            // theme's value, which also made sibling text invisible once.
            Background = new SolidColorBrush(ActualTheme == ElementTheme.Dark
                ? Windows.UI.Color.FromArgb(0x0D, 0xFF, 0xFF, 0xFF)
                : Windows.UI.Color.FromArgb(0xB3, 0xFF, 0xFF, 0xFF)),
            BorderBrush = ThemeBrush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(0, 0, 0, 4),
            Child = stack,
        };

        head.Tapped += (s, e) =>
        {
            var open = body.Visibility != Visibility.Visible;
            body.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            chevron.Glyph = open ? "\uE70E" : "\uE70D";
        };

        body.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        return card;
    }

    /// <summary>Theme brush by key, with a transparent fallback: a missing key
    /// must not take the settings page down with it.</summary>
    private static Brush ThemeBrush(string key)
    {
        try
        {
            if (Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush)
            {
                return brush;
            }
        }
        catch
        {
            // fall through
        }
        return new SolidColorBrush(Microsoft.UI.Colors.Transparent);
    }

    /// <summary>
    /// Applies one tick. Refused in two cases, both of which put the tick back:
    /// a tick that would demand a level nobody can prove, and a change the
    /// policy for changing the policy does not allow.
    /// </summary>
    private async Task OnPolicyTickedAsync(string action, CheckBox tick)
    {
        var wantAdmin = tick.IsChecked == true;
        var wasAdmin = AccessControl.LevelFor(action) == AuthLevel.Admin;

        if (wantAdmin && !AccessControl.IsConfigured(AuthLevel.Admin))
        {
            tick.IsChecked = wasAdmin;
            await ShowInfoAsync(AuthStrings.T("Policy"), AuthStrings.T("AdminAuthDesc"));
            return;
        }

        if (!await GateAsync(AccessControl.ActPolicy))
        {
            tick.IsChecked = wasAdmin;
            return;
        }

        AccessControl.SetLevel(action, wantAdmin ? AuthLevel.Admin : AuthLevel.None);
        AccessControl.TouchManagement();
    }

    private async Task ShowInfoAsync(string title, string message)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 13 },
            CloseButtonText = Localization.T("Action_OK"),
        };
        ShellTheme.ApplyTo(dialog);
        try { await dialog.ShowAsync(); } catch { }
    }

    private async Task OpenPasswordDialogAsync()
    {
        if (await AuthDialogs.PasswordSettingsAsync(XamlRoot))
        {
            BuildManage();
        }
    }

    private async Task OpenLimitsDialogAsync()
    {
        if (await AuthDialogs.LimitsAsync(XamlRoot))
        {
            BuildManage();
        }
    }

    private async Task OpenRecoveryDialogAsync()
    {
        await AuthDialogs.RecoveryAsync(XamlRoot);
    }

    private async Task OpenQuietDialogAsync()
    {
        if (await AuthDialogs.QuietAsync(XamlRoot))
        {
            // The schedule may already be running: apply it now instead of
            // waiting for the next watchdog tick to notice.
            LockScreenHost.Sync();
            BuildManage();
        }
    }

    /// <summary>One place for the policy check, so every caller handles a "no"
    /// the same way.</summary>
    private Task<bool> GateAsync(string action) =>
        XamlRoot is null ? Task.FromResult(true) : AuthDialogs.RequireAsync(XamlRoot, action);
}
