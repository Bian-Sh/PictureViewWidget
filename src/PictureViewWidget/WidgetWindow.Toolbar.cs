using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace PictureViewWidget;

public partial class WidgetWindow
{
    private readonly Dictionary<string, int> _photoTurns = new(StringComparer.OrdinalIgnoreCase);
    private int _quarterTurns;
    private bool _toolbarKeyboard;
    internal ContextMenu? PhotoOverflowMenu { get; private set; }

    private Size OrientedSize => (_quarterTurns & 1) == 0 ? _photo.OriginalSize :
        new(_photo.OriginalSize.Height, _photo.OriginalSize.Width);

    private bool CanUsePhotoToolbar => _displayedPhoto is not null && !_closed && !_menuOpen && !_dialogOpen &&
        _drag == Drag.None && !ManipulatingWindow;

    private AlbumFile? AvailablePhoto => CanUsePhotoToolbar && _load is null ? _displayedPhoto : null;
    private bool ToolbarHasKeyboardFocus => _toolbarKeyboard && PhotoToolbar.IsKeyboardFocusWithin;

    private void UpdatePhotoPosition()
    {
        var index = Array.FindIndex(_files, file => file.Name.Equals(_displayedFile, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
            PhotoPosition.Text = "";
        else
        {
            var total = (_files.Length - _badFiles.Count).ToString();
            var position = index + 1;
            if (_badFiles.Count != 0)
                for (var i = 0; i < index; i++)
                    if (_badFiles.Contains(_files[i].Name))
                        position--;
            PhotoPosition.Width = Math.Max(PhotoPosition.MinWidth, 16 + 13 * total.Length);
            PhotoPosition.Text = $"{position} / {total}";
        }
        ArrangePhotoToolbar(Surface.ActualWidth);
    }

    private void ArrangePhotoToolbar(double width)
    {
        const double gripClearance = 68;
        var fullWidth = 7 * PreviousButton.Width + 26 + (double.IsNaN(PhotoPosition.Width) ? PhotoPosition.MinWidth : PhotoPosition.Width);
        var compactWidth = fullWidth - 2 * PreviousButton.Width;
        var compact = width < fullWidth + gripClearance;
        var rotationsInMenu = compact && width < compactWidth + 8;
        var buttonWidth = rotationsInMenu ? compactWidth - 2 * PreviousButton.Width - 9 :
            compact ? compactWidth : fullWidth;

        RotationButtons.Visibility = rotationsInMenu ? Visibility.Collapsed : Visibility.Visible;
        PhotoFileButtons.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        MorePhotoButton.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        // 窄画布中让工具栏位于拖柄上方，保持按钮尺寸和水平居中。
        var bottom = width < buttonWidth + gripClearance ? 34 : 8;
        PhotoToolbar.Margin = new Thickness(4, 0, 4, bottom);
        PhotoInfo.Margin = new Thickness(8, 4, 8, bottom + PhotoToolbar.Height + 6);
    }

    private void RefreshPhotoToolbar(bool hasNext)
    {
        var ready = AvailablePhoto is not null;
        if (!ready)
            PhotoInfo.Visibility = Visibility.Collapsed;
        PreviousButton.IsEnabled = NextButton.IsEnabled = hasNext && CanUsePhotoToolbar;
        RotationButtons.IsEnabled = PhotoFileButtons.IsEnabled = MorePhotoButton.IsEnabled = ready;
        PhotoToolbar.IsEnabled = _displayedPhoto is not null;
        var shown = CanUsePhotoToolbar && (_canvasHovered || PhotoInfo.Visibility == Visibility.Visible ||
            PhotoOverflowMenu?.IsOpen == true || ToolbarHasKeyboardFocus);
        PhotoToolbar.IsHitTestVisible = shown;
        Fade(PhotoToolbar, shown ? 1 : 0);

        var mapMargin = new Thickness(0, 0, 36, shown ? PhotoToolbar.Margin.Bottom + PhotoToolbar.Height + 6 : 12);
        if (_drag != Drag.Map && Minimap.Margin != mapMargin)
        {
            Minimap.Margin = mapMargin;
            if (Minimap.Visibility == Visibility.Visible)
                RenderMap();
        }
    }

    private void OnRotateLeft(object sender, RoutedEventArgs e) => TurnPhoto(-1);
    private void OnRotateRight(object sender, RoutedEventArgs e) => TurnPhoto(1);

    private void TurnPhoto(int direction)
    {
        if (AvailablePhoto is not { } file)
            return;
        var turns = (_quarterTurns + direction) & 3;
        if (turns == 0)
            _photoTurns.Remove(file.FullPath);
        else
            _photoTurns[file.FullPath] = turns;
        Display(_photo, file);
        WakeMap();
    }

    private void OnPhotoInfo(object sender, RoutedEventArgs e) => TogglePhotoInfo();

    private void TogglePhotoInfo()
    {
        if (PhotoInfo.Visibility == Visibility.Visible)
        {
            ClosePhotoInfo();
            return;
        }
        if (AvailablePhoto is not { } file)
            return;

        PhotoInfoName.Text = file.Name;
        PhotoInfoName.ToolTip = file.Name;
        PhotoInfoDetails.Text = $"{_photo.OriginalSize.Width:0} × {_photo.OriginalSize.Height:0} px";
        try
        {
            var bytes = new FileInfo(file.FullPath).Length;
            PhotoInfoDetails.Text += " · " + bytes.ToString("N0", UiText.Culture(_app.Language)) + " B";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }

        HideMap();
        PhotoInfo.Visibility = Visibility.Visible;
        RefreshControls();
    }

    private void ClosePhotoInfo()
    {
        if (PhotoInfo.Visibility != Visibility.Visible)
            return;
        PhotoInfo.Visibility = Visibility.Collapsed;
        RefreshControls();
    }

    private void OnMorePhotoActions(object sender, RoutedEventArgs e)
    {
        if (AvailablePhoto is null)
            return;
        var menu = new ContextMenu { PlacementTarget = MorePhotoButton, Placement = PlacementMode.Top,
            FontFamily = FontFamily, Language = Language };
        void Add(string key, Action action) => menu.Items.Add(MenuCommand(_app.Text(key), null, () =>
        {
            menu.IsOpen = false;
            action();
        }));
        if (RotationButtons.Visibility == Visibility.Collapsed)
        {
            Add("RotateLeft", () => TurnPhoto(-1));
            Add("RotateRight", () => TurnPhoto(1));
            menu.Items.Add(new Separator());
        }
        Add("PhotoInfo", TogglePhotoInfo);
        Add("RevealPhoto", RevealPhoto);
        Add("RecyclePhoto", async () => await RecyclePhoto());
        menu.Closed += (_, _) => { PhotoOverflowMenu = null; RefreshControls(); };
        PhotoOverflowMenu = menu;
        menu.IsOpen = true;
        RefreshControls();
    }

    private void OnRevealPhoto(object sender, RoutedEventArgs e) => RevealPhoto();

    private void RevealPhoto()
    {
        if (AvailablePhoto is not { } file)
            return;
        try { AlbumFileActions.Reveal(file.FullPath); }
        catch (Exception error) when (IsPhotoFileError(error)) { PhotoWarning(_app.Text("RevealFailed", file.Name)); }
    }

    private async void OnRecyclePhoto(object sender, RoutedEventArgs e) => await RecyclePhoto();

    private async Task RecyclePhoto()
    {
        if (AvailablePhoto is not { } file || _album.Folder is not { } directory ||
            !ShowConfirmation(_app.Text("RecyclePhoto"), _app.Text("RecyclePhotoQuestion", file.Name), _app.Text("RecyclePhoto")) ||
            !ReferenceEquals(AvailablePhoto, file))
            return;

        var index = Array.IndexOf(_files, file);
        if (index < 0)
            return;
        bool recycled;
        try { recycled = AlbumFileActions.Recycle(directory, file.FullPath, _hwnd); }
        catch (Exception error) when (IsPhotoFileError(error)) { recycled = false; }
        if (!recycled)
        {
            PhotoWarning(_app.Text("RecycleFailed") + "\n\n" + file.Name);
            return;
        }

        _photoTurns.Remove(file.FullPath);
        _files = _files.Where((_, i) => i != index).ToArray();
        _album.CurrentFile = null;
        _app.SaveSoon();
        using var request = BeginLoad();
        try { await LoadAt(index, 1, request.Token); }
        catch (OperationCanceledException) { }
        finally { EndLoad(request); }
    }

    private void PhotoWarning(string message)
    {
        _dialogOpen = true;
        RefreshControls();
        try { MessageBox.Show(this, message, Title, MessageBoxButton.OK, MessageBoxImage.Warning); }
        finally
        {
            _dialogOpen = false;
            RefreshControls();
        }
    }

    private static bool IsPhotoFileError(Exception error) => error is IOException or UnauthorizedAccessException or COMException;
}
