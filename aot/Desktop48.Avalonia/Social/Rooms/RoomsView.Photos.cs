using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Desktop48.Social;

public partial class RoomsView
{
    private const int PreviewWidth = 1440;
    private const double MinimumZoom = .25, MaximumZoom = 8;
    private ChatMessage[] photos = [];
    private int position, quarterTurns;
    private string photoSource = "";
    private double photoZoom = 1;
    private Vector photoPan, panLimit;
    private MatrixTransform? photoTransform;
    private DispatcherTimer? photoWait;
    private IPointer? photoPointer;
    private Point lastPhotoPoint;
    private Control? returnFocus;
    private static Cursor? panCursor;

    private void ShowImage(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Left ||
            sender is not AlbumTile { DataContext: RoomLine { Message: var row }, Child:Image image } || !row.IsPhoto) return;
        if (image.Source == null) SetImage(image,row.Picture,150);
        OpenChatPhoto(row,true);
        e.Handled = true;
    }

    private void OpenChatPhoto(ChatMessage row,bool album=false)
    {
        // Gallery tiles run from newest to oldest. Chat follows the message order.
        var items = (album ? AlbumPhotos().Reverse() : messages.Select(x => x.Message).Where(x => x.IsPhoto)).ToArray();
        OpenPhotos(items, Array.IndexOf(items, row), album ? Ui.L("房间相册") :
            direct ? Ui.L("私信记录") : Appearance.English ? "Room chat" : "房间消息");
    }

    private void PrepareViewer()
    {
        if (photoTransform != null) return;
        LargePhoto.RenderTransform = photoTransform = new MatrixTransform();
        PhotoViewport.SizeChanged += (_, _) => ArrangePhoto();
        LargePhoto.PropertyChanged += (_, e) =>
        {
            if (e.Property == Image.SourceProperty && LargePhoto.Source != null) PhotoLoaded();
            if (e.Property == RoomPhoto.FailureProperty && LargePhoto.Source == null && PhotoPanel.IsVisible &&
                LargePhoto.Failure is { Length: > 0 } reason)
            {
                photoWait?.Stop();
                PhotoLoadingText.Text = reason;
                RetryPhotoButton.IsVisible = true;
            }
        };
        PhotoPanel.AddHandler(KeyDownEvent, PhotoKey, RoutingStrategies.Tunnel);
        photoWait = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        photoWait.Tick += (_, _) =>
        {
            photoWait.Stop();
            if (!PhotoPanel.IsVisible || LargePhoto.Source != null) return;
            PhotoLoadingText.Text = Appearance.English ? "Image still unavailable" : "暂时无法显示图片";
            RetryPhotoButton.IsVisible = true;
        };
        bool en = Appearance.English;
        Caption.Describe(ClosePhotoButton, Ui.L("关闭") + "   Esc");
        Caption.Describe(PreviousPhotoButton, Ui.L("上一张") + "   ←");
        Caption.Describe(NextPhotoButton, Ui.L("下一张") + "   →");
        Caption.Describe(PhotoLess, en ? "Zoom out   −" : "缩小   −");
        Caption.Describe(PhotoMore, en ? "Zoom in   +" : "放大   +");
        Caption.Describe(PhotoFitButton, en ? "Fit to window   0" : "适应窗口   0");
        Caption.Describe(RememberDirection,en ? "Save or reset this message’s viewing angle on this device" : "在本机记住或恢复这条消息的图片方向，保留原图");
        Caption.Describe(PhotoRotateButton, en ? "Rotate clockwise   R" : "顺时针旋转   R");
        Caption.Describe(SavePhotoButton, en ? "Save original   Ctrl+S" : "保存原图   Ctrl+S");
        PhotoHint.Text = en ? "Scroll to zoom · Drag to pan" : "滚轮缩放  ·  拖动查看";
        ToolTip.SetTip(PhotoPercent, en ? "100% fits the window" : "100% 为适应窗口大小");
        AutomationProperties.SetLiveSetting(PhotoSaveStatus, AutomationLiveSetting.Polite);
    }

    private void OpenPhotos(ChatMessage[] items, int index, string source)
    {
        if ((uint)index >= (uint)items.Length || PhotoPanel.IsVisible) return;
        PrepareViewer();
        photos = items;
        position = index;
        photoSource = source;
        returnFocus = IsKeyboardFocusWithin ? TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control : null;
        Thread.IsEnabled = Sidebar.IsEnabled = false;
        PhotoPanel.IsVisible = true;
        PreviousPhotoButton.IsVisible = NextPhotoButton.IsVisible = photos.Length > 1;
        PhotoCount.Text = photos.Length.ToString();
        MovePhoto(0);
        ClosePhotoButton.Focus();
    }

    private void NextPhoto(object? sender, RoutedEventArgs e) => MovePhoto(1);
    private void PreviousPhoto(object? sender, RoutedEventArgs e) => MovePhoto(-1);
    private void ClosePhoto(object? sender, RoutedEventArgs e) => HidePhoto();
    private void RetryPhoto(object? sender, RoutedEventArgs e) => MovePhoto(0);
    private void ZoomOutPhoto(object? sender, RoutedEventArgs e) => ZoomAt(photoZoom / 1.25);
    private void ZoomInPhoto(object? sender, RoutedEventArgs e) => ZoomAt(photoZoom * 1.25);
    private void FitPhoto(object? sender, RoutedEventArgs e) => ResetPhoto();
    private void RotatePhoto(object? sender, RoutedEventArgs e) => TurnPhoto();

    private bool savingDirection;
    private void UpdateDirectionButton()
    {
        int saved = photos.Length > 0 ? PhotoDirections.Get(photos[position]) : 0;
        bool restore = saved != 0 && (saved == quarterTurns || quarterTurns == 0);
        RememberDirection.Content = restore ? (Appearance.English ? "Reset angle" : "恢复方向")
            : (Appearance.English ? "Remember angle" : "记住方向");
        RememberDirection.IsEnabled = !savingDirection && LargePhoto.Source != null && (restore || saved != quarterTurns);
    }

    private async void RememberPhotoDirection(object? sender,RoutedEventArgs e)
    {
        if (savingDirection || photos.Length == 0 || LargePhoto.Source == null) return;
        var current = photos[position];
        int angle = quarterTurns;
        int target = angle == PhotoDirections.Get(current) ? 0 : angle;
        savingDirection = true;
        UpdateDirectionButton();
        bool ok = await PhotoDirections.Set(current,target);
        savingDirection = false;
        if (ok)
            foreach (var tile in this.GetVisualDescendants().OfType<PhotoTile>()) tile.RefreshDirection();
        if (photos.Length > 0 && photos[position] == current && quarterTurns == angle)
        {
            if (ok) { quarterTurns = target; ResetPhoto(); }
            PhotoSaveStatus.Text = !ok ? (Appearance.English ? "Could not save angle" : "方向保存失败")
                : target == 0 ? (Appearance.English ? "Angle reset" : "已恢复方向")
                : (Appearance.English ? "Angle saved" : "已记住方向");
        }
        UpdateDirectionButton();
    }

    private void MovePhoto(int direction)
    {
        if (photos.Length == 0 || photos.Length == 1 && direction != 0) return;
        position = (position + direction + photos.Length) % photos.Length;
        var photo = photos[position];
        PhotoIndex.Text = (position + 1).ToString();
        PhotoTitle.Text = Fallback(photo.Sender);
        PhotoOrigin.Text = photo.TimeLabel.Length > 0 ? photoSource + "  ·  " + photo.TimeLabel : photoSource;
        PhotoSaveStatus.Text = "";
        PhotoLoadingText.Text = Appearance.English ? "Loading photo…" : "正在加载图片…";
        PhotoLoading.IsVisible = true;
        RetryPhotoButton.IsVisible = false;
        PhotoLess.IsEnabled = PhotoMore.IsEnabled = PhotoFitButton.IsEnabled = PhotoRotateButton.IsEnabled = false;
        PhotoPercent.Text = "—";
        photoWait!.Stop();
        quarterTurns = PhotoDirections.Get(photo);
        SetImage(LargePhoto, null, PreviewWidth);
        ResetPhoto();
        UpdateDirectionButton();
        photoWait.Start();
        if (Sample) SetImage(LargePhoto, photo.Picture, PreviewWidth);
        else Images.PreviewPhoto(LargePhoto,photo.Picture,PreviewWidth);
    }

    private void PhotoLoaded()
    {
        photoWait?.Stop();
        if (!PhotoPanel.IsVisible) return;
        if (RetryPhotoButton.IsFocused) ClosePhotoButton.Focus();
        PhotoLoading.IsVisible = false;
        PhotoRotateButton.IsEnabled = PhotoFitButton.IsEnabled = true;
        UpdateDirectionButton();
        ArrangePhoto();
    }

    private void HidePhoto()
    {
        if (!PhotoPanel.IsVisible) return;
        bool restore = mounted && PhotoPanel.IsKeyboardFocusWithin;
        photoWait?.Stop();
        PhotoPanel.IsVisible = false;
        Thread.IsEnabled = Sidebar.IsEnabled = true;
        photos = [];
        position = quarterTurns = 0;
        PhotoTitle.Text = PhotoOrigin.Text = PhotoSaveStatus.Text = PhotoIndex.Text = PhotoCount.Text = photoSource = "";
        // Images owns the bitmap. Detach the reader to cancel pending loads and release its cache pin.
        SetImage(LargePhoto, null, PreviewWidth);
        ResetPhoto();
        if (restore && returnFocus?.Focus() != true) People.Focus();
        returnFocus = null;
    }

    private void TurnPhoto()
    {
        if (LargePhoto.Source == null) return;
        quarterTurns = (quarterTurns + 1) % 4;
        PhotoSaveStatus.Text = "";
        UpdateDirectionButton();
        ResetPhoto();
    }

    private void ResetPhoto()
    {
        ReleasePhotoPointer();
        photoPan = panLimit = default;
        photoZoom = 1;
        PhotoViewport.Cursor = null;
        if (photoTransform != null) photoTransform.Matrix = Matrix.Identity;
        ArrangePhoto();
    }

    private void ArrangePhoto()
    {
        var area = PhotoViewport.Bounds.Size;
        if (!PhotoPanel.IsVisible || LargePhoto.Source is not { } image ||
            area.Width <= 0 || area.Height <= 0 || image.Size.Width <= 0 || image.Size.Height <= 0) return;
        double w = image.Size.Width, h = image.Size.Height;
        bool sideways = (quarterTurns & 1) != 0;
        double rotatedWidth = sideways ? h : w, rotatedHeight = sideways ? w : h;
        double availableWidth = Math.Max(1, area.Width - (photos.Length > 1 ? 152 : 40));
        double fit = Math.Min(availableWidth / rotatedWidth, area.Height / rotatedHeight);
        LargePhoto.Width = w * fit;
        LargePhoto.Height = h * fit;
        Canvas.SetLeft(LargePhoto, (area.Width - w * fit) / 2);
        Canvas.SetTop(LargePhoto, (area.Height - h * fit) / 2);
        panLimit = new Vector(Math.Max(0, (rotatedWidth * fit * photoZoom - area.Width) / 2),
                              Math.Max(0, (rotatedHeight * fit * photoZoom - area.Height) / 2));
        PhotoViewport.Cursor = panLimit.X > 0 || panLimit.Y > 0 ? panCursor ??= new Cursor(StandardCursorType.SizeAll) : null;
        PhotoPercent.Text = $"{Math.Round(photoZoom * 100)}%";
        PhotoLess.IsEnabled = photoZoom > MinimumZoom;
        PhotoMore.IsEnabled = photoZoom < MaximumZoom;
        TransformPhoto();
    }

    private void TransformPhoto()
    {
        photoPan = new Vector(Math.Clamp(photoPan.X, -panLimit.X, panLimit.X),
                              Math.Clamp(photoPan.Y, -panLimit.Y, panLimit.Y));
        photoTransform!.Matrix = Matrix.CreateRotation(quarterTurns * Math.PI / 2) *
            Matrix.CreateScale(photoZoom, photoZoom) * Matrix.CreateTranslation(photoPan);
    }

    private void ZoomAt(double value, Point? anchor = null)
    {
        if (LargePhoto.Source == null || !double.IsFinite(value)) return;
        double zoom = Math.Clamp(value, MinimumZoom, MaximumZoom);
        var area = PhotoViewport.Bounds;
        double x = (anchor?.X ?? area.Width / 2) - area.Width / 2;
        double y = (anchor?.Y ?? area.Height / 2) - area.Height / 2;
        double change = zoom / photoZoom;
        photoPan = new Vector(x - (x - photoPan.X) * change, y - (y - photoPan.Y) * change);
        photoZoom = zoom;
        ArrangePhoto();
    }

    private void PhotoWheel(object? sender, PointerWheelEventArgs e)
    {
        ZoomAt(photoZoom * Math.Pow(1.2, Math.Clamp(e.Delta.Y, -6, 6)), e.GetPosition(PhotoViewport));
        e.Handled = true;
    }

    private void PhotoPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(PhotoViewport).Properties.IsLeftButtonPressed || photoPointer != null) return;
        lastPhotoPoint = e.GetPosition(PhotoViewport);
        if (e.ClickCount == 2)
        {
            if (photoZoom == 1) ZoomAt(2, lastPhotoPoint);
            else ResetPhoto();
        }
        else if (panLimit.X > 0 || panLimit.Y > 0)
        {
            photoPointer = e.Pointer;
            photoPointer.Capture(PhotoViewport);
        }
        e.Handled = true;
    }

    private void PhotoMoved(object? sender, PointerEventArgs e)
    {
        if (e.Pointer != photoPointer) return;
        var next = e.GetPosition(PhotoViewport);
        photoPan += new Vector(next.X - lastPhotoPoint.X, next.Y - lastPhotoPoint.Y);
        lastPhotoPoint = next;
        TransformPhoto();
        e.Handled = true;
    }

    private void PhotoReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.Pointer == photoPointer) ReleasePhotoPointer();
    }

    private void PhotoCaptureLost(object? sender, PointerCaptureLostEventArgs e) => photoPointer = null;
    private void ReleasePhotoPointer()
    {
        if (photoPointer?.Captured == PhotoViewport) photoPointer.Capture(null);
        photoPointer = null;
    }

    private void PhotoKey(object? sender, KeyEventArgs e)
    {
        if (!PhotoPanel.IsVisible || e.KeyModifiers.HasFlag(KeyModifiers.Alt)) return;
        switch (e.Key)
        {
            case Key.Left: MovePhoto(-1); break;
            case Key.Right: MovePhoto(1); break;
            case Key.Escape: HidePhoto(); break;
            case Key.Add or Key.OemPlus: ZoomAt(photoZoom * 1.25); break;
            case Key.Subtract or Key.OemMinus: ZoomAt(photoZoom / 1.25); break;
            case Key.NumPad0 or Key.D0: ResetPhoto(); break;
            case Key.R when e.KeyModifiers == KeyModifiers.None: TurnPhoto(); break;
            case Key.S when e.KeyModifiers == KeyModifiers.Control && SavePhotoButton.IsEnabled:
                SavePhotoButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                break;
            default: return;
        }
        e.Handled = true;
    }
}
