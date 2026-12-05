using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using NoveraScanner.Scan;

namespace NoveraScanner
{
    public partial class MainWindow : Window
    {
        private const string ConsentVersion = "2026-12-02-v1";
        private static readonly TimeSpan ScanProgressDuration = TimeSpan.FromSeconds(45);
        private static readonly Color BoxLine = Color.FromRgb(0x38, 0x38, 0x3B);
        private static readonly Color BoxFilled = Color.FromRgb(0x4A, 0x4A, 0x4F);
        private static readonly Color White = Color.FromRgb(0xF4, 0xF4, 0xF5);

        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly List<Border> _boxes = new List<Border>();
        private readonly List<Border> _rings = new List<Border>();
        private readonly List<TextBlock> _digits = new List<TextBlock>();
        private FrameworkElement _current;
        private LaunchConfig _cfg;
        private ApiClient _api;
        private string _reportJson;
        private Func<Task> _retry;
        private double _shown, _target;
        private DateTime _progressStartedAt;
        private DispatcherTimer _ticker;
        private Color _accent = White;
        private string _stage;
        private bool _scanDone;
        private bool _scanLocked;
        private bool _consentAccepted;
        private bool _screenCaptureRequested;
        private string _consentAcceptedAt;
        private byte[] _screenCaptureBytes;
        private int _screenCaptureWidth;
        private int _screenCaptureHeight;
        private string _screenCaptureAt;
        private Task _screenCaptureTask;
        private TaskCompletionSource<bool> _consentCompletion;

        public MainWindow()
        {
            InitializeComponent();
            _current = ConsentPanel;
            BuildBoxes();
            BuildSpinner();
            StartButton.RenderTransform = new ScaleTransform(); // own (unfrozen) instance so it can be animated
            Loaded += async (s, e) =>
            {
                try { await StartAsync(); }
                catch (Exception ex)
                {
                    await ShowError(Strings.T("Something went wrong"), Strings.T("The scanner hit an unexpected error. Close it and run it again.") + " (" + ex.GetType().Name + ")", null);
                }
            };
        }

        // ---------------------------------------------------------------- flow

        private async Task StartAsync()
        {
            _cfg = LaunchConfig.Load(Environment.GetCommandLineArgs().Skip(1).ToArray());
            if (_cfg == null)
            {
                await ShowError(Strings.T("Invalid download"),
                    Strings.T("This scanner wasn't downloaded correctly. Download it again from noverascanner.com with the PIN your server administrator gave you."), null);
                return;
            }
            _api = new ApiClient(_cfg);
            Strings.Lang = _cfg.Lang;
            ApplyBrand();
            ConsentTitle.Text = Strings.T("Terms of the scan");
            ConsentAccept.Content = Strings.T("Accept");
            ConsentDecline.Content = Strings.T("Decline");
            ConsentText.Text = string.Join("\n\n", new[]
            {
                Strings.T("Review these terms before the scan starts."),
                Strings.T("What the scan collects") + "\n" + Strings.T("The report includes technical Windows and FiveM scan results, process names and paths, selected file names, paths and hashes, and system traces. Some selected files are read locally to calculate a hash; file contents are not uploaded as files."),
                Strings.T("If you accept, one JPEG screenshot of your primary display is captured around 20% scan progress while the scanner window remains visible. The image may also include other private content visible on your screen."),
                Strings.T("The scan may show the Discord profile attached to this PIN and public Steam profile details for Steam IDs found by the scanner. Passwords, Discord or Steam session tokens, messages, keystrokes, camera and microphone data are not collected."),
                Strings.T("The report, including an accepted screenshot, is sent to the server team that issued this PIN and is automatically deleted after 30 days. The team may delete it sooner. Declining stops the scan and sends no scan report.")
            });
            if (!await RequestConsentAsync())
            {
                await ShowError(Strings.T("Terms of the scan"), Strings.T("No scan was started because you declined the terms."), null);
                return;
            }
            _consentAccepted = true;
            _consentAcceptedAt = Json.Iso(DateTime.UtcNow);
            await SwapTo(PinPanel);
            await FillPinAsync(_cfg.Pin);
            await Task.Delay(320);
            await PressStartAsync();
            await ScanAsync();
        }

