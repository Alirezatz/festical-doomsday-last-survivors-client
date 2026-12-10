using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using FesticalDoomsday.Client.Services;

namespace FesticalDoomsday.Client.Views;

public partial class InputDialog : Window
{
    public string? Result { get; private set; }

    private Func<string, bool>? _validator;
    private Func<string, string>? _validationMessage;

    public InputDialog()
    {
        InitializeComponent();
        FlowDirection = Localizer.Instance.IsPersian
            ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight;
        WindowDrag.Attach(this);
        CancelButton.Click += (_, _) => Close(null);
        ConfirmButton.Click += (_, _) =>
        {
            var value = ValueTextBox.Text?.Trim() ?? string.Empty;
            if (_validator is not null && !_validator(value))
                return;
            Result = value;
            Close(Result);
        };
        ValueTextBox.TextChanged += (_, _) => RefreshValidation();
    }

    public static InputDialog Create(string title, string label, string placeholder,
        string? defaultValue = null)
    {
        var dialog = new InputDialog { Title = title };
        dialog.DialogTitleText.Text = title;
        dialog.DialogLabelText.Text = label;
        dialog.ValueTextBox.PlaceholderText = placeholder;
        dialog.ValueTextBox.Text = defaultValue;
        dialog.Opened += (_, _) => dialog.ValueTextBox.Focus();
        return dialog;
    }

    public void SetValidationError(string message)
    {
        ValidationText.Text = message;
        ValidationText.IsVisible = true;
        ConfirmButton.IsEnabled = false;
    }

    public void ClearValidationError()
    {
        ValidationText.IsVisible = false;
        ConfirmButton.IsEnabled = true;
    }

    public void SetValidation(Func<string, bool> validator, Func<string, string>? message = null)
    {
        _validator = validator;
        _validationMessage = message;
        ConfirmButton.IsEnabled = false;
        RefreshValidation();
    }

    private void RefreshValidation()
    {
        if (_validator is null)
        {
            ConfirmButton.IsEnabled = !string.IsNullOrWhiteSpace(ValueTextBox.Text);
            return;
        }

        var value = ValueTextBox.Text?.Trim() ?? string.Empty;
        if (_validator(value))
        {
            ClearValidationError();
        }
        else
        {
            if (_validationMessage is not null)
                SetValidationError(_validationMessage(value));
            else
                SetValidationError(Localizer.Instance.IsPersian
                    ? "ورودی معتبر نیست."
                    : "Invalid input.");
        }
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close(null);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape)
            Close(null);
    }
}
