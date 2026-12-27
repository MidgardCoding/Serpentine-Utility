using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serpentine_Utility.Models;

namespace Serpentine_Utility.Services;

/// <summary>Local SQLite 3 store for settings, curves, mappings and game configurations.</summary>
public sealed class SqliteSettingsStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };
    private readonly string _dbPath;
    private readonly object _gate = new();

    public string DatabasePath => _dbPath;

    public SqliteSettingsStore()
    {
        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Serpentine Utility");
        Directory.CreateDirectory(dir);
        _dbPath = Path.Combine(dir, "settings.db");
        Initialize();
    }

    private void Initialize()
    {
        lock (_gate)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS Settings (Key TEXT PRIMARY KEY, Value TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS Curves (Name TEXT PRIMARY KEY, PointsJson TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS Mappings (Name TEXT PRIMARY KEY, BindingsJson TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS GameConfigurations (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Name TEXT NOT NULL,
                    ExecutablePath TEXT NOT NULL,
                    SettingsJson TEXT NOT NULL,
                    CreatedUtc TEXT NOT NULL
                );
                """;
            cmd.ExecuteNonQuery();
        }
    }

    private SqliteConnection Open()
    {
        var conn = new SqliteConnection($"Data Source={_dbPath}");
        conn.Open();
        return conn;
    }

    public AppSettings LoadSettings()
    {
        lock (_gate)
        {
            try
            {
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT Value FROM Settings WHERE Key = 'AppSettings'";
                string? json = cmd.ExecuteScalar() as string;
                return json is null ? new AppSettings()
                    : JsonSerializer.Deserialize<AppSettings>(json, Json) ?? new AppSettings();
            }
            catch { return new AppSettings(); }
        }
    }

    public void SaveSettings(AppSettings settings)
    {
        lock (_gate)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO Settings(Key, Value) VALUES('AppSettings', $v) ON CONFLICT(Key) DO UPDATE SET Value = excluded.Value";
            cmd.Parameters.AddWithValue("$v", JsonSerializer.Serialize(settings, Json));
            cmd.ExecuteNonQuery();
        }
    }

    public List<SteeringCurve> GetCurves()
    {
        var result = new List<SteeringCurve> { SteeringCurve.Linear, SteeringCurve.Exponential };
        lock (_gate)
        {
            try
            {
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT Name, PointsJson FROM Curves ORDER BY Name";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var points = JsonSerializer.Deserialize<List<CurvePoint>>(reader.GetString(1), Json);
                    if (points is { Count: >= 2 })
                        result.Add(new SteeringCurve { Name = reader.GetString(0), Points = points });
                }
            }
            catch { /* return built-ins */ }
        }
        return result;
    }

    public void SaveCurve(SteeringCurve curve)
    {
        lock (_gate)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO Curves(Name, PointsJson) VALUES($n, $p) ON CONFLICT(Name) DO UPDATE SET PointsJson = excluded.PointsJson";
            cmd.Parameters.AddWithValue("$n", curve.Name);
            cmd.Parameters.AddWithValue("$p", JsonSerializer.Serialize(curve.Points, Json));
            cmd.ExecuteNonQuery();
        }
    }

    public List<InputMapping> GetMappings()
    {
        var result = new List<InputMapping> { InputMapping.Standard };
        lock (_gate)
        {
            try
            {
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT Name, BindingsJson FROM Mappings ORDER BY Name";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var bindings = JsonSerializer.Deserialize<Dictionary<string, string>>(reader.GetString(1), Json);
                    result.Add(new InputMapping { Name = reader.GetString(0), Bindings = bindings ?? new() });
                }
            }
            catch { /* return built-in */ }
        }
        return result;
    }

    public void SaveMapping(InputMapping mapping)
    {
        lock (_gate)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO Mappings(Name, BindingsJson) VALUES($n, $b) ON CONFLICT(Name) DO UPDATE SET BindingsJson = excluded.BindingsJson";
            cmd.Parameters.AddWithValue("$n", mapping.Name);
            cmd.Parameters.AddWithValue("$b", JsonSerializer.Serialize(mapping.Bindings, Json));
            cmd.ExecuteNonQuery();
        }
    }

    public List<GameConfiguration> GetGameConfigurations()
    {
        var result = new List<GameConfiguration>();
        lock (_gate)
        {
            try
            {
                using var conn = Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT Id, Name, ExecutablePath, SettingsJson, CreatedUtc FROM GameConfigurations ORDER BY Name";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    result.Add(new GameConfiguration
                    {
                        Id = reader.GetInt32(0),
                        Name = reader.GetString(1),
                        ExecutablePath = reader.GetString(2),
                        Settings = JsonSerializer.Deserialize<AppSettings>(reader.GetString(3), Json) ?? new AppSettings(),
                        CreatedUtc = DateTime.TryParse(reader.GetString(4), out var dt) ? dt : DateTime.UtcNow
                    });
                }
            }
            catch { /* empty list */ }
        }
        return result;
    }

    public int SaveGameConfiguration(GameConfiguration config)
    {
        lock (_gate)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            if (config.Id > 0)
            {
                cmd.CommandText = "UPDATE GameConfigurations SET Name=$n, ExecutablePath=$e, SettingsJson=$s, CreatedUtc=$c WHERE Id=$id";
                cmd.Parameters.AddWithValue("$id", config.Id);
            }
            else
            {
                cmd.CommandText = "INSERT INTO GameConfigurations(Name, ExecutablePath, SettingsJson, CreatedUtc) VALUES($n, $e, $s, $c); SELECT last_insert_rowid();";
            }
            cmd.Parameters.AddWithValue("$n", config.Name);
            cmd.Parameters.AddWithValue("$e", config.ExecutablePath);
            cmd.Parameters.AddWithValue("$s", JsonSerializer.Serialize(config.Settings, Json));
            cmd.Parameters.AddWithValue("$c", config.CreatedUtc.ToString("O"));
            object? scalar = cmd.ExecuteScalar();
            return scalar is long id && id > 0 ? (int)id : config.Id;
        }
    }

    public void DeleteGameConfiguration(int id)
    {
        lock (_gate)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM GameConfigurations WHERE Id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }
}