        private Task<bool> RequestConsentAsync()
        {
            _consentCompletion = new TaskCompletionSource<bool>();
            ConsentDecline.IsEnabled = true;
            ConsentAccept.IsEnabled = true;
            return _consentCompletion.Task;
        }

        private void OnConsentAccept(object sender, RoutedEventArgs e) =>
            _consentCompletion?.TrySetResult(true);

        private void OnConsentDecline(object sender, RoutedEventArgs e) =>
            _consentCompletion?.TrySetResult(false);

        private async Task ScanAsync()
        {
            _scanLocked = true;
            _shown = _target = 0;
            _scanDone = false;
            _progressStartedAt = default;
            UpdateArc(0);
            BrandHeader.Visibility = Visibility.Collapsed;
            FooterPanel.Visibility = Visibility.Collapsed;
            ScanStars.Visibility = Visibility.Visible;
            await SwapTo(ScanPanel);
            StartTicker();

            List<Dictionary<string, object>> sigs;
            try
            {
                sigs = await WithRetry(() => _api.HelloAsync(_consentAccepted ? ConsentVersion : null), 3);
            }
            catch (ApiRejectedException ex)
            {
                var (title, message) = ex.Reason switch
                {
                    "already_completed" => ("Scan already completed", "This PIN has already been used. Ask your server administrator for a new one."),
                    "already_started" => ("Scan already running", "A scan is already running for this PIN. Check the panel before opening another copy."),
                    "invalid_token" => ("Invalid scan session", "This scanner link is no longer valid. Download the scanner again with a fresh PIN."),
                    _ => ("PIN expired", "This PIN is no longer valid. Ask your server administrator for a new one.")
                };
                await ShowError(Strings.T(title), Strings.T(message), null);
                return;
            }
            catch
            {
                await ShowError(Strings.T("Can't reach the server"), Strings.T("Check your internet connection and try again."), ScanAsync);
                return;
            }

            _progressStartedAt = DateTime.UtcNow;
            var minimum = Task.Delay(ScanProgressDuration);
            var progress = new Progress<Tuple<double, string>>(t =>
            {
                _target = Math.Max(_target, Math.Min(0.99, t.Item1));
                _stage = t.Item2;
            });
            var reporting = ReportProgressLoop();
            Dictionary<string, object> report;
            try
            {
                var set = SignatureSet.From(sigs);
                report = await Task.Run(() => new Scanner().Run(set, progress, _cts.Token));
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                report = new Dictionary<string, object>
                {
                    ["version"] = Scanner.Version, ["error"] = ex.GetType().Name + ": " + ex.Message,
                    ["system"] = new Dictionary<string, object> { ["machineName"] = Environment.MachineName, ["userName"] = Environment.UserName },
                    ["findings"] = new object[0], ["modules"] = new object[0]
                };
            }
            if (_consentAccepted)
            {
                if (!_screenCaptureRequested)
                {
                    _target = Math.Max(_target, 0.20);
                    while (!_screenCaptureRequested && !_cts.IsCancellationRequested)
                        await Task.Delay(16);
                }
                if (_screenCaptureTask != null) await _screenCaptureTask;
                report["consent"] = new Dictionary<string, object>
                {
                    ["accepted"] = true, ["version"] = ConsentVersion, ["acceptedAt"] = _consentAcceptedAt
                };
                if (_screenCaptureBytes != null)
                {
                    report["screenCaptures"] = new[]
                    {
                        new Dictionary<string, object>
                        {
                            ["mimeType"] = "image/jpeg", ["capturedAt"] = _screenCaptureAt,
                            ["width"] = _screenCaptureWidth, ["height"] = _screenCaptureHeight,
                            ["data"] = Convert.ToBase64String(_screenCaptureBytes)
                        }
                    };
                }
                else report["screenCaptureStatus"] = "unavailable";
            }
            _reportJson = Json.Serialize(report);
            _stage = Strings.T("Finalizing report…");
            _target = Math.Max(_target, 0.99);
            await minimum;

            _scanDone = true;
            _target = 1;
            _stage = Strings.T("Done");
            for (int i = 0; i < 40 && _shown < 0.999; i++) await Task.Delay(40);
            await Task.Delay(250);
            await UploadAsync();
        }

