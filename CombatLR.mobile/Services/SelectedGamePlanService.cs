using CombatLR.mobile.Models;

namespace CombatLR.mobile.Services;

/// <summary>
/// Holds the single authoritative project, map and game plan selected for the
/// current application session. Android projects are represented by SAF URI
/// strings; other platforms continue to use filesystem paths.
/// </summary>
public sealed class SelectedGamePlanService
{
    private readonly GamePlanService _planService = new();
#if ANDROID
    private readonly AndroidSafStorageService _saf = new();
    private Android.Net.Uri? _treeUri;
    private Android.Net.Uri? _projectUri;
    private Android.Net.Uri? _mapBitmapUri;
    private Android.Net.Uri? _mapJsonUri;
    private Android.Net.Uri? _gamePlanUri;
#endif

    public string? ProjectDirectory { get; private set; }
    public string? ProjectName { get; private set; }
    public GamePlan? GamePlan { get; private set; }
    public MapDefinition? MapDefinition { get; private set; }
    public string? MapBitmapPath { get; private set; }
    public bool IsSelected => ProjectDirectory is not null &&
                              GamePlan is not null &&
                              MapDefinition is not null &&
                              MapBitmapPath is not null;

    public bool HasSavedGamePlan
    {
        get
        {
#if ANDROID
            if (_gamePlanUri is not null)
                return true;
#endif
            return ProjectDirectory is not null &&
                   File.Exists(Path.Combine(ProjectDirectory, "gameplan.json"));
        }
    }

    public event EventHandler? SelectionChanged;

    public static bool IsValidProjectDirectory(string directory)
    {
        return File.Exists(Path.Combine(directory, "map.bmp")) &&
               File.Exists(Path.Combine(directory, "map.json"));
    }

