using CombatLR.mobile.Models;
using System.Text.Json;

namespace CombatLR.mobile.Services;

public class GamePlanService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public GamePlan CreateNew()
    {
        return new GamePlan { Version = 0 };
    }

    public Task SaveAsync(GamePlan gamePlan, string filePath)
    {
        return SaveCoreAsync(gamePlan, filePath, incrementVersion: true);
    }

    public Task SaveCurrentVersionAsync(GamePlan gamePlan, string filePath)
    {
        return SaveCoreAsync(gamePlan, filePath, incrementVersion: false);
    }

    /// <summary>
    /// Serializes a plan to a caller-owned writable stream. The stream remains
    /// open; this overload is used for Android SAF document streams.
    /// </summary>
    public Task SaveAsync(GamePlan gamePlan, Stream destination)
    {
        return SaveToStreamAsync(gamePlan, destination, incrementVersion: true);
    }

    /// <summary>
    /// Writes the plan without changing its version, e.g. immediately before
    /// transferring the selected plan to a game device.
    /// </summary>
    public Task SaveCurrentVersionAsync(GamePlan gamePlan, Stream destination)
    {
        return SaveToStreamAsync(gamePlan, destination, incrementVersion: false);
    }

    private static async Task SaveCoreAsync(
        GamePlan gamePlan,
        string filePath,
        bool incrementVersion)
    {
        if (gamePlan is null)
            throw new ArgumentNullException(nameof(gamePlan));

        var directory = Path.GetDirectoryName(filePath);
        if (string.IsNullOrWhiteSpace(directory))
            throw new InvalidOperationException("The game plan path has no containing directory.");

        Directory.CreateDirectory(directory);

        var originalVersion = gamePlan.Version;
        var tempPath = filePath + ".tmp";
        try
        {
            await using (var stream = new FileStream(
                tempPath, FileMode.Create, FileAccess.Write, FileShare.None,
                bufferSize: 16 * 1024, useAsync: true))
            {
                await SaveToStreamAsync(gamePlan, stream, incrementVersion);
            }

            File.Move(tempPath, filePath, overwrite: true);
        }
        catch
        {
            gamePlan.Version = originalVersion;
            if (File.Exists(tempPath))
                File.Delete(tempPath);
            throw;
        }
    }

    private static async Task SaveToStreamAsync(
        GamePlan gamePlan,
        Stream destination,
        bool incrementVersion)
    {
        ArgumentNullException.ThrowIfNull(gamePlan);
        ArgumentNullException.ThrowIfNull(destination);

        if (!destination.CanWrite)
            throw new ArgumentException("The destination stream is not writable.", nameof(destination));

        var originalVersion = gamePlan.Version;
        var newVersion = incrementVersion
            ? Math.Max(0, originalVersion) + 1
            : originalVersion;

        try
        {
            gamePlan.Version = newVersion;
            await JsonSerializer.SerializeAsync(destination, gamePlan, JsonOptions);
            await destination.FlushAsync();
            gamePlan.Version = newVersion;
        }
        catch
        {
            gamePlan.Version = originalVersion;
            throw;
        }
    }

    public async Task<GamePlan> LoadAsync(string filePath)
    {
        await using var stream = File.OpenRead(filePath);
        return await LoadAsync(stream);
    }

    /// <summary>
    /// Loads a plan from a caller-owned readable stream. The stream remains open.
    /// </summary>
    public async Task<GamePlan> LoadAsync(Stream source)
    {
        ArgumentNullException.ThrowIfNull(source);

        var gamePlan = await JsonSerializer.DeserializeAsync<GamePlan>(
            source,
            JsonOptions);

        if (gamePlan is null)
            throw new InvalidDataException("gameplan.json produced no GamePlan.");

        if (gamePlan.Version < 0)
            gamePlan.Version = 0;

        gamePlan.InitialisePickupIdAllocator();
        return gamePlan;
    }
}
