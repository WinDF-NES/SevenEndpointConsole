using System;
using System.Collections.Generic;
using System.IO;
using DrawingBitmap = System.Drawing.Bitmap;
using DrawingGraphics = System.Drawing.Graphics;
using DrawingImaging = System.Drawing.Imaging.ImageFormat;
using DrawingInterpolation = System.Drawing.Drawing2D.InterpolationMode;
using DrawingColor = System.Drawing.Color;
using DrawingRectangle = System.Drawing.Rectangle;
using DrawingLockMode = System.Drawing.Imaging.ImageLockMode;
using DrawingPixelFormat = System.Drawing.Imaging.PixelFormat;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using SevenEndpoint.Console.Services;
using SevenEndpoint.Console.ViewModels;

namespace SevenEndpoint.Console.Views;

/// <summary>One card in the store grid. Bound with classic {Binding} so no
/// x:DataType / generated-code dependency is introduced.</summary>
public sealed class StoreCard
{
    public StoreEntry Entry { get; init; } = new();
    public string Name { get; init; } = "";
    public string AuthorLine { get; init; } = "";
    public string VersionLine { get; init; } = "";
    public string Description { get; init; } = "";
    public string Tags { get; init; } = "";
    public string StatusLine { get; init; } = "";

    /// <summary>Install-state chip in the card footer: "已安装" or "可更新".
    /// Empty + collapsed for anything not on this machine.</summary>
    public string StatusText { get; init; } = "";
    public Visibility StatusVisibility { get; init; } = Visibility.Collapsed;
    public Brush StatusBg { get; init; } = new SolidColorBrush();
    public Brush StatusFg { get; init; } = new SolidColorBrush();
    /// <summary>Two ARGB stops for the tile's gradient header, assigned from a
    /// fixed palette by plugin id so a card keeps the same colour across
    /// rebuilds (no per-hover recolouring → no relayout churn).</summary>
    public Windows.UI.Color CardC1 { get; init; }
    public Windows.UI.Color CardC2 { get; init; }
    public string KindLabel { get; init; } = "";
    public string CategoryLabel { get; init; } = "";
    /// <summary>Visible only on AI-authored cards, and only while the AI
    /// shelf switch is on (they are filtered out entirely when it is off).</summary>
    public Visibility AiBadgeVisibility { get; init; } = Visibility.Collapsed;
    /// <summary>Filled/outline star glyph for the card's bookmark toggle.</summary>
    public string StarGlyph { get; init; } = "\uE734";
    public string StarTip { get; init; } = "";
    /// <summary>Gold when starred, accent otherwise — a starred card should
    /// read at a glance, same convention as GitHub.</summary>
    public Brush StarBrush { get; init; } = new SolidColorBrush();
    public Brush StarBg { get; init; } = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
    /// <summary>Per-machine install count, e.g. "已装 3 次". Collapsed at zero.</summary>
    public string InstallLine { get; init; } = "";
    public Visibility InstallVisibility { get; init; } = Visibility.Collapsed;
    public BitmapImage? Icon { get; init; }
    public BitmapImage? Preview { get; init; }
    /// <summary>Soft, large, blurred copy of the icon used as the tile header
    /// backdrop; the crisp icon is drawn on top inside a translucent plate.</summary>
    public BitmapImage? HeaderBlur { get; init; }
    public Brush KindBrush { get; init; } = new SolidColorBrush();
}

