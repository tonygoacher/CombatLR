using CombatLR.mobile.Services;
using Microsoft.Maui.ApplicationModel;

namespace CombatLR.mobile.Pages;

public partial class GamePlanSelectionPage : ContentPage
{
    private readonly SelectedGamePlanService _selectedPlan;
    private readonly List<ProjectOption> _projects = new();
#if ANDROID
    private readonly AndroidSafStorageService _saf = new();
    private Android.Net.Uri? _treeUri;
#endif

    public GamePlanSelectionPage(SelectedGamePlanService selectedPlan)
    {
        InitializeComponent();
        _selectedPlan = selectedPlan;
        ProjectPicker.ItemsSource = _projects;
        RefreshProjects();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        RefreshProjects();
    }

    private async void AboutButton_Clicked(object? sender, EventArgs e)
    {
        var version = AppInfo.Current.VersionString;
        await DisplayAlert("About CombatLR", $"CombatLR Mobile\nVersion {version}", "OK");
    }

    private async void RefreshProjects()
    {
        try
        {
#if ANDROID
            _treeUri = _saf.GetGrantedTreeUri();
            if (_treeUri is null)
            {
                SetNoFolderSelected();
                return;
            }

            var documentsUri = _saf.GetTreeRootUri(_treeUri);
            var documentsName = _saf.GetDisplayName(documentsUri);
            if (!string.Equals(documentsName, "Documents", StringComparison.OrdinalIgnoreCase))
            {
                PlanInfoLabel.Text =
                    "Select the Documents folder. CombatLR will create its own folder inside it.";
                SetProjectControls(false);
                return;
            }

            var rootUri = _saf.GetOrCreateDirectory(_treeUri, documentsUri, "CombatLR");
            await EnsureExampleProjectAsync(_treeUri, rootUri);

            _projects.Clear();
            foreach (var directory in _saf.GetChildren(_treeUri, rootUri)
                         .Where(item => item.IsDirectory))
            {
                var files = _saf.GetChildren(_treeUri, directory.Uri);
                if (files.Any(item => !item.IsDirectory && item.Name == "map.bmp") &&
                    files.Any(item => !item.IsDirectory && item.Name == "map.json"))
                {
                    _projects.Add(new ProjectOption(directory.Name, directory.Uri.ToString()));
                }
            }
#else
            var root = SelectedGamePlanService.GetProjectsDirectory();
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            {
                PlanInfoLabel.Text = root is null
                    ? "The Documents folder could not be located."
                    : $"No CombatLR projects folder was found at:\n{root}";
                SetProjectControls(false);
                return;
            }

            _projects.Clear();
            _projects.AddRange(Directory.GetDirectories(root)
                .Where(SelectedGamePlanService.IsValidProjectDirectory)
                .Select(path => new ProjectOption(Path.GetFileName(path) ?? path, path)));
#endif
            _projects.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
            ProjectPicker.ItemsSource = null;
            ProjectPicker.ItemsSource = _projects;

            if (_selectedPlan.ProjectDirectory is not null)
            {
                ProjectPicker.SelectedItem = _projects.FirstOrDefault(project =>
                    string.Equals(project.Directory, _selectedPlan.ProjectDirectory,
                        StringComparison.OrdinalIgnoreCase));
            }

            PlanInfoLabel.Text = _projects.Count == 0
                ? "No valid projects found. Each project must contain map.bmp and map.json."
                : $"{_projects.Count} project(s) available.";
            UpdateSelectionButtons();
            RefreshButton.IsEnabled = true;
#if ANDROID
            RefreshButton.Text = "REFRESH PROJECTS";
#endif
        }
        catch (Exception ex)
        {
            PlanInfoLabel.Text = $"Could not discover projects:\n{ex.Message}";
            SetProjectControls(false);
            RefreshButton.IsEnabled = true;
        }
    }

    private void SetNoFolderSelected()
    {
        _projects.Clear();
        ProjectPicker.ItemsSource = null;
        PlanInfoLabel.Text =
            "Select your Documents folder. CombatLR will create Documents/CombatLR and add an Example folder if it is empty.";
        SetProjectControls(false);
        RefreshButton.IsEnabled = true;
        RefreshButton.Text = "SELECT COMBATLR FOLDER";
    }

    private void SetProjectControls(bool enabled)
    {
        ContinueButton.IsEnabled = false;
        RenameProjectButton.IsEnabled = false;
    }

    private void ProjectPicker_SelectedIndexChanged(object? sender, EventArgs e)
    {
        UpdateSelectionButtons();
    }

    private void UpdateSelectionButtons()
    {
        bool hasSelection = ProjectPicker.SelectedItem is ProjectOption;
        ContinueButton.IsEnabled = hasSelection;
        RenameProjectButton.IsEnabled = hasSelection;
    }

    private async void ContinueButton_Clicked(object? sender, EventArgs e)
    {
        if (ProjectPicker.SelectedItem is not ProjectOption selected)
            return;

        ContinueButton.IsEnabled = false;
        RenameProjectButton.IsEnabled = false;
        RefreshButton.IsEnabled = false;
        try
        {
            PlanInfoLabel.Text = $"Loading {selected.Name}...";
#if ANDROID
            if (_treeUri is null)
                throw new InvalidOperationException("Select the CombatLR folder first.");
            await _selectedPlan.SelectSafProjectAsync(
                _treeUri,
                Android.Net.Uri.Parse(selected.Directory));
#else
            await _selectedPlan.SelectProjectAsync(selected.Directory);
#endif
            await Navigation.PushAsync(new MainPage(_selectedPlan));
        }
        catch (Exception ex)
        {
            await DisplayAlert("Game Plan", ex.Message, "OK");
            PlanInfoLabel.Text = "The selected project could not be loaded.";
        }
        finally
        {
            UpdateSelectionButtons();
            RefreshButton.IsEnabled = true;
        }
    }