    public static string? GetProjectsDirectory()
    {
#if ANDROID
        // Android callers use the SAF folder picker. This path is retained
        // only for non-SAF legacy callers and must not be used for file I/O.
        var documents = Android.OS.Environment.GetExternalStoragePublicDirectory(
            Android.OS.Environment.DirectoryDocuments)?.AbsolutePath;
#else
        var documents = Environment.GetFolderPath(
            Environment.SpecialFolder.MyDocuments);
#endif
        return string.IsNullOrWhiteSpace(documents)
            ? null
            : Path.Combine(documents, "CombatLR");
    }

#if ANDROID
    /// <summary>
    /// Selects an existing project directory inside the granted CombatLR SAF
    /// tree. All project files are read and written through document streams.
    /// </summary>
    public async Task SelectSafProjectAsync(
        Android.Net.Uri treeUri,
        Android.Net.Uri projectUri)
    {
        ArgumentNullException.ThrowIfNull(treeUri);
        ArgumentNullException.ThrowIfNull(projectUri);

        var children = _saf.GetChildren(treeUri, projectUri);
        var mapBitmap = children.FirstOrDefault(item =>
            !item.IsDirectory && item.Name == "map.bmp");
        var mapJson = children.FirstOrDefault(item =>
            !item.IsDirectory && item.Name == "map.json");
        var gamePlanDocument = children.FirstOrDefault(item =>
            !item.IsDirectory && item.Name == "gameplan.json");

        if (mapBitmap is null)
            throw new FileNotFoundException("The project does not contain map.bmp.");
        if (mapJson is null)
            throw new FileNotFoundException("The project does not contain map.json.");

        MapDefinition? mapDefinition;
        await using (var jsonStream = _saf.OpenRead(mapJson.Uri))
        {
            mapDefinition = await System.Text.Json.JsonSerializer
                .DeserializeAsync<MapDefinition>(jsonStream);
        }

        if (mapDefinition is null)
            throw new InvalidDataException("map.json produced no MapDefinition.");

        GamePlan gamePlan;
        if (gamePlanDocument is null)
        {
            gamePlan = _planService.CreateNew();
        }
        else
        {
            await using var gamePlanStream = _saf.OpenRead(gamePlanDocument.Uri);
            gamePlan = await _planService.LoadAsync(gamePlanStream);
        }

        var projectName = _saf.GetDisplayName(projectUri) ?? "CombatLR Project";
        gamePlan.ProjectName = projectName;
        EnsureHomePosition(gamePlan, mapDefinition);

        if (gamePlanDocument is null)
        {
            gamePlanDocument = new SafDocument(
                "gameplan.json",
                _saf.CreateFile(projectUri, "application/json", "gameplan.json"),
                false);
            await using var output = _saf.OpenWrite(gamePlanDocument.Uri);
            await _planService.SaveCurrentVersionAsync(gamePlan, output);
        }

        new GameSessionService().ClearSession();

        _treeUri = treeUri;
        _projectUri = projectUri;
        _mapBitmapUri = mapBitmap.Uri;
        _mapJsonUri = mapJson.Uri;
        _gamePlanUri = gamePlanDocument.Uri;

        ProjectDirectory = projectUri.ToString();
        ProjectName = projectName;
        MapDefinition = mapDefinition;
        MapBitmapPath = mapBitmap.Uri.ToString();
        GamePlan = gamePlan;

        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public void OnSafProjectDirectoryRenamed(
        Android.Net.Uri oldProjectUri,
        Android.Net.Uri newProjectUri)
    {
        if (_projectUri?.ToString() != oldProjectUri.ToString())
            return;

        var children = _saf.GetChildren(_treeUri!, newProjectUri);
        var mapBitmap = children.FirstOrDefault(item =>
            !item.IsDirectory && item.Name == "map.bmp");
        var mapJson = children.FirstOrDefault(item =>
            !item.IsDirectory && item.Name == "map.json");
        var gamePlan = children.FirstOrDefault(item =>
            !item.IsDirectory && item.Name == "gameplan.json");

        if (mapBitmap is null || mapJson is null || gamePlan is null)
            throw new InvalidDataException("The renamed project is missing one or more required files.");

        _projectUri = newProjectUri;
        _mapBitmapUri = mapBitmap.Uri;
        _mapJsonUri = mapJson.Uri;
        _gamePlanUri = gamePlan.Uri;
        ProjectDirectory = newProjectUri.ToString();
        ProjectName = _saf.GetDisplayName(newProjectUri) ?? ProjectName;

        if (GamePlan is not null)
            GamePlan.ProjectName = ProjectName ?? string.Empty;

        MapBitmapPath = mapBitmap.Uri.ToString();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public Stream OpenMapBitmapStream()
    {
        if (_mapBitmapUri is null)
            throw new InvalidOperationException("No SAF map bitmap is selected.");

        return _saf.OpenRead(_mapBitmapUri);
    }

    public Stream OpenProjectFileReadStream(string fileName)
    {
        if (_projectUri is null)
            throw new InvalidOperationException("No SAF project is selected.");

        var document = _saf.FindChild(_treeUri!, _projectUri, fileName)
            ?? throw new FileNotFoundException($"The project does not contain {fileName}.");

        return _saf.OpenRead(document);
    }

    public long GetProjectFileLength(string fileName)
    {
        if (_projectUri is null)
            throw new InvalidOperationException("No SAF project is selected.");

        var document = _saf.FindChild(_treeUri!, _projectUri, fileName)
            ?? throw new FileNotFoundException($"The project does not contain {fileName}.");

        return _saf.GetLength(document);
    }
#else
    public Stream OpenMapBitmapStream()
    {
        if (MapBitmapPath is null)
            throw new InvalidOperationException("No map is selected.");
        return File.OpenRead(MapBitmapPath);
    }

    public Stream OpenProjectFileReadStream(string fileName)
    {
        if (ProjectDirectory is null)
            throw new InvalidOperationException("No project is selected.");
        return File.OpenRead(Path.Combine(ProjectDirectory, fileName));
    }

    public long GetProjectFileLength(string fileName)
    {
        if (ProjectDirectory is null)
            throw new InvalidOperationException("No project is selected.");
        return new FileInfo(Path.Combine(ProjectDirectory, fileName)).Length;
    }
#endif

    public void OnProjectDirectoryRenamed(string oldDirectory, string newDirectory)
    {
        if (string.IsNullOrWhiteSpace(oldDirectory) ||
            string.IsNullOrWhiteSpace(newDirectory) ||
            ProjectDirectory is null)
            return;

        if (!PathsEqual(ProjectDirectory, oldDirectory))
            return;

        var newPath = Path.GetFullPath(newDirectory);
        var newName = Path.GetFileName(Path.TrimEndingDirectorySeparator(newPath));
        ProjectDirectory = newPath;
        ProjectName = newName;

        if (MapBitmapPath is not null)
            MapBitmapPath = Path.Combine(newPath, Path.GetFileName(MapBitmapPath));

        if (GamePlan is not null)
            GamePlan.ProjectName = newName;

        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private static bool PathsEqual(string first, string second)
    {
        try
        {
            return string.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(first)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(second)),
                StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public async Task SelectProjectAsync(string projectDirectory)
    {
        if (string.IsNullOrWhiteSpace(projectDirectory))
            throw new ArgumentException("A project directory is required.", nameof(projectDirectory));

        var mapPath = Path.Combine(projectDirectory, "map.bmp");
        var mapJsonPath = Path.Combine(projectDirectory, "map.json");
        var gamePlanPath = Path.Combine(projectDirectory, "gameplan.json");

        if (!File.Exists(mapPath))
            throw new FileNotFoundException("The project does not contain map.bmp.", mapPath);
        if (!File.Exists(mapJsonPath))
            throw new FileNotFoundException("The project does not contain map.json.", mapJsonPath);

        MapDefinition? mapDefinition;
        await using (var jsonStream = File.OpenRead(mapJsonPath))
        {
            mapDefinition = await System.Text.Json.JsonSerializer
                .DeserializeAsync<MapDefinition>(jsonStream);
        }

        if (mapDefinition is null)
            throw new InvalidDataException("map.json produced no MapDefinition.");

        bool gamePlanExists = File.Exists(gamePlanPath);
        GamePlan gamePlan = gamePlanExists
            ? await _planService.LoadAsync(gamePlanPath)
            : _planService.CreateNew();

        var projectName = Path.GetFileName(projectDirectory) ?? string.Empty;
        gamePlan.ProjectName = projectName;
        EnsureHomePosition(gamePlan, mapDefinition);

        if (!gamePlanExists)
            await _planService.SaveCurrentVersionAsync(gamePlan, gamePlanPath);

        new GameSessionService().ClearSession();

        ProjectDirectory = projectDirectory;
        ProjectName = projectName;
        MapDefinition = mapDefinition;
        MapBitmapPath = mapPath;
        GamePlan = gamePlan;

        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private static void EnsureHomePosition(GamePlan gamePlan, MapDefinition mapDefinition)
    {
        if (gamePlan.Home is not null)
            return;

        var centre = mapDefinition.Playfield?.Centre;
        if (centre is null ||
            !double.IsFinite(centre.Latitude) ||
            !double.IsFinite(centre.Longitude) ||
            centre.Latitude < -90 || centre.Latitude > 90 ||
            centre.Longitude < -180 || centre.Longitude > 180 ||
            (centre.Latitude == 0 && centre.Longitude == 0))
            return;

        gamePlan.Home = new HomePosition
        {
            Latitude = centre.Latitude,
            Longitude = centre.Longitude
        };
    }

    public async Task ReloadGamePlanAsync()
    {
        if (!IsSelected || ProjectDirectory is null)
            throw new InvalidOperationException("Select a game plan before reloading.");

#if ANDROID
        if (_gamePlanUri is not null)
        {
            await using var input = _saf.OpenRead(_gamePlanUri);
            GamePlan = await _planService.LoadAsync(input);
            GamePlan.ProjectName = ProjectName ?? string.Empty;
            SelectionChanged?.Invoke(this, EventArgs.Empty);
            return;
        }
#endif
        GamePlan = await _planService.LoadAsync(
            Path.Combine(ProjectDirectory, "gameplan.json"));
        GamePlan.ProjectName = ProjectName ?? string.Empty;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task SaveGamePlanAsync()
    {
        if (!IsSelected || GamePlan is null || ProjectDirectory is null)
            throw new InvalidOperationException("Select a game plan before saving.");

        GamePlan.ProjectName = ProjectName ?? string.Empty;
#if ANDROID
        if (_gamePlanUri is not null)
        {
            await using var output = _saf.OpenWrite(_gamePlanUri);
            await _planService.SaveAsync(GamePlan, output);
        }
        else
#endif
        {
            await _planService.SaveAsync(
                GamePlan,
                Path.Combine(ProjectDirectory, "gameplan.json"));
        }

        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task CreateNewGamePlanAsync()
    {
        if (!IsSelected || GamePlan is null || ProjectDirectory is null)
            throw new InvalidOperationException("Select a game plan before creating a new one.");

        var newPlan = new GamePlan
        {
            ProjectName = ProjectName ?? string.Empty,
            Version = GamePlan.Version
        };

        if (MapDefinition is not null)
            EnsureHomePosition(newPlan, MapDefinition);

#if ANDROID
        if (_projectUri is not null)
        {
            if (_gamePlanUri is null)
            {
                _gamePlanUri = _saf.CreateFile(
                    _projectUri, "application/json", "gameplan.json");
            }

            await using var output = _saf.OpenWrite(_gamePlanUri);
            await _planService.SaveCurrentVersionAsync(newPlan, output);
        }
        else
#endif
        {
            await _planService.SaveCurrentVersionAsync(
                newPlan,
                Path.Combine(ProjectDirectory, "gameplan.json"));
        }

        GamePlan = newPlan;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task SaveSelectedGamePlanForUploadAsync()
    {
        if (!IsSelected || GamePlan is null || ProjectDirectory is null)
            throw new InvalidOperationException("Select a game plan before uploading.");

        GamePlan.ProjectName = ProjectName ?? string.Empty;
#if ANDROID
        if (_gamePlanUri is not null)
        {
            await using var output = _saf.OpenWrite(_gamePlanUri);
            await _planService.SaveCurrentVersionAsync(GamePlan, output);
        }
        else
#endif
        {
            await _planService.SaveCurrentVersionAsync(
                GamePlan,
                Path.Combine(ProjectDirectory, "gameplan.json"));
        }

        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }
}
