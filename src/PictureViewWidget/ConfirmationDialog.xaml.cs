using System.Windows;

namespace PictureViewWidget;

internal partial class ConfirmationDialog : Window
{
    internal ConfirmationDialog(WidgetWindow? owner, string title, string question, string action)
    {
        InitializeComponent();
        Title = title;
        Question.Text = question;
        ConfirmButton.Content = action;
        if (owner is not null)
            Owner = owner;
        else
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;

    private void OnConfirm(object sender, RoutedEventArgs e) => DialogResult = true;
}