    private async void RenameProjectButton_Clicked(object? sender, EventArgs e)
    {
        if (ProjectPicker.SelectedItem is not ProjectOption selected)
            return;

        var requestedName = await DisplayPromptAsync(
            "Rename Project",
            $"Enter a new directory name for “{selected.Name}”.",
            accept: "Rename",
            cancel: "Cancel",
            placeholder: "Project name",
            maxLength: 100,
            keyboard: Keyboard.Text,
            initialValue: selected.Name);

        if (requestedName is null)
            return;

        var name = requestedName.Trim();
        if (!IsValidProjectName(name, out string validationError))
        {
            await DisplayAlert("Invalid Project Name", validationError, "OK");
            return;
        }

        if (_projects.Any(project =>
                !string.Equals(project.Directory, selected.Directory, StringComparison.Ordinal) &&
                string.Equals(project.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            await DisplayAlert("Invalid Project Name",
                "A project with that name already exists.", "OK");
            return;
        }

        try
        {
#if ANDROID
            var oldUri = Android.Net.Uri.Parse(selected.Directory);
            var renamedUri = _saf.Rename(oldUri, name);
            _selectedPlan.OnSafProjectDirectoryRenamed(oldUri, renamedUri);
#else
            var target = Path.Combine(
                SelectedGamePlanService.GetProjectsDirectory()!, name);
            if (!string.Equals(selected.Directory, target, StringComparison.OrdinalIgnoreCase))
                Directory.Move(selected.Directory, target);
            _selectedPlan.OnProjectDirectoryRenamed(selected.Directory, target);
#endif
            RefreshProjects();
            ProjectPicker.SelectedItem = _projects.FirstOrDefault(project =>
                string.Equals(project.Name, name, StringComparison.OrdinalIgnoreCase));
            PlanInfoLabel.Text = $"Project renamed to “{name}”.";
        }
        catch (Exception ex)
        {
            await DisplayAlert("Rename Failed",
                $"The project directory could not be renamed.\n\n{ex.Message}", "OK");
        }
    }

    private static bool IsValidProjectName(string name, out string error)
    {
        error = "";
        if (string.IsNullOrWhiteSpace(name) || name is "." or "..")
        {
            error = "A project name cannot be empty, “.” or “..”.";
            return false;
        }

        const string invalid = "<>:\"/\\|?*";
        if (name.Any(ch => ch < 32 || invalid.Contains(ch) ||
                           Path.GetInvalidFileNameChars().Contains(ch)) ||
            name.EndsWith(' ') || name.EndsWith('.'))
        {
            error = "The project name contains a character that is not allowed in a directory name.";
            return false;
        }

        var deviceName = name.Split('.')[0].TrimEnd(' ', '.');
        string[] reserved =
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5",
            "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5",
            "LPT6", "LPT7", "LPT8", "LPT9"
        };
        if (reserved.Contains(deviceName, StringComparer.OrdinalIgnoreCase))
        {
            error = "That name is reserved by Windows.";
            return false;
        }

        return true;
    }

    private async Task EnsureExampleProjectAsync(
        Android.Net.Uri treeUri,
        Android.Net.Uri combatLrUri)
    {
        // Never add sample content to a folder that already contains user data.
        if (_saf.GetChildren(treeUri, combatLrUri).Count != 0)
            return;

        var exampleUri = _saf.CreateDirectory(combatLrUri, "Example");
        string[] exampleFiles =
        {
            "Example/README.md",
            "Example/map.bmp",
            "Example/map.json",
            "Example/gameplan.json"
        };

        foreach (var assetName in exampleFiles)
        {
            try
            {
                await using var source = await FileSystem.OpenAppPackageFileAsync(assetName);
                var fileName = Path.GetFileName(assetName);
                var mimeType = fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                    ? "application/json"
                    : fileName.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase)
                        ? "image/bmp"
                        : "text/markdown";
                var destination = _saf.CreateFile(exampleUri, mimeType, fileName);
                await using var target = _saf.OpenWrite(destination);
                await source.CopyToAsync(target);
            }
            catch (FileNotFoundException)
            {
                // The example project is intentionally populated by maintainers.
                // Copy only assets that are present in the app package.
            }
        }
    }

    private async void RefreshButton_Clicked(object? sender, EventArgs e)
    {
#if ANDROID
        if (_saf.GetGrantedTreeUri() is null)
        {
            try
            {
                var selectedTree = await MainActivity.PickCombatLRFolderAsync();
                if (selectedTree is null)
                    return;

                var rootUri = _saf.GetTreeRootUri(selectedTree);
                var folderName = _saf.GetDisplayName(rootUri);
                if (!string.Equals(folderName, "Documents", StringComparison.OrdinalIgnoreCase))
                {
                    await DisplayAlert(
                        "Choose Documents",
                        "Please select the Documents folder, not the CombatLR folder or an individual project.",
                        "OK");
                    return;
                }

                _saf.StoreGrantedTreeUri(selectedTree);
            }
            catch (Exception ex)
            {
                await DisplayAlert("Storage Access",
                    $"Could not access the selected folder.\n\n{ex.Message}", "OK");
                return;
            }
        }
#endif
        RefreshProjects();
    }

    private sealed record ProjectOption(string Name, string Directory)
    {
        public override string ToString() => Name;
    }
}
