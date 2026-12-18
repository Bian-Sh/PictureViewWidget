using System.Drawing;
using System.IO;
using System.Security;
using System.Windows;
using Forms = System.Windows.Forms;

namespace PictureViewWidget;

internal sealed class TrayIcon : IDisposable
{
    private readonly App _app;
    private readonly Icon _image = new(typeof(TrayIcon), "Assets.PictureViewWidget.ico");
    private readonly Forms.NotifyIcon _notifyIcon;

    internal Forms.ContextMenuStrip Menu { get; } = new() { ShowItemToolTips = true };

    internal TrayIcon(App app)
    {
        _app = app;
        Forms.Integration.WindowsFormsHost.EnableWindowsFormsInterop();
        Menu.Opening += (_, args) =>
        {
            args.Cancel = !_app.CanRunGlobalCommands;
            if (!args.Cancel)
                RefreshMenu();
        };
        _notifyIcon = new Forms.NotifyIcon { Icon = _image, ContextMenuStrip = Menu };
        _notifyIcon.MouseDoubleClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left)
                Run(_app.ShowWidget);
        };
        UpdateLanguage();
        _notifyIcon.Visible = true;
    }

    internal void UpdateLanguage() => _notifyIcon.Text = _app.Text("AppTitle");

    internal void RefreshMenu()
    {
        foreach (var item in Menu.Items.Cast<Forms.ToolStripItem>().ToArray())
            item.Dispose();

        var albums = new Forms.ToolStripMenuItem(_app.Text("OpenSaved"));
        foreach (var album in _app.SavedAlbums)
            albums.DropDownItems.Add(Command(_app.SavedAlbumLabel(album), () => _app.OpenAlbum(album)));
        albums.Enabled = albums.DropDownItems.Count > 0;

        var settings = new Forms.ToolStripMenuItem(_app.Text("SettingsTitle"));
        var topmost = new Forms.ToolStripMenuItem(_app.Text("TopmostMenu"));
        AddOpenAlbumCommands(settings, topmost);
        Menu.Items.AddRange([
            Command(_app.Text("ShowWidget"), _app.ShowWidget),
            Command(_app.Text("NewWidget"), () => _app.NewAlbum()),
            albums, settings, topmost, StartupCommand(), new Forms.ToolStripSeparator(),
            Command(_app.Text("ExitKeep"), () => _app.ConfirmExit())
        ]);
    }

    private void AddOpenAlbumCommands(Forms.ToolStripMenuItem settings, Forms.ToolStripMenuItem topmost)
    {
        var empty = _app.Text("EmptyAlbum");
        foreach (var albums in _app.OpenAlbums.GroupBy(album => album.DisplayName(empty), StringComparer.OrdinalIgnoreCase))
        {
            var sameName = albums.Skip(1).Any();
            var number = 0;
            foreach (var album in albums.OrderBy(album => album.Anchor?.X).ThenBy(album => album.Anchor?.Y))
            {
                var name = album.DisplayName(empty);
                var label = sameName ? _app.Text("SavedAlbumEntry", name, ++number) : name;
                var edit = Command(label, () => _app.EditOpenAlbum(album));
                var pin = Command(label, () => _app.SetTopmost(album, !album.AlwaysOnTop));
                edit.ToolTipText = pin.ToolTipText = album.Folder;
                pin.Checked = album.AlwaysOnTop;
                settings.DropDownItems.Add(edit);
                topmost.DropDownItems.Add(pin);
            }
        }
        settings.Enabled = topmost.Enabled = settings.DropDownItems.Count > 0;
    }

    private Forms.ToolStripMenuItem StartupCommand()
    {
        var item = new Forms.ToolStripMenuItem(_app.Text("Startup")) { Enabled = _app.CanChangeStartup };
        if (!item.Enabled)
            return item;

        try { item.Checked = _app.IsStartupEnabled(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            item.Enabled = false;
            item.ToolTipText = _app.Text("StartupReadFailed");
            return item;
        }
        var enable = !item.Checked;
        item.Click += (_, _) => Run(() => SetStartup(enable));
        return item;
    }

    private void SetStartup(bool enabled)
    {
        try { _app.SetStartup(enabled); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            var message = _app.Text("StartupWriteFailed", error.Message);
            var title = _app.Text("AppTitle");
            if (_app.PreferredWidget is { } owner)
                MessageBox.Show(owner, message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
            else
                MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private Forms.ToolStripMenuItem Command(string label, Action action)
    {
        var item = new Forms.ToolStripMenuItem(label.Replace("&", "&&"));
        item.Click += (_, _) => Run(action);
        return item;
    }

    private void Run(Action action) => _app.Dispatcher.InvokeAsync(() =>
    {
        if (_app.CanRunGlobalCommands)
            action();
    });

    public void Dispose()
    {
        _notifyIcon.Dispose();
        Menu.Dispose();
        _image.Dispose();
    }
}
