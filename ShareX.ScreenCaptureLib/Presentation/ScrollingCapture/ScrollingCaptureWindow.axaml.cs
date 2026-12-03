#region License Information (GPL v3)

/*
    ShareX - A program that allows you to take screenshots and share any file type
    Copyright (c) 2007-2026 ShareX Team

    This program is free software; you can redistribute it and/or
    modify it under the terms of the GNU General Public License
    as published by the Free Software Foundation; either version 2
    of the License, or (at your option) any later version.

    This program is distributed in the hope that it will be useful,
    but WITHOUT ANY WARRANTY; without even the implied warranty of
    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
    GNU General Public License for more details.

    You should have received a copy of the GNU General Public License
    along with this program; if not, write to the Free Software
    Foundation, Inc., 51 Franklin Street, Fifth Floor, Boston, MA  02110-1301, USA.

    Optionally you can also view the license at <http://www.gnu.org/licenses/>.
*/

#endregion License Information (GPL v3)

#nullable enable

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using ShareX.AvaloniaUI.Theming;
using ShareX.HelpersLib;
using ShareX.Icons;
using System;
using System.IO;
using System.Threading.Tasks;
using AvaloniaBitmap = Avalonia.Media.Imaging.Bitmap;
using DrawingBitmap = SkiaSharp.SKBitmap;
using ImageFormat = SkiaSharp.SKEncodedImageFormat;

namespace ShareX.ScreenCaptureLib;

public partial class ScrollingCaptureWindow : Window
{
    private static readonly Cursor PanCursor = new(StandardCursorType.SizeAll);

    private readonly ScrollingCaptureService _service;
    private readonly Action<DrawingBitmap>? _uploadRequested;
    private readonly Action? _playNotificationSound;
    private AvaloniaBitmap? _previewBitmap;
    private KeyboardHook? _captureKeyboardHook;
    private bool _captureOperation;
    private bool _closeRequested;
    private bool _isClosed;
    private bool _isPanning;
    private Point _panStart;
    private Vector _panStartOffset;

    public ScrollingCaptureWindow()
        : this(new ScrollingCaptureOptions(), ScrollingCaptureDirection.Vertical, null, null, null)
    {
    }

    public ScrollingCaptureWindow(
        ScrollingCaptureOptions options,
        ScrollingCaptureDirection direction,
        Action<DrawingBitmap>? uploadRequested,
        Action? playNotificationSound,
        RegionCaptureOptions? regionCaptureOptions)
    {
        Direction = direction;
        _service = new ScrollingCaptureService(options, direction, regionCaptureOptions);
        _uploadRequested = uploadRequested;
        _playNotificationSound = playNotificationSound;

        InitializeComponent();
        RequestedThemeVariant = ThemeManager.GetCurrentTheme();
        ScrollMethodInput.ItemsSource = Helpers.GetLocalizedEnumDescriptions<ScrollMethod>();
        if (direction == ScrollingCaptureDirection.Horizontal)
        {
            AutoScrollTopInput.Content = Localization.Strings.ResourceManager.GetString(
                "ScrollingCaptureWindow_Automatically_scroll_to_left");
            ScrollMethodInput.IsEnabled = false;
        }
        WindowState = Avalonia.Controls.WindowState.Minimized;

        Opened += OnOpened;
        Activated += OnActivated;
        Closing += OnClosing;
        Closed += OnClosed;
    }

    public ScrollingCaptureDirection Direction { get; }

    public async Task StartStopAsync()
    {
        if (_service.IsCapturing)
        {
            StatusText.Text = Localization.Strings.ScrollingCaptureWindow_Stopping_capture;
            _service.StopCapture();
            return;
        }

        if (!_captureOperation)
        {
            await SelectWindowAsync();
        }
    }

    private async void OnOpened(object? sender, EventArgs e)
    {
        Opened -= OnOpened;
        await StartStopAsync();
    }

