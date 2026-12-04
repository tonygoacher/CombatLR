using System.Globalization;\nusing Microsoft.Maui.Controls.Shapes;

namespace CombatLR.mobile.Pages;

public sealed class PickupVisibilityDialog : ContentPage
{
    private readonly TaskCompletionSource<float?> _completion = new();
    private readonly RadioButton _automaticRadio;
    private readonly RadioButton _showAllRadio;
    private readonly RadioButton _showWithinRadio;
    private readonly Entry _distanceEntry;
    private bool _completed;

    public PickupVisibilityDialog(float currentValue)
    {
        Title = "Pickup Visibility";
        BackgroundColor = Color.FromArgb("#99000000");
        Padding = new Thickness(24);

        _automaticRadio = new RadioButton
        {
            Content = "Automatic",
            GroupName = "PickupVisibility",
            TextColor = Colors.White,
            IsChecked = currentValue == 0.0f
        };

        _showAllRadio = new RadioButton
        {
            Content = "Show All",
            GroupName = "PickupVisibility",
            TextColor = Colors.White,
            IsChecked = currentValue < 0.0f
        };

        _showWithinRadio = new RadioButton
        {
            Content = "Show within",
            GroupName = "PickupVisibility",
            TextColor = Colors.White,
            IsChecked = currentValue > 0.0f
        };

        _distanceEntry = new Entry
        {
            Text = currentValue > 0.0f
                ? currentValue.ToString("0.##", CultureInfo.InvariantCulture)
                : "30",
            Keyboard = Keyboard.Numeric,
            TextColor = Colors.White,
            Placeholder = "Distance in metres",
            PlaceholderColor = Colors.LightGray,
            BackgroundColor = Color.FromArgb("#44000000"),
            HorizontalTextAlignment = TextAlignment.Center,
            IsEnabled = currentValue > 0.0f
        };

        _automaticRadio.CheckedChanged += OnSelectionChanged;
        _showAllRadio.CheckedChanged += OnSelectionChanged;
        _showWithinRadio.CheckedChanged += OnSelectionChanged;

        var content = new VerticalStackLayout
        {
            Spacing = 12,
            Children =
            {
                new Label
                {
                    Text = "Pickup Visibility",
                    FontSize = 20,
                    FontAttributes = FontAttributes.Bold,
                    TextColor = Colors.White,
                    HorizontalOptions = LayoutOptions.Center
                },
                new BoxView
                {
                    HeightRequest = 1,
                    BackgroundColor = Colors.White
                },
                _automaticRadio,
                _showAllRadio,
                _showWithinRadio,
                new Label
                {
                    Text = "Distance (metres)",
                    FontSize = 13,
                    TextColor = Colors.White,
                    Margin = new Thickness(8, 0, 8, -8)
                },
                _distanceEntry,
                new Grid
                {
                    ColumnDefinitions =
                    {
                        new ColumnDefinition(GridLength.Star),
                        new ColumnDefinition(GridLength.Star)
                    },
                    ColumnSpacing = 8,
                    Children =
                    {
                        CreateButton("Cancel", Colors.Gray, async () => await CompleteAsync(null), 0),
                        CreateButton("OK", Color.FromArgb("#168BFF"), SaveSelectionAsync, 1)
                    }
                }
            }
        };

        Content = new Grid
        {
            VerticalOptions = LayoutOptions.Center,
            Children =
            {
                new Border
                {
                    BackgroundColor = Color.FromArgb("#EE202020"),
                    Stroke = Colors.White,
                    StrokeThickness = 1,
                    StrokeShape = new RoundRectangle { CornerRadius = 12 },
                    Padding = 18,
                    Content = content
                }
            }
        };
    }

    public async Task<float?> ShowAsync()
    {
        await Navigation.PushModalAsync(this);
        return await _completion.Task;
    }

    protected override bool OnBackButtonPressed()
    {
        _ = CompleteAsync(null);
        return true;
    }

    private static Button CreateButton(
        string text,
        Color background,
        Func<Task> clicked,
        int column)
    {
        var button = new Button
        {
            Text = text,
            BackgroundColor = background,
            TextColor = Colors.White,
            HeightRequest = 42
        };

        button.Clicked += async (_, _) => await clicked();
        Grid.SetColumn(button, column);
        return button;
    }

    private void OnSelectionChanged(object? sender, CheckedChangedEventArgs e)
    {
        _distanceEntry.IsEnabled = _showWithinRadio.IsChecked;
    }

    private async Task SaveSelectionAsync()
    {
        if (_automaticRadio.IsChecked)
        {
            await CompleteAsync(0.0f);
            return;
        }

        if (_showAllRadio.IsChecked)
        {
            await CompleteAsync(-1.0f);
            return;
        }

        if (!_showWithinRadio.IsChecked ||
            !float.TryParse(
                _distanceEntry.Text,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var distance) ||
            !float.IsFinite(distance) ||
            distance <= 0.0f ||
            distance > 1000.0f)
        {
            await DisplayAlert(
                "Pickup Visibility",
                "Enter a distance greater than 0 and no greater than 1000 metres.",
                "OK");
            return;
        }

        await CompleteAsync(distance);
    }

    private async Task CompleteAsync(float? result)
    {
        if (_completed)
            return;

        _completed = true;
        _completion.TrySetResult(result);
        await Navigation.PopModalAsync();
    }
}
