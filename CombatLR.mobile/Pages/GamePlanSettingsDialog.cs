using System.Globalization;

namespace CombatLR.mobile.Pages;

public sealed class GamePlanSettings
{
    public int GameDelayTime { get; init; }
    public float PickupRadius { get; init; }
    public float ShowPickupsWithin { get; init; }
}

public sealed class GamePlanSettingsDialog : ContentPage
{
    private readonly Entry _delayEntry;
    private readonly Entry _radiusEntry;
    private readonly Picker _visibilityPicker;
    private readonly Entry _visibilityDistanceEntry;
    private readonly TaskCompletionSource<GamePlanSettings?> _completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<GamePlanSettings?> Result => _completion.Task;

    public GamePlanSettingsDialog(int delay, float radius, float visibility)
    {
        Title = "Game Plan Settings";
        BackgroundColor = Color.FromArgb("#CC000000");

        _delayEntry = CreateEntry(delay.ToString(CultureInfo.InvariantCulture));
        _radiusEntry = CreateEntry(radius.ToString("0.##", CultureInfo.InvariantCulture));

        _visibilityPicker = new Picker
        {
            Title = "Pickup visibility",
            TextColor = Colors.White,
            BackgroundColor = Color.FromArgb("#44000000"),
            ItemsSource = new List<string> { "Automatic", "Show All", "Within distance" },
            SelectedIndex = visibility < 0 ? 1 : visibility == 0 ? 0 : 2
        };

        _visibilityDistanceEntry = CreateEntry(
            visibility > 0 ? visibility.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty);
        _visibilityDistanceEntry.Placeholder = "Distance in metres";
        _visibilityDistanceEntry.IsEnabled = _visibilityPicker.SelectedIndex == 2;

        _visibilityPicker.SelectedIndexChanged += (_, _) =>
            _visibilityDistanceEntry.IsEnabled = _visibilityPicker.SelectedIndex == 2;

        var cancelButton = new Button { Text = "Cancel" };
        cancelButton.Clicked += CancelClicked;

        var saveButton = new Button { Text = "OK" };
        saveButton.Clicked += SaveClicked;

        var content = new VerticalStackLayout
        {
            Spacing = 10,
            Padding = 16,
            Children =
            {
                new Label { Text = "Start Delay (seconds)", TextColor = Colors.White },
                _delayEntry,
                new Label { Text = "Pickup Radius (metres)", TextColor = Colors.White },
                _radiusEntry,
                new Label { Text = "Pickup Visibility", TextColor = Colors.White },
                _visibilityPicker,
                _visibilityDistanceEntry,
                new HorizontalStackLayout
                {
                    Spacing = 10,
                    HorizontalOptions = LayoutOptions.End,
                    Children = { cancelButton, saveButton }
                }
            }
        };

        Content = new ScrollView
        {
            VerticalOptions = LayoutOptions.Center,
            Content = new Border
            {
                BackgroundColor = Color.FromArgb("#FF202020"),
                Stroke = Colors.White,
                StrokeThickness = 1,
                Padding = 4,
                Margin = 20,
                Content = content
            }
        };
    }

    protected override bool OnBackButtonPressed()
    {
        _completion.TrySetResult(null);
        MainThread.BeginInvokeOnMainThread(async () =>
            await Navigation.PopModalAsync());
        return true;
    }

    private static Entry CreateEntry(string value) => new()
    {
        Text = value,
        Keyboard = Keyboard.Numeric,
        TextColor = Colors.White,
        BackgroundColor = Color.FromArgb("#44000000"),
        HorizontalTextAlignment = TextAlignment.Center
    };

    private async void SaveClicked(object? sender, EventArgs e)
    {
        if (!int.TryParse(_delayEntry.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var delay) ||
            delay < 0)
        {
            await DisplayAlert("Invalid Settings", "Start Delay must be a whole number of seconds (0 or greater).", "OK");
            return;
        }

        if (!float.TryParse(_radiusEntry.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var radius) ||
            !float.IsFinite(radius) || radius <= 0 || radius > 1000)
        {
            await DisplayAlert("Invalid Settings", "Pickup Radius must be greater than 0 and no greater than 1000 metres.", "OK");
            return;
        }

        float visibility = _visibilityPicker.SelectedIndex switch
        {
            0 => 0,
            1 => -1,
            2 when float.TryParse(_visibilityDistanceEntry.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var distance)
                 && float.IsFinite(distance) && distance > 0 && distance <= 1000 => distance,
            _ => float.NaN
        };

        if (!float.IsFinite(visibility))
        {
            await DisplayAlert("Invalid Settings", "Enter a visibility distance greater than 0 and no greater than 1000 metres.", "OK");
            return;
        }

        _completion.TrySetResult(new GamePlanSettings
        {
            GameDelayTime = delay,
            PickupRadius = radius,
            ShowPickupsWithin = visibility
        });

        await Navigation.PopModalAsync();
    }

    private async void CancelClicked(object? sender, EventArgs e)
    {
        _completion.TrySetResult(null);
        await Navigation.PopModalAsync();
    }
}
