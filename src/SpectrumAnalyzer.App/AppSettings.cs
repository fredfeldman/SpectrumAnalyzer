using System.IO;
using System.Text.Json;

namespace SpectrumAnalyzer.App;

/// <summary>What the program remembers.</summary>
public sealed class AppSettings
{
    public string? Device { get; set; }
    public double Start { get; set; } = 88e6;
    public double Stop { get; set; } = 108e6;
    public double Rbw { get; set; }
    public string Window { get; set; } = "BlackmanHarris";
    public string Detector { get; set; } = "Peak";
    public int AverageCount { get; set; } = 1;
    /// <summary>In seconds.</summary>
    public double Steady { get; set; } = 0.25;
    public bool LogBursts { get; set; }
    /// <summary>In dB.</summary>
    public double BurstRise { get; set; } = 10;
    public double ReferenceLevel { get; set; } = -20;
    public double LevelRange { get; set; } = 100;
    public string Palette { get; set; } = "Classic";
    public string Theme { get; set; } = "ModernDark";
    public string? Layout { get; set; }
    /// <summary>By the id of the device.</summary>
    public Dictionary<string, DeviceMemory> Devices { get; set; } = [];

    public sealed class DeviceMemory
    {
        public Dictionary<string, double> Gains { get; set; } = [];
        public int Input { get; set; }
        /// <summary>In dB, added to its levels.</summary>
        public double LevelOffset { get; set; }
    }

    private static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SpectrumAnalyzer", "settings.json");

    public static AppSettings Load()
    {
        try { return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath + ".tmp", JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(FilePath + ".tmp", FilePath, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // only comfort is lost
    }
}
