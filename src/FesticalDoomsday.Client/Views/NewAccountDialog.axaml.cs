using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using FesticalDoomsday.Client.Services;

namespace FesticalDoomsday.Client.Views;

public partial class NewAccountDialog : Window
{
    public string? Result { get; private set; }

    public NewAccountDialog()
    {
        InitializeComponent();
        FlowDirection = Localizer.Instance.IsRightToLeft
            ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight;
        WindowDrag.Attach(this);
        BuildCaptureButton.Click += (_, _) => Close("build_capture");
        ImportAccountButton.Click += (_, _) => Close("import");
        DirectLoginButton.Click += (_, _) => Close("direct_login");
        CancelButton.Click += (_, _) => Close(null);
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close(null);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape)
            Close(null);
    }
}