        private async Task CaptureScreenAsync()
        {
            try
            {
                // Let WPF render the 20% scan state before capturing the primary display.
                await Task.Delay(180);
                _screenCaptureBytes = ScreenCapture.CapturePrimaryDisplayJpeg(
                    1280, 1600, 58, out _screenCaptureWidth, out _screenCaptureHeight);
                if (_screenCaptureBytes != null) _screenCaptureAt = Json.Iso(DateTime.UtcNow);
            }
            catch
            {
                _screenCaptureBytes = null;
            }
        }

        private async Task UploadAsync()
        {
            // Keep the same full-width progress screen visible while the report uploads.
            var minimum = Task.Delay(1100);
            try
            {
                await WithRetry(() => _api.SendReportAsync(_reportJson), 4);
            }
            catch (ApiRejectedException ex)
            {
                var (title, message) = ex.Reason switch
                {
                    "report_already_received" => ("Scan already completed", "The scan report was already received. Open the panel to view the result."),
                    "invalid_report_signature" => ("Report verification failed", "The report could not be verified. Download a fresh scanner and try again."),
                    "not_scanning" => ("Scan state changed", "The server no longer sees this PIN as an active scan. Check the panel for a saved report."),
                    "invalid_token" => ("Invalid scan session", "This scanner session is no longer recognized. Ask your administrator for a fresh PIN."),
                    "expired" => ("Session expired", "This scan session expired before the report arrived. Ask your server administrator for a new PIN."),
                    _ => ("Couldn't complete scan", "The server rejected this report. Ask your administrator to check the panel and server logs.")
                };
                await ShowError(Strings.T(title), Strings.T(message), null);
                return;
            }
            catch
            {
                await ShowError(Strings.T("Couldn't send results"), Strings.T("Check your internet connection and try again."), UploadAsync);
                return;
            }
            await minimum;
            _ticker?.Stop();
            _scanLocked = false;
            ScanStars.Visibility = Visibility.Collapsed;
            BrandHeader.Visibility = Visibility.Visible;
            FooterPanel.Visibility = Visibility.Visible;
            await SwapTo(FinishPanel);
            await PlayCheckAsync();
        }

        private static async Task<T> WithRetry<T>(Func<Task<T>> f, int attempts)
        {
            for (int i = 1; ; i++)
            {
                try { return await f(); }
                catch (ApiRejectedException) { throw; }
                catch when (i < attempts) { await Task.Delay(1200 * i); }
            }
        }

        private static async Task WithRetry(Func<Task> f, int attempts) =>
            await WithRetry(async () => { await f(); return true; }, attempts);

        private async Task ShowError(string title, string text, Func<Task> retry)
        {
            _scanLocked = false;
            _ticker?.Stop();
            ScanStars.Visibility = Visibility.Collapsed;
            BrandHeader.Visibility = Visibility.Visible;
            FooterPanel.Visibility = Visibility.Visible;
            ErrorTitle.Text = title;
            ErrorText.Text = text;
            _retry = retry;
            RetryButton.Visibility = retry == null ? Visibility.Collapsed : Visibility.Visible;
            await SwapTo(ErrorPanel);
        }

        private async void OnRetry(object sender, RoutedEventArgs e)
        {
            var r = _retry;
            if (r == null) return;
            _retry = null;
            await r();
        }

        /// <summary>Sends the percentage and current stage to the panel every two seconds while scanning.</summary>
        private async Task ReportProgressLoop()
        {
            _scanDone = false;
            while (!_scanDone && !_cts.IsCancellationRequested)
            {
                await _api.ProgressAsync((int)Math.Round(_shown * 100), Strings.ForPanel(_stage));
                await Task.Delay(2000);
            }
        }

