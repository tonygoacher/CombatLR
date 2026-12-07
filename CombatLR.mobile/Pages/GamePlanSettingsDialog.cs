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
        _visibilityDistanceEntry.Placeholder = "Distance";
        _visibilityDistanceEntry.IsVisible = _visibilityPicker.SelectedIndex == 2;

        var visibilityUnitsLabel = new Label
        {
            Text = "metres",
            TextColor = Colors.White,
            VerticalTextAlignment = TextAlignment.Center,
            IsVisible = _visibilityPicker.SelectedIndex == 2
        };

        _visibilityPicker.SelectedIndexChanged += (_, _) =>
        {
            bool showDistance = _visibilityPicker.SelectedIndex == 2;
            _visibilityDistanceEntry.IsVisible = showDistance;
            visibilityUnitsLabel.IsVisible = showDistance;
        };

        var cancelButton = new Button { Text = "Cancel" };
        cancelButton.Clicked += CancelClicked;

        var saveButton = new Button { Text = "OK" };
        saveButton.Clicked += SaveClicked;

        _delayEntry.WidthRequest = 110;
        _radiusEntry.WidthRequest = 110;
        _visibilityPicker.WidthRequest = 140;
        _visibilityDistanceEntry.WidthRequest = 90;
        _visibilityDistanceEntry.Placeholder = "Metres";

        var visibilityControls = new HorizontalStackLayout
        {
            Spacing = 6,
            HorizontalOptions = LayoutOptions.Fill,
            Children = { _visibilityPicker, _visibilityDistanceEntry, visibilityUnitsLabel }
        };

        var settingsGrid = new Grid
        {
            ColumnSpacing = 12,
            RowSpacing = 8,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(145) },
                new ColumnDefinition { Width = GridLength.Star }
            },
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = GridLength.Auto }
            }
        };

        void AddSettingRow(string label, View control, int row)
        {
            settingsGrid.Add(new Label
            {
                Text = label,
                TextColor = Colors.White,
                VerticalTextAlignment = TextAlignment.Center
            }, 0, row);
            settingsGrid.Add(control, 1, row);
        }

        AddSettingRow("Start Delay (seconds)", _delayEntry, 0);
        AddSettingRow("Pickup Radius (metres)", _radiusEntry, 1);
        AddSettingRow("Pickup Visibility", visibilityControls, 2);

        var content = new VerticalStackLayout
        {
            Spacing = 14,
            Padding = 16,
            Children =
            {
                settingsGrid,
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