    private void OnActivated(object? sender, EventArgs e)
    {
        if (_service.IsCapturing)
        {
            StatusText.Text = Localization.Strings.ScrollingCaptureWindow_Stopping_capture;
            _service.StopCapture();
        }
    }

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_service.IsCapturing)
        {
            _closeRequested = true;
            _service.StopCapture();
            e.Cancel = true;
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _isClosed = true;
        StopCaptureKeyboardHook();
        _previewBitmap?.Dispose();
        _service.Dispose();
    }

    private async Task SelectWindowAsync()
    {
        _captureOperation = true;
        OptionsOverlay.IsVisible = false;
        WindowState = Avalonia.Controls.WindowState.Minimized;

        try
        {
            await Task.Delay(250);

            if (await _service.SelectWindowAsync())
            {
                await CaptureSelectedWindowAsync();
            }
            else
            {
                StatusText.Text = Localization.Strings.ScrollingCaptureWindow_Selection_cancelled;
                RestoreAndActivate();
            }
        }
        catch (Exception ex)
        {
            DebugHelper.WriteException(ex);
            SetStatus(ScrollingCaptureStatus.Failed);
            StatusText.Text = ex.Message;
            RestoreAndActivate();
            ex.ShowError();
        }
        finally
        {
            _captureOperation = false;
        }
    }

    private async Task CaptureSelectedWindowAsync()
    {
        SetCaptureControlsEnabled(false);
        ResultSizeText.Text = string.Empty;
        ResetPreview();
        StatusText.Text = Localization.Strings.ScrollingCaptureWindow_Capturing;
        StatusIcon.Icon = AppIcons.Loading;
        StatusIcon.Foreground = Brushes.DodgerBlue;

        ScrollingCaptureStatus status = ScrollingCaptureStatus.Failed;

        try
        {
            StartCaptureKeyboardHook();
            status = await _service.StartCaptureAsync();
            SetStatus(status);
            _playNotificationSound?.Invoke();
        }
        catch (Exception ex)
        {
            DebugHelper.WriteException(ex);
            SetStatus(ScrollingCaptureStatus.Failed);
            StatusText.Text = ex.Message;
            ex.ShowError();
        }
        finally
        {
            StopCaptureKeyboardHook();
            SetCaptureControlsEnabled(true);

            if (ScrollingCaptureResultHandling.ShouldShowPreview(_service.Options, _service.Result != null, status))
            {
                LoadImage(_service.Result);
                RestoreAndActivate();
            }
        }

        if (ScrollingCaptureResultHandling.ShouldAutoUpload(_service.Options, _service.Result != null, status))
        {
            UploadResult();
            Close();
            return;
        }

        if (_closeRequested)
        {
            Close();
        }
    }

    private void StartCaptureKeyboardHook()
    {
        StopCaptureKeyboardHook();
        _captureKeyboardHook = new KeyboardHook();
        _captureKeyboardHook.KeyDown += CaptureKeyboardHook_KeyDown;
    }

    private void CaptureKeyboardHook_KeyDown(object? sender, System.Windows.Forms.KeyEventArgs e)
    {
        if (ScrollingCaptureStopKey.ShouldStop(e.KeyCode, _service.IsCapturing))
        {
            _service.StopCapture();
            e.Handled = true;
            e.SuppressKeyPress = true;
        }
    }

    private void StopCaptureKeyboardHook()
    {
        if (_captureKeyboardHook != null)
        {
            _captureKeyboardHook.KeyDown -= CaptureKeyboardHook_KeyDown;
            _captureKeyboardHook.Dispose();
            _captureKeyboardHook = null;
        }
    }

    private void SetCaptureControlsEnabled(bool enabled)
    {
        CaptureButton.IsEnabled = enabled;
        OptionsButton.IsEnabled = enabled;
        UploadButton.IsEnabled = enabled && _service.Result != null;
        CopyButton.IsEnabled = enabled && _service.Result != null;
    }

    private void SetStatus(ScrollingCaptureStatus status)
    {
        switch (status)
        {
            case ScrollingCaptureStatus.Failed:
                StatusIcon.Icon = AppIcons.CircleX;
                StatusIcon.Foreground = Brushes.IndianRed;
                StatusText.Text = Localization.Strings.ScrollingCaptureWindow_Capture_failed;
                break;
            case ScrollingCaptureStatus.PartiallySuccessful:
                StatusIcon.Icon = AppIcons.Warning;
                StatusIcon.Foreground = Brushes.Goldenrod;
                StatusText.Text = Localization.Strings.ScrollingCaptureWindow_Capture_partially_successful;
                break;
            case ScrollingCaptureStatus.Successful:
                StatusIcon.Icon = AppIcons.CircleCheck;
                StatusIcon.Foreground = Brushes.MediumSeaGreen;
                StatusText.Text = Localization.Strings.ScrollingCaptureWindow_Capture_successful;
                break;
            case ScrollingCaptureStatus.NotScrolled:
                StatusIcon.Icon = AppIcons.Warning;
                StatusIcon.Foreground = Brushes.Goldenrod;
                StatusText.Text = Localization.Strings.ScrollingCaptureWindow_No_scroll_movement;
                break;
        }
    }

    private void LoadImage(DrawingBitmap? bitmap)
    {
        if (bitmap == null)
        {
            return;
        }

        using MemoryStream stream = new();
        bitmap.Save(stream, ImageFormat.Png);
        stream.Position = 0;

        AvaloniaBitmap preview = new(stream);
        _previewBitmap?.Dispose();
        _previewBitmap = preview;
        PreviewImage.Source = preview;
        PreviewScrollViewer.Offset = default;
        EmptyState.IsVisible = false;
        ResultSizeText.Text = $"{bitmap.Width}x{bitmap.Height}";
        UploadButton.IsEnabled = true;
        CopyButton.IsEnabled = true;
    }

    private void ResetPreview()
    {
        PreviewImage.Source = null;
        _previewBitmap?.Dispose();
        _previewBitmap = null;
        EmptyState.IsVisible = true;
        UploadButton.IsEnabled = false;
        CopyButton.IsEnabled = false;
    }

    private void RestoreAndActivate()
    {
        if (_isClosed)
        {
            return;
        }

        WindowState = Avalonia.Controls.WindowState.Normal;

        if (!IsVisible)
        {
            Show();
        }

        Activate();
    }

    private void UploadResult()
    {
        if (_service.Result != null)
        {
            _uploadRequested?.Invoke((DrawingBitmap)_service.Result.Copy());
        }
    }

    private void CopyResult()
    {
        if (_service.Result != null)
        {
            ClipboardHelpers.CopyImage(_service.Result);
        }
    }

    private async void OnCaptureClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => await StartStopAsync();

    private void OnUploadClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => UploadResult();

    private void OnCopyClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => CopyResult();

    private void OnHelpClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => URLHelpers.OpenURL(Links.DocsScrollingScreenshot);

    private void OnOptionsClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        LoadOptions();
        OptionsOverlay.IsVisible = true;
    }

    private void OnCancelOptionsClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        OptionsOverlay.IsVisible = false;
    }

    private void OnSaveOptionsClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        ScrollingCaptureOptions options = _service.Options;
        options.StartDelay = Value(StartDelayInput);
        options.AutoScrollTop = AutoScrollTopInput.IsChecked == true;
        options.ScrollDelay = Value(ScrollDelayInput);
        options.ScrollMethod = (ScrollMethod)Math.Max(0, ScrollMethodInput.SelectedIndex);
        options.ScrollAmount = Value(ScrollAmountInput);
        options.AutoUpload = AutoUploadInput.IsChecked == true;
        options.ShowRegion = ShowRegionInput.IsChecked == true;
        options.AutoIgnoreBottomEdge = AutoIgnoreBottomEdgeInput.IsChecked == true;
        OptionsOverlay.IsVisible = false;
    }

    private void LoadOptions()
    {
        ScrollingCaptureOptions options = _service.Options;
        StartDelayInput.Value = options.StartDelay;
        AutoScrollTopInput.IsChecked = options.AutoScrollTop;
        ScrollDelayInput.Value = options.ScrollDelay;
        ScrollMethodInput.SelectedIndex = (int)options.ScrollMethod;
        ScrollAmountInput.Value = options.ScrollAmount;
        AutoUploadInput.IsChecked = options.AutoUpload;
        ShowRegionInput.IsChecked = options.ShowRegion;
        AutoIgnoreBottomEdgeInput.IsChecked = options.AutoIgnoreBottomEdge;
        UpdateScrollAmountVisibility();
    }

    private void OnScrollMethodChanged(object? sender, SelectionChangedEventArgs e) => UpdateScrollAmountVisibility();

    private void UpdateScrollAmountVisibility()
    {
        bool isVisible = (ScrollMethod)ScrollMethodInput.SelectedIndex != ScrollMethod.PageDown;
        ScrollAmountLabel.IsVisible = isVisible;
        ScrollAmountInput.IsVisible = isVisible;
        ScrollAmountHint.IsVisible = isVisible;
    }

    private static int Value(NumericUpDown input) => (int)(input.Value ?? 0);

    private void OnPreviewPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (PreviewImage.Source == null || !e.GetCurrentPoint(PreviewImage).Properties.IsLeftButtonPressed)
        {
            return;
        }

        _isPanning = true;
        _panStart = e.GetPosition(PreviewScrollViewer);
        _panStartOffset = PreviewScrollViewer.Offset;
        PreviewImage.Cursor = PanCursor;
        e.Pointer.Capture(PreviewImage);
        e.Handled = true;
    }

    private void OnPreviewPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isPanning || e.Pointer.Captured != PreviewImage)
        {
            return;
        }

        Point position = e.GetPosition(PreviewScrollViewer);
        Vector delta = position - _panStart;
        PreviewScrollViewer.Offset = new Vector(
            _panStartOffset.X - delta.X,
            _panStartOffset.Y - delta.Y);
        e.Handled = true;
    }

    private void OnPreviewPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.Pointer.Captured == PreviewImage)
        {
            e.Pointer.Capture(null);
        }

        EndPanning();
    }

    private void OnPreviewPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e) => EndPanning();

    private void EndPanning()
    {
        _isPanning = false;
        PreviewImage.Cursor = null;
    }
}
