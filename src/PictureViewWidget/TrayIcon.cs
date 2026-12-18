using System.Drawing;
using Forms = System.Windows.Forms;

namespace PictureViewWidget;

internal sealed class TrayIcon : IDisposable
{
    private readonly App _app;
    private readonly Icon _image = new(typeof(TrayIcon), "Assets.PictureViewWidget.ico");
    private readonly Forms.NotifyIcon _notifyIcon;

    internal Forms.ContextMenuStrip Menu { get; } = new();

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

        var settings = Command(_app.Text("SettingsTitle") + "…", _app.EditPreferredAlbum);
        settings.Enabled = _app.PreferredWidget is not null;
        Menu.Items.AddRange([
            Command(_app.Text("ShowWidget"), _app.ShowWidget),
            Command(_app.Text("NewWidget"), () => _app.NewAlbum()),
            albums, settings, new Forms.ToolStripSeparator(),
            Command(_app.Text("ExitKeep"), () => _app.ConfirmExit())
        ]);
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