        // ---------------------------------------------------------------- branding

        private void ApplyBrand()
        {
            PinTitle.Text = Strings.T("Enter your PIN");
            PinSub.Text = Strings.T("6 digits, from your server administrator");
            StartButton.Content = Strings.T("Start Scan");
            ScanTitle.Text = "Scanning your system";
            var brandName = (_cfg.BrandName ?? "").Trim();
            if (brandName.Equals("Nox", StringComparison.OrdinalIgnoreCase) ||
                brandName.Equals("Nox Scanner", StringComparison.OrdinalIgnoreCase))
                brandName = "Novera Scanner";
            var scanBrand = string.IsNullOrWhiteSpace(brandName) ? "Novera Scanner" : brandName;
            ScanBrandText.Text = scanBrand;
            var scanBrandTag = (_cfg.BrandTag ?? "").Trim();
            ScanBrandTagText.Text = scanBrandTag;
            ScanBrandTagText.Visibility = scanBrandTag.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            DoneTitle.Text = Strings.T("Scan complete");
            DoneText.Text = Strings.T("You may now close this window.");
            RetryButton.Content = Strings.T("Try again");
            FooterText.Text = Strings.T("Only download this tool from noverascanner.com — other sources cannot be trusted.");
            if (!string.IsNullOrWhiteSpace(_cfg.PinTitle)) PinTitle.Text = _cfg.PinTitle;
            if (!string.IsNullOrWhiteSpace(_cfg.PinDesc)) PinSub.Text = _cfg.PinDesc;
            if (!string.IsNullOrWhiteSpace(_cfg.PinButton)) StartButton.Content = _cfg.PinButton;
            if (!string.IsNullOrWhiteSpace(_cfg.ScanTitle) && _cfg.ScanTitle != "Analyzing your system" && _cfg.ScanTitle != "Sistem analiz ediliyor" && _cfg.ScanTitle != "Scanning") ScanTitle.Text = _cfg.ScanTitle;
            if (!string.IsNullOrWhiteSpace(_cfg.DoneTitle)) DoneTitle.Text = _cfg.DoneTitle;
            if (!string.IsNullOrWhiteSpace(_cfg.DoneDesc)) DoneText.Text = _cfg.DoneDesc;
            if (!string.IsNullOrWhiteSpace(_cfg.Warning)) FooterText.Text = _cfg.Warning;

            if (!string.IsNullOrWhiteSpace(brandName))
            {
                BrandNameText.Text = brandName;
                BrandNameText.Visibility = Visibility.Visible;
            }

            if (_cfg.BrandLogo != null)
            {
                try
                {
                    var bmp = new System.Windows.Media.Imaging.BitmapImage();
                    using (var ms = new System.IO.MemoryStream(_cfg.BrandLogo))
                    {
                        bmp.BeginInit();
                        bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                        bmp.StreamSource = ms;
                        bmp.EndInit();
                    }
                    bmp.Freeze();
                    BrandLogo.Source = bmp;
                    BrandLogo.Visibility = Visibility.Visible;
                    ShieldLogo.Visibility = Visibility.Collapsed;
                }
                catch { /* keep the Novera shield */ }
            }
            if (_cfg.BackgroundImage != null)
            {
                try
                {
                    using (var ms = new System.IO.MemoryStream(_cfg.BackgroundImage))
                    {
                        var bmp = new System.Windows.Media.Imaging.BitmapImage(); bmp.BeginInit(); bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad; bmp.StreamSource = ms; bmp.EndInit(); bmp.Freeze();
                        BackgroundImage.Source = bmp; BackgroundImage.Opacity = Math.Max(0, Math.Min(1, _cfg.BackgroundOpacity));
                        if (_cfg.BackgroundBlur > 0)
                            BackgroundImage.Effect = new System.Windows.Media.Effects.BlurEffect { Radius = Math.Min(24, _cfg.BackgroundBlur), KernelType = System.Windows.Media.Effects.KernelType.Gaussian };
                    }
                }
                catch { }
            }

            if (!string.IsNullOrEmpty(_cfg.BrandColor))
            {
                try
                {
                    _accent = (Color)ColorConverter.ConvertFromString(_cfg.BrandColor);
                    double lum = 0.299 * _accent.R + 0.587 * _accent.G + 0.114 * _accent.B;
                    var on = lum > 150 ? Color.FromRgb(0x18, 0x18, 0x1A) : Colors.White;
                    var accentBrush = new SolidColorBrush(_accent);
                    StartButton.Background = accentBrush;
                    RetryButton.Background = accentBrush;
                    StartButton.Foreground = new SolidColorBrush(on);
                    RetryButton.Foreground = new SolidColorBrush(on);
                    ProgressBarFill.Background = accentBrush;
                    CheckFill.Fill = accentBrush;
                    CheckMark.Stroke = new SolidColorBrush(on);
                }
                catch { _accent = White; }
            }
        }