public sealed partial class PluginStorePage : Page
{
    private static readonly Brush FeatureBrush =
        new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x1D, 0x8A, 0x4E));
    private static readonly Brush ModificationBrush =
        new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x7A, 0x46, 0xC8));
    private static readonly Brush ResourceBrush =
        new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xD1, 0x78, 0x18));

    private readonly ConsoleViewModel _vm;
    private StoreIndex _index = new();
    private PluginKind? _filter;
    private string? _category;
    private string _search = "";
    private StoreCard? _detail;
    private bool _loadedOnce;
    private bool _busy;
    private bool _closing;
    /// <summary>True while the dedicated search result view is shown instead of
    /// the home shelves. The filter bar is only visible in this mode.</summary>
    private bool _searchMode;

    /// <summary>Where the home shelves were scrolled to before search opened.
    /// Coming back from search used to dump the user at the top of the page.</summary>
    private double _homeScroll;
    /// <summary>Guards the initial IsOn assignment so restoring the saved
    /// AI-shelf preference does not double-write settings or rebuild cards
    /// before the page has an index.</summary>
    private bool _suppressAiToggle = true;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _searchTimer;

    public PluginStorePage()
    {
        InitializeComponent();

        _vm = MainWindow.Shell!.Vm;
        DataContext = _vm;
        AiToggle.IsOn = AppSettings.ShowAiPlugins;
        _suppressAiToggle = false;
        InitSortBox();

        // Material: the card/detail surfaces bind to one shared AcrylicBrush
        // resource. Re-tint it from the saved backdrop choice now, then follow
        // live material/theme flips through ShellMaterial's broadcast. Keeping
        // one instance and re-tinting in place avoids a data-template rebuild.
        ApplyStoreMaterial();
        ShellMaterial.MaterialChanged += OnStoreMaterialChanged;
        Unloaded += (_, _) => ShellMaterial.MaterialChanged -= OnStoreMaterialChanged;

        Loaded += async (_, _) =>
        {
            ApplyStoreMaterial();
            await LoadAsync();
        };

        // Hero carousel: build the three slides once and start auto-rotation.
        // Pointer hover pauses it so the user can read a slide without it
        // sliding away; the play button is a manual override.
        _heroTimer = DispatcherQueue.CreateTimer();
        _heroTimer.Interval = TimeSpan.FromSeconds(4);
        _heroTimer.IsRepeating = true;
        _heroTimer.Tick += (_, _) =>
        {
            if (!_heroPaused && !_heroHover && _heroSlideCount > 1)
                HeroStep(1);
        };
        Loaded += (_, _) => { BuildHero(); _heroTimer.Start(); };
        Unloaded += (_, _) => _heroTimer.Stop();

        // PipsPager mirrors the screenshot FlipView in both directions; the
        // guards keep the two-way wiring from echoing the same index back.
        ShotFlip.SelectionChanged += (_, _) =>
        {
            if (ShotFlip.SelectedIndex >= 0 && ShotPager.SelectedPageIndex != ShotFlip.SelectedIndex)
                ShotPager.SelectedPageIndex = ShotFlip.SelectedIndex;
        };
        ShotPager.SelectedIndexChanged += (_, _) =>
        {
            if (ShotPager.SelectedPageIndex >= 0
                && ShotPager.SelectedPageIndex < ShotFlip.Items.Count
                && ShotFlip.SelectedIndex != ShotPager.SelectedPageIndex)
            {
                ShotFlip.SelectedIndex = ShotPager.SelectedPageIndex;
            }
        };
    }

    // ============ material ============
    private AcrylicBrush? _storeSurfaceBrush;

    /// <summary>Re-tints the one AcrylicBrush shared by every card surface and
    /// the detail sheet to match the saved window material (Mica / Mica Alt /
    /// Acrylic / none) and the current theme. Resolve the StaticResource lazily
    /// (it is not available until InitializeComponent + first layout).</summary>
    private void ApplyStoreMaterial()
    {
        try
        {
            _storeSurfaceBrush ??= Resources.TryGetValue("StoreSurfaceBrush", out var b)
                ? b as AcrylicBrush
                : null;
            if (_storeSurfaceBrush is not null)
                ShellMaterial.RetintSharedSurface(_storeSurfaceBrush);

            ApplyFooterScrim();
        }
        catch { }
    }

    /// <summary>The footer veil only exists to keep titles readable over the
    /// colour bloom. When the chosen material is opaque ("none", or transparency
    /// disabled) the acrylic sheet already hides that bloom, so a leftover veil
    /// would draw a horizontal seam across an otherwise flat card — drop it to
    /// transparent in that case. Set from code (not a theme dictionary) because
    /// the colour also has to follow the light/dark flip.</summary>
    private void ApplyFooterScrim()
    {
        if (!Resources.TryGetValue("StoreFooterScrimBrush", out var res)
            || res is not SolidColorBrush scrim)
        {
            return;
        }

        var bloomVisible = AppSettings.Backdrop != BackdropKind.None
                           && ShellMaterial.TransparencyEnabled;
        scrim.Color = !bloomVisible ? Windows.UI.Color.FromArgb(0, 0, 0, 0)
            : ShellTheme.IsDark() ? ARGB(0x1A, 0, 0, 0)
            : ARGB(0x14, 255, 255, 255);
    }

    private void OnStoreMaterialChanged() => ApplyStoreMaterial();

    /// <summary>Thin indeterminate bar at the window edge while a network
    /// round-trip is in flight. Deliberately non-modal: the cached cards stay
    /// clickable, so the store never looks frozen while GitHub answers.</summary>
    private void SetBusy(bool on)
        => BusyBar.Visibility = on ? Visibility.Visible : Visibility.Collapsed;

    // ============ hero carousel ============
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _heroTimer;
    private bool _heroPaused;
    private bool _heroHover;
    private bool _heroFading;
    private int _heroSlideCount = 3;
    private int _heroIndex;
    private HeroSlide[]? _slides;
    // Two stacked stages. _heroFront is the visible one; _heroBack is parked at
    // opacity 0 and receives the incoming slide during a cross-fade. They swap
    // roles after each run so neither ever has to be torn down mid-animation.
    private ContentControl? _heroFront;
    private ContentControl? _heroBack;

    /// <summary>One hero slide. Colours are literal ARGB so the gradient can
    /// be bound straight into a LinearGradientBrush; icons are BitmapImages
    /// resolved from installed plugin art.</summary>
    private sealed class HeroSlide
    {
        public Windows.UI.Color C1 { get; init; }
        public Windows.UI.Color C2 { get; init; }
        public string Kicker { get; init; } = "";
        public string Title { get; init; } = "";
        public string Subtitle { get; init; } = "";
        public System.Collections.Generic.List<BitmapImage> Icons { get; init; } = new();
    }

    private static Windows.UI.Color ARGB(byte a, byte r, byte g, byte b)
        => Windows.UI.Color.FromArgb(a, r, g, b);

    /// <summary>Build the three banner slides. Icons are sampled from the
    /// current index (first few entries of a matching category); if the
    /// index has not loaded yet the slide simply shows fewer icons and is
    /// rebuilt on the next refresh. Hover/text colour is fixed white because
    /// every slide sits on a saturated gradient.</summary>
    private void BuildHero()
    {
        var slides = new[]
        {
            new HeroSlide {
                C1 = ARGB(0xFF, 0x36, 0xC6, 0xB4), C2 = ARGB(0xFF, 0x2E, 0x8B, 0xC9),
                Kicker = "SEVENENDPOINT STORE",
                Title = "欢迎光临插件商店",
                Subtitle = "用插件与主题扩展你的安全防护工作台，让每一次扫描都更顺手。",
            },
            new HeroSlide {
                C1 = ARGB(0xFF, 0x2E, 0x6F, 0xE6), C2 = ARGB(0xFF, 0x1D, 0x4E, 0xD8),
                Kicker = "SECURITY",
                Title = "安全守护 · 一路在线",
                Subtitle = "威胁拦截、规则库、防护评分——把安全能力装进控制台。",
            },
            new HeroSlide {
                C1 = ARGB(0xFF, 0x8B, 0x5C, 0xF0), C2 = ARGB(0xFF, 0x6D, 0x28, 0xC7),
                Kicker = "PRODUCTIVITY",
                Title = "效率工具 · 随手可用",
                Subtitle = "清理、提速、快捷入口，常用页面一页直达。",
            },
        };

        // Sample up to six plugin icons for each slide from the live index.
        var byCat = new System.Collections.Generic.Dictionary<string, System.Collections.Generic.List<StoreEntry>>();
        foreach (var e in _index.Plugins)
        {
            var key = e.CategoryKey ?? "other";
            if (!byCat.TryGetValue(key, out var list)) { list = new(); byCat[key] = list; }
            list.Add(e);
        }
        System.Collections.Generic.List<StoreEntry> Sample(params string[] keys)
        {
            var acc = new System.Collections.Generic.List<StoreEntry>();
            foreach (var k in keys)
                if (byCat.TryGetValue(k, out var l)) acc.AddRange(l);
            return acc;
        }
        void Fill(HeroSlide slide, System.Collections.Generic.List<StoreEntry> picks)
        {
            foreach (var e in picks.Take(6))
            {
                var img = Bitmap(PluginRepository.CacheFile(e, e.Icon));
                if (img is not null) slide.Icons.Add(img);
            }
        }
        Fill(slides[0], Sample("security", "tool", "appearance"));
        Fill(slides[1], Sample("security"));
        Fill(slides[2], Sample("tool", "appearance"));

        _slides = slides;
        _heroSlideCount = slides.Length;
        _heroIndex = 0;
        _heroFront = HeroStage;
        _heroBack = HeroStageBack;
        _heroFront.Opacity = 1;
        _heroBack.Opacity = 0;
        _heroFront.Content = slides[0];
        _heroBack.Content = null;
        BuildHeroDots();
        UpdateHeroPlayGlyph();
    }

    private void BuildHeroDots()
    {
        HeroDots.Children.Clear();
        for (var i = 0; i < _heroSlideCount; i++)
        {
            var dot = new Border
            {
                Width = 8, Height = 8, CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(ARGB(0x66, 0xFF, 0xFF, 0xFF)),
                Tag = i,
            };
            dot.PointerPressed += (_, _) =>
            {
                if (i == _heroIndex) return;
                HeroFadeTo(i);
            };
            HeroDots.Children.Add(dot);
        }
        RefreshHeroDots(0);
    }

    private void RefreshHeroDots(int active)
    {
        for (var i = 0; i < HeroDots.Children.Count; i++)
        {
            if (HeroDots.Children[i] is Border dot)
                dot.Background = new SolidColorBrush(i == active
                    ? ARGB(0xFF, 0xFF, 0xFF, 0xFF)
                    : ARGB(0x66, 0xFF, 0xFF, 0xFF));
        }
    }

    // Slides switch explicitly inside HeroFadeTo; no selection event needed.

    private void OnHeroPrev(object sender, RoutedEventArgs e) => HeroStep(-1);

    private void OnHeroNext(object sender, RoutedEventArgs e) => HeroStep(1);

    /// <summary>Advance one slide. Within the run FlipView keeps its native
    /// slide animation; crossing the boundary (last → first or first → last)
    /// would otherwise make FlipView rewind through every slide in between,
    /// so that case uses a cross-fade and reads as a seamless wrap.</summary>
    private void HeroStep(int delta)
    {
        if (_heroSlideCount < 2 || _heroFading) return;
        var next = (_heroIndex + delta + _heroSlideCount) % _heroSlideCount;
        HeroFadeTo(next);
    }

    /// <summary>Cross-fade the banner to a target slide: fade the FlipView down,
    /// swap the index while it is invisible, then fade it back up. Used for the
    /// last→first wrap and for multi-slide dot jumps.</summary>
    private void HeroFadeTo(int target)
    {
        if (_heroFading || target < 0 || target >= _heroSlideCount) return;
        if (_heroFront is null || _heroBack is null || _slides is null) return;
        if (target >= _slides.Length) return;
        if (target == _heroIndex) return;
        _heroFading = true;

        // Load the incoming slide into the parked layer, then cross-fade the two
        // stacked stages: new one rises 0→1 while the old one falls 1→0. Their
        // opacities stay complementary throughout, so the banner never dips to
        // the dark container between slides the way the old sequential fade-out
        // → swap → fade-in did. On completion swap the front/back references.
        var outgoing = _heroFront;
        var incoming = _heroBack;
        incoming.Content = _slides[target];
        incoming.Opacity = 0;
        RefreshHeroDots(target);
        Comp.CrossFade(outgoing, incoming, 520, () =>
        {
            _heroFront = incoming;
            _heroBack = outgoing;
            _heroIndex = target;
            _heroFading = false;
            // outgoing now parks at opacity 0; clear its content so the recycled
            // layer does not hold a stale slide (and its decoded icons) forever.
            outgoing.Content = null;
        });
    }

    private void OnHeroEnter(object sender, PointerRoutedEventArgs e) => _heroHover = true;
    private void OnHeroExit(object sender, PointerRoutedEventArgs e) => _heroHover = false;

    private void OnHeroPlayToggle(object sender, RoutedEventArgs e)
    {
        _heroPaused = !_heroPaused;
        UpdateHeroPlayGlyph();
    }

    private void UpdateHeroPlayGlyph()
    {
        HeroPlayGlyph.Glyph = _heroPaused ? "\uE768" : "\uE769"; // play : pause
        ToolTipService.SetToolTip(HeroPlayButton, _heroPaused ? "继续轮播" : "暂停轮播");
    }

    private static string T(string key) => Localization.T(key);

    /// <summary>Decodes an image from disk. <paramref name="decodeWidth"/> caps
    /// the decoded bitmap width — promo screenshots are 1080p+, and decoding
    /// them at full size just to show them in a 560 px pane cost ~8 MB each and
    /// made the detail sheet stutter open.</summary>
    private static BitmapImage? Bitmap(string? path, int decodeWidth = 0)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        try
        {
            var bmp = new BitmapImage();
            if (decodeWidth > 0) bmp.DecodePixelWidth = decodeWidth;
            bmp.UriSource = new Uri(path, UriKind.Absolute);
            return bmp;
        }
        catch (Exception) { return null; }
    }

    /// <summary>Build a soft, enlarged, blurred backdrop from the plugin icon.
    /// Downscale → upscale with a high-quality bicubic filter is a cheap
    /// separable blur that needs no extra NuGet dependency. Result is cached
    /// to a sidecar .blur.png next to the cached icon so it is generated at
    /// most once per artwork file (filter/refresh rebuilds never regenerate).
    /// Falls back to null (the header keeps its solid colour) on any error.</summary>
    private static readonly Dictionary<string, BitmapImage?> BlurCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> BloomInFlight = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object BloomGate = new();

    private static string BloomPath(string iconPath) => iconPath + ".bloom-v6-edge.png";

    /// <summary>Cache-or-file lookup only — this never generates. Producing the
    /// artwork is a gaussian pass per plugin; doing 40+ of them inline during a
    /// page build froze the store for seconds on first run. Missing sidecars are
    /// built on the thread pool by <see cref="PrepareBloomsAsync"/> and the
    /// cards are rebuilt once when they land.</summary>
    private static BitmapImage? BlurredHeader(string? iconPath)
    {
        if (string.IsNullOrEmpty(iconPath) || !File.Exists(iconPath)) return null;
        if (BlurCache.TryGetValue(iconPath, out var cached)) return cached;

        var file = BloomPath(iconPath);
        if (!File.Exists(file)) return null;    // scheduled, not on disk yet

        BitmapImage? result;
        try { result = new BitmapImage(new Uri(file, UriKind.Absolute)); }
        catch (Exception) { result = null; }
        BlurCache[iconPath] = result;
        return result;
    }

    /// <summary>Generates one bloom sidecar. Pure GDI+: no XAML object is touched
    /// here, so it is safe to call from any thread.</summary>
    private static void BuildBloomFile(string iconPath)
    {
        try
        {
            // v6 = white-base bloom with its OUTER BAND faded to the card's dark
            // base. The white base keeps the colour field bright through the
            // gaussian pass, but a bright edge leaks through the card's rounded
            // anti-aliased corners as a light outline ("white edge on all four
            // corners"). Feathering the outer ~12% down to dark before saving
            // means the arc blends into the card instead of glowing. Suffix bump
            // retires the v5 white-to-the-edge sidecars.
            var outPath = BloomPath(iconPath);
            if (!File.Exists(outPath))
            {
                using var src = new DrawingBitmap(iconPath);
                const int W = 352, H = 236;
                using var canvas = new DrawingBitmap(W, H);

                // 1) Bright base: the acrylic sheet ON TOP frosts this colour
                //    field into tinted glass. White (not transparent) keeps the
                //    gaussian pass from polluting RGB with zero-alpha black.
                using (var g = DrawingGraphics.FromImage(canvas))
                {
                    g.Clear(DrawingColor.White);

                    var sw = Math.Max(4, src.Width / 16);
                    var sh = Math.Max(4, src.Height / 16);
                    using var small = new DrawingBitmap(sw, sh);
                    using (var sg = DrawingGraphics.FromImage(small))
                    {
                        sg.InterpolationMode = DrawingInterpolation.HighQualityBicubic;
                        sg.DrawImage(src, 0, 0, sw, sh);
                    }
                    var blooms = SampleBlooms(small, max: 8);

                    if (blooms.Count == 0)
                        blooms.Add(DrawingColor.FromArgb(0xFF, 0x1C, 0xAF, 0x52)); // accent fallback

                    // Broad colour wash so the bloom reaches the card edges.
                    var baseC = blooms[0];
                    using (var wash = new System.Drawing.SolidBrush(
                        DrawingColor.FromArgb(38, baseC.R, baseC.G, baseC.B)))
                        g.FillRectangle(wash, 0, 0, W, H);

                    // Two blooms per sampled colour, spread across the full
                    // canvas (not just the middle) with larger radii, so the
                    // colour field covers far more of the header.
                    var rnd = new Random(StableHash(iconPath));
                    var blobs = blooms.Count * 2;
                    for (var i = 0; i < blobs; i++)
                    {
                        var c = blooms[i % blooms.Count];
                        var cx = W * (0.05 + 0.90 * rnd.NextDouble());
                        var cy = H * (0.05 + 0.90 * rnd.NextDouble());
                        var rad = 100 + rnd.Next(90);
                        using var brush = new System.Drawing.SolidBrush(
                            DrawingColor.FromArgb(104, c.R, c.G, c.B));
                        g.FillEllipse(brush, (float)(cx - rad), (float)(cy - rad), rad * 2, rad * 2);
                    }
                }

                // 3) Wider Gaussian blur (sigma 13) melts the discs into one
                //    continuous haze with no visible disc edges.
                GaussianBlur(canvas, 26);

                // 4) Feather the outer band down to the card's dark base. The
                //    bloom is drawn on white, so its edges are bright; a rounded
                //    Border only anti-aliases its Background, so that bright edge
                //    bled through the arc as a light outline on all four corners.
                //    Multiplying each edge pixel toward dark (0,0,0) over a soft
                //    ramp makes the arc read as part of the card, not a frame.
                FeatherEdge(canvas, band: 24);

                canvas.Save(outPath, DrawingImaging.Png);
            }
            // Done — the next rebuild picks the sidecar up through BlurredHeader.
        }
        catch (Exception)
        {
            // One unreadable icon must never take a shelf down with it.
        }
    }

    /// <summary>Schedules every missing bloom sidecar on the thread pool (max 3
    /// at a time — GDI+ decoding is CPU bound and 46 icons at once starves the
    /// compositor), then rebuilds the cards exactly once so all headers appear
    /// together instead of popping in one by one.</summary>
    private async void PrepareBloomsAsync()
    {
        var missing = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in _index.Plugins)
        {
            var icon = PluginRepository.CacheFile(e, e.Icon);
            if (string.IsNullOrEmpty(icon) || !File.Exists(icon)) continue;
            if (!seen.Add(icon)) continue;
            if (BlurCache.ContainsKey(icon) || File.Exists(BloomPath(icon))) continue;
            lock (BloomGate)
            {
                if (!BloomInFlight.Add(icon)) continue;
            }
            missing.Add(icon);
        }
        if (missing.Count == 0) return;

        try
        {
            await Task.Run(() =>
            {
                var options = new ParallelOptions { MaxDegreeOfParallelism = 3 };
                Parallel.ForEach(missing, options, icon => BuildBloomFile(icon));
            });
        }
        catch (Exception) { }
        finally
        {
            lock (BloomGate)
            {
                foreach (var icon in missing) BloomInFlight.Remove(icon);
            }
        }

        // BitmapImage is a XAML object: re-read the files on the UI thread.
        foreach (var icon in missing)
        {
            BlurCache.Remove(icon);
            BlurredHeader(icon);
        }
        if (!_busy) BuildCards();
    }

    /// <summary>Pick the most saturated, mid-bright pixels from a tiny icon
    /// sample as representative bloom colours. De-duplicates near-identical
    /// hues and skips transparent / near-white / near-black pixels.</summary>
    private static List<DrawingColor> SampleBlooms(DrawingBitmap tiny, int max)
    {
        var list = new List<DrawingColor>();
        var data = tiny.LockBits(new DrawingRectangle(0, 0, tiny.Width, tiny.Height),
            DrawingLockMode.ReadOnly, DrawingPixelFormat.Format32bppArgb);
        try
        {
            var stride = data.Stride;
            var buf = new byte[stride * tiny.Height];
            System.Runtime.InteropServices.Marshal.Copy(data.Scan0, buf, 0, buf.Length);
            for (var y = 0; y < tiny.Height; y++)
            {
                for (var x = 0; x < tiny.Width; x++)
                {
                    var o = y * stride + x * 4;
                    var a = buf[o + 3];
                    if (a < 140) continue;
                    var b = buf[o]; var g = buf[o + 1]; var r = buf[o + 2];
                    var mx = Math.Max(r, Math.Max(g, b));
                    var mn = Math.Min(r, Math.Min(g, b));
                    if (mx < 60 || mn > 235) continue;          // near-black / near-white
                    var sat = mx - mn;
                    if (sat < 30) continue;                      // greyish
                    var c = DrawingColor.FromArgb(0xFF, r, g, b);
                    // de-dup: skip if a close hue is already present
                    var dup = list.Any(q =>
                        Math.Abs(q.R - r) + Math.Abs(q.G - g) + Math.Abs(q.B - b) < 90);
                    if (!dup) list.Add(c);
                    if (list.Count >= max) return list;
                }
            }
        }
        finally { tiny.UnlockBits(data); }
        return list;
    }

    /// <summary>Fades the outer <paramref name="band"/> pixels of a bloom toward
    /// black so the card's rounded-corner anti-aliasing no longer reveals a
    /// bright rim. Uses a smoothstep ramp on the smaller of the four distances
    /// to the edges (so corners, nearest two edges, fade soonest), applied to
    /// RGB in place. Alpha is left at 255 — the dark base then matches the
    /// card surface instead of turning transparent and polluting the hue.</summary>
    private static void FeatherEdge(DrawingBitmap bmp, int band)
    {
        if (band < 1) return;
        var w = bmp.Width; var h = bmp.Height;
        var data = bmp.LockBits(new DrawingRectangle(0, 0, w, h),
            DrawingLockMode.ReadWrite, DrawingPixelFormat.Format32bppArgb);
        try
        {
            var stride = data.Stride;
            var px = new byte[stride * h];
            System.Runtime.InteropServices.Marshal.Copy(data.Scan0, px, 0, px.Length);
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    var d = Math.Min(Math.Min(x, w - 1 - x), Math.Min(y, h - 1 - y));
                    if (d >= band) continue;
                    // smoothstep(t): 0 at the very edge, 1 at the inner end of band
                    var t = d / (double)band;
                    var k = t * t * (3 - 2 * t);
                    var o = y * stride + x * 4;
                    px[o] = (byte)(px[o] * k);         // B
                    px[o + 1] = (byte)(px[o + 1] * k); // G
                    px[o + 2] = (byte)(px[o + 2] * k); // R
                    // alpha (o+3) stays 255
                }
            System.Runtime.InteropServices.Marshal.Copy(px, 0, data.Scan0, px.Length);
        }
        finally { bmp.UnlockBits(data); }
    }

    /// <summary>Separable Gaussian blur in-place. Two 1D passes (horizontal then
    /// vertical) with a normalised kernel — O(n·radius) instead of O(n·radius²),
    /// fast enough for a one-time 352×236 sidecar generation.</summary>
    private static void GaussianBlur(DrawingBitmap bmp, int radius)
    {
        if (radius < 1) return;
        var w = bmp.Width; var h = bmp.Height;
        var sigma = Math.Max(1, radius / 2.0);
        var kernel = new double[radius * 2 + 1];
        double sum = 0;
        for (var i = -radius; i <= radius; i++)
        {
            var v = Math.Exp(-(i * i) / (2 * sigma * sigma)) / (Math.Sqrt(2 * Math.PI) * sigma);
            kernel[i + radius] = v; sum += v;
        }
        for (var i = 0; i < kernel.Length; i++) kernel[i] /= sum;

        var data = bmp.LockBits(new DrawingRectangle(0, 0, w, h),
            DrawingLockMode.ReadWrite, DrawingPixelFormat.Format32bppArgb);
        try
        {
            var stride = data.Stride;
            var px = new byte[stride * h];
            System.Runtime.InteropServices.Marshal.Copy(data.Scan0, px, 0, px.Length);
            var tmp = new byte[px.Length];

            // horizontal
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                    Convolve(px, tmp, stride, x, y, w, h, kernel, radius, 4, 0);
            // vertical
            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                    Convolve(tmp, px, stride, x, y, w, h, kernel, radius, 4, 1);

            System.Runtime.InteropServices.Marshal.Copy(px, 0, data.Scan0, px.Length);
        }
        finally { bmp.UnlockBits(data); }
    }

    private static void Convolve(byte[] src, byte[] dst, int stride, int x, int y,
        int w, int h, double[] kernel, int radius, int channels, int direction)
    {
        var o = y * stride + x * 4;
        for (var c = 0; c < channels; c++)
        {
            double acc = 0;
            for (var k = -radius; k <= radius; k++)
            {
                int sx, sy;
                if (direction == 0) { sx = Math.Clamp(x + k, 0, w - 1); sy = y; }
                else { sx = x; sy = Math.Clamp(y + k, 0, h - 1); }
                acc += src[sy * stride + sx * 4 + c] * kernel[k + radius];
            }
            dst[o + c] = (byte)Math.Clamp((int)Math.Round(acc), 0, 255);
        }
    }

    private static int StableHash(string s)
    {
        unchecked
        {
            var h = 17;
            foreach (var ch in s) h = h * 31 + ch;
            return h;
        }
    }

    private static Brush BrushFor(PluginKind kind) => kind switch
    {
        PluginKind.Modification => ModificationBrush,
        PluginKind.Resource => ResourceBrush,
        _ => FeatureBrush,
    };

    /// <summary>Status line for a successful index fetch: plain "connected"
    /// when the direct GitHub route worked, "connected via mirror &lt;host&gt;"
    /// when the failover had to detour. Tells the user why the store is slow
    /// without exposing any of the retry machinery.</summary>
    private string OnlineStatusText()
    {
        var host = PluginRepository.LastMirrorHost;
        return host.Length == 0
            ? T("Plug_Online")
            : string.Format(T("Plug_Mirror"), host);
    }

    private async Task LoadAsync()
    {
        if (_loadedOnce) return;
        _loadedOnce = true;

        // Render the bundled repository first so the store never waits on a
        // blocked GitHub connection; the online index then replaces it in place.
        _index = PluginRepository.OfflineIndex();
        StatusText.Text = T("Plug_Offline");
        IndexStamp.Text = string.IsNullOrEmpty(_index.Updated)
            ? "" : string.Format(T("Plug_Updated"), _index.Updated);
        ApplyFilterLabels();
        BuildCategoryChips();
        BuildCards();

        StatusText.Text = T("Plug_Checking");
        SetBusy(true);
        var (index, online) = await PluginRepository.GetIndexAsync();
        SetBusy(false);
        if (!online)
        {
            StatusText.Text = T("Plug_Offline");
            return;
        }
        _index = index;
        StatusText.Text = OnlineStatusText();
        IndexStamp.Text = string.IsNullOrEmpty(index.Updated)
            ? "" : string.Format(T("Plug_Updated"), index.Updated);
        BuildCategoryChips();
        await WarmThenRebuildAsync(index);
    }

    /// <summary>Fresh artwork lives in the repository, not in the EXE's
    /// embedded copy. Pull icons/screenshots over the network first (bounded
    /// so a dead route never blocks the page), then rebuild cards so every
    /// thumbnail binds to a new, content-hashed file.</summary>
    private async Task WarmThenRebuildAsync(StoreIndex index)
    {
        try
        {
            using var warmCts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            SetBusy(true);
            await PluginRepository.WarmCacheAsync(index, warmCts.Token).ConfigureAwait(true);
        }
        catch (Exception) { }
        finally { SetBusy(false); }
        BuildCards();
        var keep = _heroIndex;
        BuildHero();
        if (keep >= 0 && keep < _heroSlideCount && _slides is not null)
        {
            _heroIndex = keep;
            // BuildHero reset the layers with slide 0 on the front stage; put the
            // kept slide back there and re-park the back stage, keeping both in sync.
            if (_heroFront is not null && _heroBack is not null)
            {
                _heroFront.Content = _slides[keep];
                _heroFront.Opacity = 1;
                _heroBack.Content = null;
                _heroBack.Opacity = 0;
            }
            RefreshHeroDots(keep);
        }
    }

    // ============ filters: kind chips, category chips, search ============

    private void ApplyFilterLabels()
    {
        FilterAll.Content = T("Plug_All");
        FilterFeature.Content = T("Plug_KindFeature");
        FilterModification.Content = T("Plug_KindModification");
        FilterResource.Content = T("Plug_KindResource");
        AiToggle.OnContent = T("Plug_ShowAi");
        AiToggle.OffContent = T("Plug_ShowAi");
        StyleFilter(FilterAll, _filter is null);
        StyleFilter(FilterFeature, _filter == PluginKind.Feature);
        StyleFilter(FilterModification, _filter == PluginKind.Modification);
        StyleFilter(FilterResource, _filter == PluginKind.Resource);
    }

    /// <summary>Rebuilds the category chip row from the live index, so a plugin
    /// author adding a category to index.json gets a chip with zero host work.
    /// The category key list is closed (report/appearance/security/tool/other)
    /// to keep translations finite; unknown raw values land in "other".
    /// AI-only categories are skipped while the AI shelf is hidden, so no chip
    /// ever leads to an empty grid.</summary>
    private void BuildCategoryChips()
    {
        CatRow.Children.Clear();
        CatRow.Children.Add(CategoryChip(null, T("Plug_CatAll")));
        var visible = _index.Plugins.Where(p => AiToggle.IsOn || !p.AiDeveloped);
        foreach (var key in visible.Select(p => p.CategoryKey).Distinct()
                     .OrderBy(k => k == "other" ? 1 : 0).ThenBy(k => k))
        {
            var label = T("Plug_Cat_" + char.ToUpperInvariant(key[0]) + key[1..]);
            CatRow.Children.Add(CategoryChip(key, label));
        }
    }

    private Button CategoryChip(string? key, string label)
    {
        var chip = new Button { Content = label, MinWidth = 76 };
        chip.Click += (_, _) =>
        {
            _category = key;
            BuildCategoryChips();
            BuildCards();
        };
        StyleFilter(chip, Equals(_category, key));
        return chip;
    }

    // ============ search view (top-right entry → dedicated result page) ============

    // ============ home ⇄ result transition ============

    /// <summary>Outgoing column: a short dip with an 8px lift, so the shelves
    /// read as receding rather than being cut off.</summary>
    private const int SwapOutMs = 130;

    /// <summary>Incoming column: dissolve while rising 14px. Slightly longer
    /// than the dip so the two halves read as one move, not two events.</summary>
    private const int SwapInMs = 240;

    private static readonly Vector2 SwapEase = new(0.16f, 1f);

    private UIElement[] HomeColumn => new UIElement[] { HeroBanner, StoreIntroBar, ShelvesHost };
    private UIElement[] ResultColumn => new UIElement[] { FilterPanel, SearchHost };

    /// <summary>Bumped on every swap; a run whose token is stale drops its
    /// completion instead of writing Visibility over a newer state (rapid
    /// click-through on 更多 › and 返回 used to leave both columns up).</summary>
    private int _swapToken;

    /// <summary>
    /// Moves between the home shelves and the dedicated result view with a
    /// dissolve instead of a hard cut. Shared by search and by the category
    /// "更多 ›" link — both land on the same banner-free screen, only the title
    /// and the filters differ.
    ///
    /// The two columns occupy the same page slot and change the scroll height,
    /// so they must not be visible together: the outgoing one fades to nothing
    /// first, then the swap happens and the new one becomes visible at opacity
    /// zero. Cross-fading in place would render both layouts stacked.
    /// </summary>
    private void SwapColumn(bool toResult, Action? done = null)
    {
        var token = ++_swapToken;
        var entering = toResult ? ResultColumn : HomeColumn;
        var leaving = toResult ? HomeColumn : ResultColumn;

        void Reveal()
        {
            if (token != _swapToken) return;

            foreach (var el in leaving) el.Visibility = Visibility.Collapsed;

            for (var i = 0; i < entering.Length; i++)
            {
                var el = entering[i];
                // Reset the XAML value first: the previous run left the leaving
                // column at Opacity 0, and a property pass would otherwise
                // re-stamp that zero over the ramp.
                el.Opacity = 0;
                el.Visibility = Visibility.Visible;
                var last = i == entering.Length - 1;
                Comp.FadeSlide(el, 0, 1, 12, 0, SwapInMs, SwapEase, SwapEase,
                    last ? new Action(() =>
                    {
                        if (token != _swapToken) return;
                        done?.Invoke();
                    }) : null);
            }
        }

        for (var i = 0; i < leaving.Length; i++)
        {
            Comp.FadeSlide(leaving[i], 1, 0, 0, -8, SwapOutMs, SwapEase, SwapEase,
                i == 0 ? new Action(Reveal) : null);
        }
    }

    /// <summary>Switch from the home shelves into the search result view. The
    /// filter bar is revealed here (hidden on home), search takes focus and the
    /// result grid reuses the same card template as the shelves.</summary>
    private void OnEnterSearch(object sender, RoutedEventArgs e)
    {
        _searchMode = true;
        _homeScroll = PageScroll.VerticalOffset;
        // Build first: the grid must be populated by the time the column
        // dissolves in, otherwise the cards pop in after the motion ends.
        BuildCards();
        SwapColumn(true, () =>
        {
            PageScroll.ChangeView(null, 0, null, true);
            SearchBox.Focus(FocusState.Programmatic);
        });
    }

    /// <summary>Return home. Clears the query and all filters so the shelves
    /// come back exactly as they were, then hides the filter bar again.</summary>
    private void OnExitSearch(object sender, RoutedEventArgs e)
    {
        _searchMode = false;
        _search = "";
        SearchBox.Text = "";
        _filter = null;
        _category = null;
        SearchEntryButton.Visibility = Visibility.Visible;
        ExitSearchButton.Visibility = Visibility.Collapsed;
        ApplyFilterLabels();
        BuildCategoryChips();
        BuildCards();
        SwapColumn(false, () =>
        {
            // The shelves only have a usable extent once they are laid out
            // again, so the offset comes back one tick after the dissolve.
            var restore = _homeScroll;
            DispatcherQueue.TryEnqueue(() => PageScroll.ChangeView(null, restore, null, true));
        });
    }

    /// <summary>Ctrl+F: open the search view from anywhere on the page and put
    /// the caret in the box. Inside search it just refocuses the query.</summary>
    private void OnSearchAccelerator(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (!_searchMode) OnEnterSearch(this, new RoutedEventArgs());
        SearchBox.Focus(FocusState.Programmatic);
        SearchBox.SelectAll();
    }

    /// <summary>Keep the result GridView at 2–8 columns as the window resizes,
    /// same rule as the old shelf layout so cards never crop or letterbox.</summary>
    private void OnSearchAreaSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width <= 0) return;
        // ItemsPanelTemplate children are not promoted to named fields; resolve the
        // live wrap panel through ItemsPanelRoot instead.
        if (SearchGrid.ItemsPanelRoot is not ItemsWrapGrid wrap) return;
        var columns = Math.Clamp((int)Math.Floor(e.NewSize.Width / 190.0), 2, 8);
        wrap.ItemWidth = Math.Floor(e.NewSize.Width / columns);
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        // The search box only drives the dedicated result view. On the home
        // shelves it is hidden, so ignore any text event from there.
        if (!_searchMode) return;
        // Debounced: rebuilding the grid for every keystroke stutters; 250 ms
        // of quiet is imperceptible but keeps the rebuild to one per burst.
        if (_searchTimer is null)
        {
            _searchTimer = DispatcherQueue.CreateTimer();
            _searchTimer.Interval = TimeSpan.FromMilliseconds(250);
            _searchTimer.IsRepeating = false;
            _searchTimer.Tick += (_, _) => BuildCards();
        }
        _search = SearchBox.Text.Trim();
        _searchTimer.Stop();
        _searchTimer.Start();
    }

    /// <summary>AI shelf switch. Persisted via AppSettings so the preference
    /// survives restarts; rebuilds both the chip row (AI-only categories must
    /// disappear too) and the card grid.</summary>
    private void OnAiToggle(object sender, RoutedEventArgs e)
    {
        if (_suppressAiToggle) return;
        AppSettings.SetShowAiPlugins(AiToggle.IsOn);
        BuildCategoryChips();
        BuildCards();
    }

    // ---- sort + star ----

    private bool _suppressSort;

    /// <summary>Sort selector (default / stars / installs). Items are filled in
    /// code so the labels follow the active language; the persisted index is
    /// restored behind the suppress flag so restoring doesn't write back.</summary>
    private void InitSortBox()
    {
        _suppressSort = true;
        SortBox.Items.Clear();
        SortBox.Items.Add(new ComboBoxItem { Content = T("Plug_SortDefault") });
        SortBox.Items.Add(new ComboBoxItem { Content = T("Plug_SortStars") });
        SortBox.Items.Add(new ComboBoxItem { Content = T("Plug_SortInstalls") });
        SortBox.SelectedIndex = AppSettings.StoreSort;
        _suppressSort = false;
    }

    private void OnSortChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSort) return;
        AppSettings.SetStoreSort(SortBox.SelectedIndex);
        BuildCards();
    }

    /// <summary>Card star toggle. Rebuilds the grid so the star glyph flips and
    /// an active "by stars" sort re-ranks immediately.</summary>
    private void OnStarClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not StoreCard card) return;
        AppSettings.ToggleStar(card.Entry.Id);
        BuildCards();
        // The detail sheet may be open on this very plugin — keep its Star
        // button in step with the card underneath.
        if (_detail is not null && string.Equals(_detail.Entry.Id, card.Entry.Id, StringComparison.OrdinalIgnoreCase))
            RefreshDetailStar();
    }

    private static readonly Windows.UI.Color StarYellow =
        Windows.UI.Color.FromArgb(0xFF, 0xEA, 0xC5, 0x4F);

    /// <summary>Fixed gradient palette for the Class Widgets-style tiles. Each
    /// plugin is assigned one pair by a stable hash of its id, so colours do
    /// not reshuffle when the grid is rebuilt by a filter or a refresh.</summary>
    private static readonly (Windows.UI.Color A, Windows.UI.Color B)[] TilePalette =
    {
        (ARGB(0xFF,0xF8,0x8A,0x5A), ARGB(0xFF,0xF2,0x5D,0x6B)), // coral
        (ARGB(0xFF,0x4F,0xC9,0xF0), ARGB(0xFF,0x2F,0x7A,0xD9)), // sky
        (ARGB(0xFF,0x5C,0xC9,0x9C), ARGB(0xFF,0x2F,0x9B,0x74)), // mint
        (ARGB(0xFF,0xF5,0xC8,0x5B), ARGB(0xFF,0xEC,0x9B,0x3C)), // amber
        (ARGB(0xFF,0x9A,0x8C,0xF0), ARGB(0xFF,0x6B,0x54,0xD6)), // violet
        (ARGB(0xFF,0x5A,0xC8,0xC0), ARGB(0xFF,0x2E,0x9E,0xA6)), // teal
        (ARGB(0xFF,0xF2,0x8B,0xB5), ARGB(0xFF,0xD5,0x5B,0x8E)), // rose
        (ARGB(0xFF,0x7E,0xB4,0xF5), ARGB(0xFF,0x3F,0x6E,0xC9)), // blue
    };

    private static (Windows.UI.Color A, Windows.UI.Color B) TileColors(string id)
    {
        unchecked
        {
            var h = 17;
            foreach (var c in id) h = h * 31 + c;
            return TilePalette[(uint)h % (uint)TilePalette.Length];
        }
    }

    private static Brush StarBrushFor(bool starred)
        => starred
            ? new SolidColorBrush(StarYellow)
            : Application.Current.Resources["Accent"] as Brush ?? new SolidColorBrush();

    /// <summary>Detail-sheet Star button: filled gold star + gold label while
    /// starred, outline accent star otherwise.</summary>
    private void RefreshDetailStar()
    {
        if (_detail is null) return;
        var starred = AppSettings.IsStarred(_detail.Entry.Id);
        DetailStarGlyph.Text = starred ? "\uE735" : "\uE734";
        DetailStarGlyph.Foreground = StarBrushFor(starred);
        ToolTipService.SetToolTip(DetailStarButton,
            starred ? T("Plug_StarRemove") : T("Plug_StarAdd"));
    }

    private void OnDetailStarClick(object sender, RoutedEventArgs e)
    {
        if (_detail is null) return;
        AppSettings.ToggleStar(_detail.Entry.Id);
        RefreshDetailStar();
        // Rebuild the grid behind the sheet so the card flips too and an
        // active "by stars" sort re-ranks.
        BuildCards();
    }

    private void BuildCards()
    {
        var cards = new List<StoreCard>();
        var installedList = PluginStore.Scan();

        // Filter first, sort second: the sort modes below work on the visible
        // set so a hidden (AI) entry can never surface through a sort.
        var list = _index.Plugins.Where(e =>
        {
            if (!AiToggle.IsOn && e.AiDeveloped) return false;
            if (_filter is not null && e.Kind != _filter) return false;
            if (_category is not null && e.CategoryKey != _category) return false;
            if (_search.Length > 0 && !Matches(e)) return false;
            return true;
        }).ToList();

        // 0 = index order; 1 = starred first, busier installs as a tiebreak;
        // 2 = install count. All counters are per-machine (see AppSettings).
        switch (AppSettings.StoreSort)
        {
            case 1:
                list = list
                    .OrderByDescending(e => AppSettings.IsStarred(e.Id) ? 1 : 0)
                    .ThenByDescending(e => AppSettings.InstallCount(e.Id))
                    .ToList();
                break;
            case 2:
                list = list
                    .OrderByDescending(e => AppSettings.InstallCount(e.Id))
                    .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                break;
        }

        foreach (var e in list)
        {
            var local = installedList.FirstOrDefault(
                p => string.Equals(p.Id, e.Id, StringComparison.OrdinalIgnoreCase));
            var installed = local is not null;
            var updatable = installed && e.NewerThan(local!.Version);
            var iconPath = PluginRepository.CacheFile(e, e.Icon);

            // Card status is a plain native WinUI button (accent styling comes
            // from the theme itself) — no custom badge colors anymore.
            string statusLine;
            if (updatable)
                statusLine = T("Plug_UpdateBadge") + " → v" + e.Version;
            else
                statusLine = installed ? T("Plug_Installed") : T("Plug_Install");

            var installs = AppSettings.InstallCount(e.Id);
            var starred = AppSettings.IsStarred(e.Id);
            var tile = TileColors(e.Id);

            cards.Add(new StoreCard
            {
                Entry = e,
                Name = e.Name,
                AuthorLine = e.Author,
                VersionLine = "v" + e.Version,
                StatusText = updatable ? T("Plug_UpdateBadge")
                    : installed ? T("Plug_Installed") : "",
                StatusVisibility = installed ? Visibility.Visible : Visibility.Collapsed,
                StatusBg = updatable
                    ? Res("AccentSoft", ARGB(0x33, 0x4C, 0xC2, 0xA0))
                    : new SolidColorBrush(ARGB(0x1A, 0x80, 0x80, 0x80)),
                StatusFg = updatable
                    ? Res("Accent", ARGB(0xFF, 0x4C, 0xC2, 0xA0))
                    : Res("Muted", ARGB(0xFF, 0x8A, 0x8A, 0x8A)),
                CardC1 = tile.A,
                CardC2 = tile.B,
                Description = e.Description,
                Tags = string.Join(" · ", e.Tags.Take(3)),
                StatusLine = statusLine,
                KindLabel = T(e.KindKey),
                CategoryLabel = T(e.CategoryLocKey),
                AiBadgeVisibility = e.AiDeveloped ? Visibility.Visible : Visibility.Collapsed,
                StarGlyph = starred ? "\uE735" : "\uE734",
                StarTip = starred ? T("Plug_StarRemove") : T("Plug_StarAdd"),
                StarBrush = StarBrushFor(starred),
                StarBg = new SolidColorBrush(starred
                    ? Windows.UI.Color.FromArgb(0x2E, 0xEA, 0xC5, 0x4F)
                    : Windows.UI.Color.FromArgb(0, 0, 0, 0)),
                InstallLine = installs > 0 ? string.Format(T("Plug_Installs"), installs) : "",
                InstallVisibility = installs > 0 ? Visibility.Visible : Visibility.Collapsed,
                KindBrush = BrushFor(e.Kind),
                Icon = Bitmap(iconPath),
                HeaderBlur = BlurredHeader(iconPath),
                // Posters are no longer loaded per-card: only the 256px icon is
                // needed by the new tile. Screenshots are still loaded on-demand
                // in the detail sheet, so dropping this removes ~46 full-size
                // decodes from every filter/refresh rebuild.
            });
        }
        // "For you" shelf: starred first, then the rest, capped at 12 so the
        // row stays scannable. Compact template ignores the poster anyway.
        var reco = cards
            .OrderByDescending(c => AppSettings.IsStarred(c.Entry.Id))
            .Take(12)
            .ToList();
        RecoGrid.ItemsSource = reco;
        RecoShelf.Visibility = reco.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        // Category shelves: group the same cards by their category key. The
        // five keys are closed (index.json normalises anything else to
        // "other"), so each maps to one named GridView. A shelf with no
        // matching card is hidden entirely instead of showing an empty row.
        var groups = cards
            .Where(c => !string.IsNullOrEmpty(c.Entry.CategoryKey))
            .GroupBy(c => c.Entry.CategoryKey!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        BindShelf(SecurityGrid, SecurityShelf, groups, "security");
        BindShelf(ToolGrid, ToolShelf, groups, "tool");
        BindShelf(AppearanceGrid, AppearanceShelf, groups, "appearance");
        BindShelf(ReportGrid, ReportShelf, groups, "report");
        BindShelf(OtherGrid, OtherShelf, groups, "other");

        CountText.Text = string.Format(T("Plug_StoreCount"), cards.Count);
        EmptyText.Visibility = cards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        // Result view reuses the same filtered/sorted set, flat. A category
        // page (opened by "更多 ›") is titled with the localised category name;
        // a text search keeps the quoted-query title.
        SearchGrid.ItemsSource = cards;
        SearchResultTitle.Text = _category is not null
            ? T("Plug_Cat_" + char.ToUpperInvariant(_category[0]) + _category[1..])
              + "  (" + cards.Count + ")"
            : string.IsNullOrEmpty(_search)
                ? T("Plug_All") + "  (" + cards.Count + ")"
                : "\"" + _search + "\"  (" + cards.Count + ")";
        SearchEmptyText.Visibility = cards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        // Header blooms are precomputed off-thread; any sidecar still missing is
        // scheduled here and back-filled with a single rebuild when it lands.
        PrepareBloomsAsync();
    }

    /// <summary>Theme-aware brush lookup with a literal fallback, so a resource
    /// rename degrades to a readable chip instead of an invisible one.</summary>
    private static Brush Res(string key, Windows.UI.Color fallback)
        => Application.Current.Resources.TryGetValue(key, out var v) && v is Brush b
            ? b
            : new SolidColorBrush(fallback);

    private static void BindShelf(
        GridView grid, StackPanel shelf,
        Dictionary<string, List<StoreCard>> groups, string key)
    {
        var has = groups.TryGetValue(key, out var list) && list.Count > 0;
        grid.ItemsSource = has ? list : new List<StoreCard>();
        shelf.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>"More" on a category shelf opens the dedicated result view for
    /// that category: the hero banner, "for you" row and all home shelves are
    /// hidden, and a flat grid shows every plugin in the category. Reuses the
    /// search view chrome (filter bar + result grid) so there is one clean,
    /// banner-free screen; the "返回" button brings the home shelves back.</summary>
    private void OnShelfMore(object sender, RoutedEventArgs e)
    {
        var key = (sender as FrameworkElement)?.Tag as string;
        if (string.IsNullOrEmpty(key)) return;
        _searchMode = true;
        _homeScroll = PageScroll.VerticalOffset;
        _category = key;
        // A category page is scoped by chip, not by text: drop any stale query
        // so the title and grid show the category, not an old search.
        _search = "";
        SearchBox.Text = "";
        BuildCategoryChips();
        BuildCards();
        SwapColumn(true, () => PageScroll.ChangeView(null, 0, null, false));
    }

    /// <summary>Search covers every user-visible field: name, author,
    /// description, tags and the raw category string.</summary>
    private bool Matches(StoreEntry e)
    {
        var q = _search;
        return e.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
               || e.Author.Contains(q, StringComparison.OrdinalIgnoreCase)
               || e.Description.Contains(q, StringComparison.OrdinalIgnoreCase)
               || e.Tags.Any(t => t.Contains(q, StringComparison.OrdinalIgnoreCase))
               || e.Category.Contains(q, StringComparison.OrdinalIgnoreCase)
               || e.Id.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    private static void StyleFilter(Button button, bool on)
    {
        try
        {
            var res = Application.Current.Resources;
            button.Style = (Style)res[on ? "AccentButtonStyle" : "DefaultButtonStyle"];
        }
        catch (Exception) { /* resource missing: the label still tells the state */ }
    }

    private void SetFilter(PluginKind? kind)
    {
        _filter = kind;
        ApplyFilterLabels();
        BuildCards();
    }

    private void OnFilterAll(object sender, RoutedEventArgs e) => SetFilter(null);
    private void OnFilterFeature(object sender, RoutedEventArgs e) => SetFilter(PluginKind.Feature);
    private void OnFilterModification(object sender, RoutedEventArgs e) => SetFilter(PluginKind.Modification);
    private void OnFilterResource(object sender, RoutedEventArgs e) => SetFilter(PluginKind.Resource);

    // ============ local install ============

    private async void OnLocalZip(object sender, RoutedEventArgs e)
        => await PickAndInstallAsync(allowZip: true, allowFolder: false);

    private async void OnLocalFolder(object sender, RoutedEventArgs e)
        => await PickAndInstallAsync(allowZip: false, allowFolder: true);

    private async Task PickAndInstallAsync(bool allowZip, bool allowFolder)
    {
        if (_busy) return;
        var shell = MainWindow.Shell;
        if (shell is null) return;

        if (allowZip)
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker,
                WinRT.Interop.WindowNative.GetWindowHandle(shell));
            picker.FileTypeFilter.Add(".zip");
            var file = await picker.PickSingleFileAsync();
            if (file is null) return;
            await InstallLocalAsync(file.Path);
        }
        else if (allowFolder)
        {
            var picker = new Windows.Storage.Pickers.FolderPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker,
                WinRT.Interop.WindowNative.GetWindowHandle(shell));
            picker.FileTypeFilter.Add("*");
            var folder = await picker.PickSingleFolderAsync();
            if (folder is null) return;
            await InstallLocalAsync(folder.Path);
        }
    }

    private async Task InstallLocalAsync(string path)
    {
        _busy = true;
        RefreshButton.IsEnabled = false;
        StatusText.Text = T("Plug_Installing");

        var (ok, message) = await PluginRepository.InstallFromPathAsync(path);
        PluginRuntime.Refresh();
        MainWindow.Shell?.ApplyPluginOverlays();

        _busy = false;
        RefreshButton.IsEnabled = true;
        StatusText.Text = ok
            ? string.Format(T("Plug_InstallOk"), message)
            : string.Format(T("Plug_InstallFail"), message);
        BuildCards();

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = T("Plug_LocalInstall"),
            Content = ok
                ? string.Format(T("Plug_InstallOk"), message)
                : string.Format(T("Plug_InstallFail"), message),
            CloseButtonText = T("Plug_DeleteNo"),
            DefaultButton = ContentDialogButton.Close,
        };
        ShellTheme.ApplyTo(dialog);
        try { await dialog.ShowAsync(); } catch (Exception) { }
        // Only after the local-install confirmation closes: two ContentDialogs
        // cannot be shown at once on the same XamlRoot.
        if (ok) MainWindow.Shell?.NotifyPluginChanged();
    }

    // ============ cards ============

    // Card hover = one translucent veil declared as the LAST child of each card
    // template, toggled from the template root's pointer handlers. Two earlier
    // attempts are worth remembering: a VisualState hover on the re-templated
    // GridViewItem never fires (ListViewBase never enters CommonStates for a
    // bare ContentPresenter), and handlers declared inside a Style's
    // ControlTemplate are silently not wired. Handlers on the DataTemplate root
    // do fire, and the veil only animates Opacity, so hovering cannot reflow the
    // card the way the old BorderThickness hover did.

    private static void SetCardVeil(object sender, double opacity)
    {
        // Card root is either a Border wrapping the layout grid (shelf card) or
        // that grid itself (compact card); the veil is tagged "veil" inside it.
        // Tagged lookup instead of an index: a later template tweak can reorder
        // children without silently pointing the hover at the wrong layer.
        Panel? host = sender switch
        {
            Border b => b.Child as Panel,
            Panel p => p,
            _ => null,
        };
        if (host is null) return;
        for (var i = host.Children.Count - 1; i >= 0; i--)
        {
            if (host.Children[i] is FrameworkElement fe && (fe.Tag as string) == "veil")
            {
                fe.Opacity = opacity;
                return;
            }
        }
    }

    private void OnCardPointerEntered(object sender, PointerRoutedEventArgs e)
        => SetCardVeil(sender, 1);

    private void OnCardPointerExited(object sender, PointerRoutedEventArgs e)
        => SetCardVeil(sender, 0);

    private async void OnRefresh(object sender, RoutedEventArgs e)
    {
        // Debounced: the current cards stay on screen while the online index
        // is re-checked, so a slow GitHub never blanks the page.
        if (_busy) return;
        RefreshButton.IsEnabled = false;
        StatusText.Text = T("Plug_Checking");
        SetBusy(true);
        var (index, online) = await PluginRepository.GetIndexAsync();
        SetBusy(false);
        RefreshButton.IsEnabled = true;
        if (!online)
        {
            StatusText.Text = T("Plug_Offline");
            return;
        }
        _index = index;
        StatusText.Text = OnlineStatusText();
        IndexStamp.Text = string.IsNullOrEmpty(index.Updated)
            ? "" : string.Format(T("Plug_Updated"), index.Updated);
        BuildCategoryChips();
        await WarmThenRebuildAsync(index);
    }

    private void OnOpenManage(object sender, RoutedEventArgs e)
        => MainWindow.Shell?.OpenTag("plugins");

    private void OnItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is StoreCard card) ShowDetail(card);
    }

    private void ShowDetail(StoreCard card)
    {
        var e = card.Entry;
        _detail = card;
        DetailName.Text = e.Name;
        DetailVersion.Text = "v" + e.Version;
        DetailAuthor.Text = T("Plug_Author") + ": " + e.Author;
        DetailKind.Text = T(e.KindKey);
        DetailKindBadge.Background = BrushFor(e.Kind);
        DetailDesc.Text = e.Description;
        DetailTags.Text = string.Join("  ·  ", e.Tags);
        DetailSize.Text = T("Plug_Size") + ": " + e.DisplaySize
                          + "    " + T("Plug_Type") + ": " + T(e.KindKey)
                          + "    " + T("Plug_Category") + ": " + T(e.CategoryLocKey);
        DetailIcon.Source = card.Icon;
        // Each bridge plugin ships a real client package for its own desktop
        // host — surface a direct download on the matching detail page only.
        var isBridgeLinkCi = string.Equals(e.Id, "com.windf.bridge-link", StringComparison.OrdinalIgnoreCase);
        var isBridgeLinkCw = string.Equals(e.Id, "com.windf.bridge-link-cw", StringComparison.OrdinalIgnoreCase);
        DownloadClassIslandLink.Visibility = isBridgeLinkCi ? Visibility.Visible : Visibility.Collapsed;
        DownloadClassWidgetLink.Visibility = isBridgeLinkCw ? Visibility.Visible : Visibility.Collapsed;
        HomeLink.Content = string.IsNullOrEmpty(e.HomepageLabel)
            ? T("Plug_OpenHomepage")
            : e.HomepageLabel + "  ↗";

        var shots = new List<BitmapImage>();
        foreach (var rel in e.Screenshots)
        {
            var image = Bitmap(PluginRepository.CacheFile(e, rel), 1200);
            if (image is not null) shots.Add(image);
        }
        ShotFlip.ItemsSource = shots;
        ShotPager.NumberOfPages = shots.Count;
        ShotPager.SelectedPageIndex = shots.Count > 0 ? 0 : -1;
        ShotPager.Visibility = shots.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        ShotFlip.Visibility = shots.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        NoShotsText.Visibility = shots.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        DetailStatus.Text = "";
        RefreshDetailStar();
        RefreshInstallButton();
        AnimateDetailOpen();
    }

    private void RefreshInstallButton()
    {
        if (_detail is null) return;
        var entry = _detail.Entry;
        var installed = PluginStore.IsInstalled(entry.Id);
        if (installed)
        {
            var local = PluginStore.Scan().FirstOrDefault(
                p => string.Equals(p.Id, entry.Id, StringComparison.OrdinalIgnoreCase));
            InstallButton.Content = local is not null && entry.NewerThan(local.Version)
                ? T("Plug_Upgrade") + " → v" + entry.Version
                : T("Plug_Reinstall");
        }
        else
        {
            InstallButton.Content = T("Plug_Install");
        }
        InstallButton.IsEnabled = !_busy;
    }
    // ============ detail sheet motion ============

    /// <summary>Size the modal veil to the whole XamlRoot (title bar + nav pane
    /// + content). A Popup floats at the topmost layer, so its child Grid has to
    /// be told the window size explicitly — unlike an in-grid child it does not
    /// stretch to its parent automatically. Keep it in sync while open so a
    /// window resize can never leave a gap at the edge.</summary>
    private void SizeDetailVeil()
    {
        if (XamlRoot is null) return;
        DetailPane.Width = XamlRoot.Size.Width;
        DetailPane.Height = XamlRoot.Size.Height;
    }

    private void OnDetailRootSizeChanged(Microsoft.UI.Xaml.XamlRoot sender,
                                         Microsoft.UI.Xaml.XamlRootChangedEventArgs args)
        => SizeDetailVeil();

    private void AnimateDetailOpen()
    {
        if (DetailPopup.IsOpen) return;
        SizeDetailVeil();
        DetailPane.Opacity = 0;
        DetailCard.RenderTransform = new CompositeTransform { ScaleX = 0.96, ScaleY = 0.96 };
        if (XamlRoot is not null) XamlRoot.Changed += OnDetailRootSizeChanged;
        DetailPopup.IsOpen = true;
        FadeTo(DetailPane, 1.0, 200);
        ScaleTo(DetailCard, 1.0, 220);
    }

    private async void CloseDetailPane()
    {
        if (!DetailPopup.IsOpen || _closing) return;
        _closing = true;
        await FadeOutAsync();
        _closing = false;
        DetailPopup.IsOpen = false;
        if (XamlRoot is not null) XamlRoot.Changed -= OnDetailRootSizeChanged;
    }

    private static void FadeTo(UIElement target, double to, int ms)
    {
        var sb = new Storyboard();
        var da = new DoubleAnimation
        {
            To = to,
            Duration = new Duration(TimeSpan.FromMilliseconds(ms)),
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(da, target);
        Storyboard.SetTargetProperty(da, "Opacity");
        sb.Children.Add(da);
        sb.Begin();
    }

    private static void ScaleTo(UIElement target, double to, int ms)
    {
        var sb = new Storyboard();
        var da = new DoubleAnimation
        {
            To = to,
            Duration = new Duration(TimeSpan.FromMilliseconds(ms)),
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(da, target);
        Storyboard.SetTargetProperty(da, "(UIElement.RenderTransform).(CompositeTransform.ScaleX)");
        sb.Children.Add(da);
        var da2 = new DoubleAnimation
        {
            To = to,
            Duration = new Duration(TimeSpan.FromMilliseconds(ms)),
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(da2, target);
        Storyboard.SetTargetProperty(da2, "(UIElement.RenderTransform).(CompositeTransform.ScaleY)");
        sb.Children.Add(da2);
        sb.Begin();
    }

    private Task FadeOutAsync()
    {
        var tcs = new TaskCompletionSource<bool>();
        var sb = new Storyboard();
        var da = new DoubleAnimation
        {
            To = 0,
            Duration = new Duration(TimeSpan.FromMilliseconds(140)),
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn },
        };
        Storyboard.SetTarget(da, DetailPane);
        Storyboard.SetTargetProperty(da, "Opacity");
        sb.Children.Add(da);
        sb.Completed += (_, _) => tcs.TrySetResult(true);
        sb.Begin();
        return tcs.Task;
    }

    private void OnBack(object sender, RoutedEventArgs e) => CloseDetailPane();

    private void OnDetailBackdrop(object sender, PointerRoutedEventArgs e)
        => CloseDetailPane();

    private void OnDetailCardPointer(object sender, PointerRoutedEventArgs e) => e.Handled = true;

    /// <summary>Esc is the page-level "back": it closes the detail sheet first,
    /// then leaves the search view. One key, no hunting for a button.</summary>
    private void OnEscInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (DetailPopup.IsOpen)
        {
            args.Handled = true;
            CloseDetailPane();
            return;
        }
        if (_searchMode)
        {
            args.Handled = true;
            OnExitSearch(this, new RoutedEventArgs());
        }
    }

    private async void OnHomepageClick(object sender, RoutedEventArgs e)
    {
        if (_detail is null || string.IsNullOrWhiteSpace(_detail.Entry.Homepage)) return;
        try { await Windows.System.Launcher.LaunchUriAsync(new Uri(_detail.Entry.Homepage)); }
        catch (Exception) { /* no browser association: leave the sheet open */ }
    }

    private static readonly HttpClient ClientPluginHttp = new() { Timeout = TimeSpan.FromSeconds(30) };

    /// <summary>
    /// Downloads a client plugin package (ClassIsland .cipx or Class Widgets 2
    /// .cwplugin) from this repository into the user's Downloads folder, then
    /// offers to open that folder. The client plugins are what actually surface
    /// SevenEndpoint status inside the respective desktop hosts.
    /// </summary>
    private async Task DownloadClientPluginAsync(string url, string fileName, string hostName, string installHint)
    {
        string message;
        bool ok = false;
        string? target = null;
        try
        {
            var bytes = await ClientPluginHttp.GetByteArrayAsync(url);
            var downloads = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var dir = Path.Combine(downloads, "Downloads");
            Directory.CreateDirectory(dir);
            target = Path.Combine(dir, fileName);
            File.WriteAllBytes(target, bytes);
            ok = true;
            message = $"已下载到：{target}\n\n{installHint}";
        }
        catch (Exception ex)
        {
            message = "下载失败：" + ex.Message;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = hostName + "端插件",
            Content = message,
            CloseButtonText = "关闭",
            PrimaryButtonText = ok ? "打开所在文件夹" : null,
            DefaultButton = ContentDialogButton.Primary,
        };
        ShellTheme.ApplyTo(dialog);
        try
        {
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && ok && target is not null)
            {
                try
                {
                    await Windows.System.Launcher.LaunchFolderPathAsync(Path.GetDirectoryName(target)!);
                }
                catch (Exception) { }
            }
        }
        catch (Exception) { }
    }

    private async void OnDownloadClassIsland(object sender, RoutedEventArgs e) =>
        await DownloadClientPluginAsync(
            "https://raw.githubusercontent.com/WinDF-NES/SevenEndpointConsole/main/plugins/com.windf.bridge-link/classisland/sevenendpoint-classisland.cipx",
            "sevenendpoint-classisland.cipx",
            "ClassIsland",
            "在 ClassIsland「设置 → 插件 → 从文件安装」中选择此 .cipx 即可。");

    private async void OnDownloadClassWidget(object sender, RoutedEventArgs e) =>
        await DownloadClientPluginAsync(
            "https://raw.githubusercontent.com/WinDF-NES/SevenEndpointConsole/main/plugins/com.windf.bridge-link-cw/classwidgets2/sevenendpoint-classwidgets2.cwplugin",
            "sevenendpoint-classwidgets2.cwplugin",
            "ClassWidget",
            "在 Class Widgets 2「插件 → 本地安装」中选择此 .cwplugin 即可（需 Class Widgets 2 API ≥ 0.6.0）。");

    private async void OnInstall(object sender, RoutedEventArgs e)
    {
        if (_detail is null || _busy) return;
        _busy = true;
        InstallButton.IsEnabled = false;
        InstallButton.Content = T("Plug_Upgrading");
        InstallProgress.Visibility = Visibility.Visible;
        RefreshButton.IsEnabled = false;
        DetailStatus.Text = "";

        var progress = new Progress<string>(file =>
        {
            DetailStatus.Text = file;
        });

        var (ok, message) = await PluginRepository.InstallAsync(_detail.Entry, progress);
        PluginRuntime.Refresh();
        MainWindow.Shell?.ApplyPluginOverlays();
        if (ok) MainWindow.Shell?.NotifyPluginChanged();

        _busy = false;
        InstallProgress.Visibility = Visibility.Collapsed;
        RefreshButton.IsEnabled = true;
        DetailStatus.Text = ok
            ? string.Format(T("Plug_InstallOk"), message)
            : string.Format(T("Plug_InstallFail"), message);
        RefreshInstallButton();
        BuildCards();
    }
}
