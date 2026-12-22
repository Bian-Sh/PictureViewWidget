using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Navigation;

namespace PictureViewWidget;

internal partial class AboutDialog : Window
{
    private static readonly Uri Repository = new("https://github.com/Bian-Sh/PictureViewWidget");
    private readonly App _app;

    internal AboutDialog(App app, WidgetWindow? owner)
    {
        _app = app;
        InitializeComponent();
        if (owner is not null)
            Owner = owner;
        else
            WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var assembly = typeof(App).Assembly;
        AppVersion.Text = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+', 2)[0]
            ?? assembly.GetName().Version?.ToString(3);
        SourceLink.NavigateUri = Repository;
        SourceAddress.Text = Repository.Host + Repository.AbsolutePath;
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private void OnSourceLink(object sender, RequestNavigateEventArgs e)
    {
        e.Handled = true;
        try { Process.Start(new ProcessStartInfo(Repository.AbsoluteUri) { UseShellExecute = true }); }
        catch (Win32Exception)
        {
            MessageBox.Show(this, _app.Text("AboutLinkFailed"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