        // ---------------------------------------------------------------- PIN boxes

        private void BuildBoxes()
        {
            for (int i = 0; i < 6; i++)
            {
                var ring = new Border
                {
                    Margin = new Thickness(-5), CornerRadius = new CornerRadius(19), BorderThickness = new Thickness(4),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(0x70, 0x5A, 0x5A, 0x60)), Opacity = 0
                };
                var box = new Border
                {
                    CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1),
                    Background = new SolidColorBrush(Color.FromRgb(0x26, 0x26, 0x28)), BorderBrush = new SolidColorBrush(BoxLine)
                };
                var digit = new TextBlock
                {
                    FontSize = 27, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(White),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    Opacity = 0, RenderTransformOrigin = new Point(0.5, 0.5),
                    RenderTransform = new ScaleTransform(0.55, 0.55)
                };
                var cell = new Grid { Width = 56, Height = 66, Margin = new Thickness(i == 0 ? 0 : 12, 0, 0, 0) };
                cell.Children.Add(ring);
                cell.Children.Add(box);
                cell.Children.Add(digit);
                Boxes.Children.Add(cell);
                _rings.Add(ring);
                _boxes.Add(box);
                _digits.Add(digit);
            }
        }

        /// <summary>Types the PIN into the six boxes in front of the player, about two seconds in total.</summary>
        private async Task FillPinAsync(string pin)
        {
            for (int i = 0; i < 6; i++)
            {
                SetBoxFocus(i, true);
                await Task.Delay(120);
                var d = _digits[i];
                d.Text = pin[i].ToString();
                Anim(d, OpacityProperty, 1, 150);
                var s = (ScaleTransform)d.RenderTransform;
                var ease = new BackEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut };
                Anim(s, ScaleTransform.ScaleXProperty, 1, 240, ease);
                Anim(s, ScaleTransform.ScaleYProperty, 1, 240, ease);
                await Task.Delay(185);
                SetBoxFocus(i, false);
            }
        }

        private void SetBoxFocus(int i, bool on)
        {
            Anim(_rings[i], OpacityProperty, on ? 1 : 0, on ? 110 : 160);
            _boxes[i].BorderThickness = new Thickness(on ? 2 : 1);
            var brush = (SolidColorBrush)_boxes[i].BorderBrush;
            brush.BeginAnimation(SolidColorBrush.ColorProperty,
                new ColorAnimation(on ? _accent : BoxFilled, TimeSpan.FromMilliseconds(on ? 110 : 200)));
        }

        private async Task PressStartAsync()
        {
            var s = (ScaleTransform)StartButton.RenderTransform;
            Anim(s, ScaleTransform.ScaleXProperty, 0.965, 90);
            await Anim(s, ScaleTransform.ScaleYProperty, 0.965, 90);
            Anim(s, ScaleTransform.ScaleXProperty, 1, 160);
            await Anim(s, ScaleTransform.ScaleYProperty, 1, 160);
            await Task.Delay(120);
        }

        // ---------------------------------------------------------------- progress ring

        private void StartTicker()
        {
            if (_ticker == null)
            {
                _ticker = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
                _ticker.Tick += (s, e) =>
                {
                    var elapsed = _progressStartedAt == default ? 0 :
                        Math.Max(0, (DateTime.UtcNow - _progressStartedAt).TotalSeconds);
                    var timedProgress = Math.Min(1, elapsed / ScanProgressDuration.TotalSeconds);
                    var next = Math.Min(_target, timedProgress);
                    if (next > _shown)
                    {
                        _shown = next;
                        UpdateArc(_shown);
                    }

                    if (_consentAccepted && !_screenCaptureRequested && _target >= 0.20 && _shown >= 0.20)
                    {
                        _screenCaptureRequested = true;
                        _screenCaptureTask = CaptureScreenAsync();
                    }
                };
            }
            _ticker.Start();
        }

        private void UpdateArc(double p)
        {
            ProgressPercent.Text = ((int)Math.Round(p * 100)) + "%";
            ProgressBarFill.Width = ProgressTrack.ActualWidth * Math.Max(0, Math.Min(1, p));
        }

        // ---------------------------------------------------------------- loading spinner & check

        private void BuildSpinner()
        {
            for (int i = 0; i < 8; i++)
            {
                double a = i * Math.PI / 4;
                var dot = new Ellipse { Width = 5, Height = 5, Fill = new SolidColorBrush(White), Opacity = 0.2 + 0.8 * i / 7.0 };
                Canvas.SetLeft(dot, 15 + 11 * Math.Sin(a) - 2.5);
                Canvas.SetTop(dot, 15 - 11 * Math.Cos(a) - 2.5);
                Spinner.Children.Add(dot);
            }
            var rot = (RotateTransform)Spinner.RenderTransform;
            rot.BeginAnimation(RotateTransform.AngleProperty,
                new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.1)) { RepeatBehavior = RepeatBehavior.Forever });
        }

        private async Task PlayCheckAsync()
        {
            var s = (ScaleTransform)CheckBadge.RenderTransform;
            var ease = new BackEase { Amplitude = 0.45, EasingMode = EasingMode.EaseOut };
            Anim(s, ScaleTransform.ScaleXProperty, 1, 380, ease);
            Anim(s, ScaleTransform.ScaleYProperty, 1, 380, ease);
            await Task.Delay(140);
            await Anim(CheckMark, Shape.StrokeDashOffsetProperty, 0, 360);
            // Keep the completion state visible briefly, then close without
            // requiring the player to interact with the scanner window.
            await Task.Delay(3000);
            if (IsVisible) Close();
        }

        // ---------------------------------------------------------------- transitions & helpers

        private async Task SwapTo(FrameworkElement next)
        {
            if (_current == next) return;
            var prev = _current;
            _current = next;
            BackgroundImage.Visibility = next == ScanPanel ? Visibility.Visible : Visibility.Collapsed;
            CardBox.Visibility = (next == PinPanel || next == FinishPanel) ? Visibility.Visible : Visibility.Collapsed;
            if (prev != null)
            {
                Anim(prev.RenderTransform, TranslateTransform.YProperty, -8, 180);
                await Anim(prev, OpacityProperty, 0, 180);
                prev.Visibility = Visibility.Collapsed;
            }
            var t = (TranslateTransform)next.RenderTransform;
            t.Y = 10;
            next.Opacity = 0;
            next.Visibility = Visibility.Visible;
            Anim(t, TranslateTransform.YProperty, 0, 300);
            await Anim(next, OpacityProperty, 1, 260);
        }

        private static Task Anim(IAnimatable target, DependencyProperty dp, double to, int ms, IEasingFunction ease = null)
        {
            var tcs = new TaskCompletionSource<bool>();
            var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease ?? new CubicEase { EasingMode = EasingMode.EaseOut } };
            a.Completed += (s, e) => tcs.TrySetResult(true);
            target.BeginAnimation(dp, a);
            return tcs.Task;
        }

        private void OnDrag(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed) { try { DragMove(); } catch { } }
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (_scanLocked)
            {
                e.Cancel = true;
                return;
            }
            base.OnClosing(e);
        }

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);
            _api?.Dispose();
            Environment.Exit(0); // stop any background scan work immediately
        }
    }
}
