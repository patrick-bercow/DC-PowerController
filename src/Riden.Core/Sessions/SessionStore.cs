using System.Globalization;
using Microsoft.Data.Sqlite;
using Riden.Core.Models;

namespace Riden.Core.Sessions;

/// <summary>Local SQLite store for auto-recorded sessions. One connection is opened per operation for simplicity and safety.</summary>
public sealed class SessionStore
{
    private readonly string _connectionString;
    private readonly object _initializeGate = new();
    private bool _initialized;

    public string DatabasePath { get; }

    public SessionStore(string? databasePath = null)
    {
        DatabasePath = databasePath ?? Path.Combine(Storage.AppDataStore.DirectoryPath, "sessions.db");
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
        }.ToString();
    }

    public void Initialize()
    {
        if (_initialized) return;
        lock (_initializeGate)
        {
            if (_initialized) return;
            var directory = Path.GetDirectoryName(DatabasePath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE IF NOT EXISTS Sessions (
                    Id TEXT PRIMARY KEY,
                    Name TEXT NOT NULL,
                    StartedAt TEXT NOT NULL,
                    EndedAt TEXT NULL,
                    DeviceName TEXT NOT NULL,
                    SerialNumber TEXT NOT NULL,
                    Firmware TEXT NOT NULL,
                    ModelId TEXT NOT NULL,
                    Operator TEXT NOT NULL,
                    Tags TEXT NOT NULL,
                    Notes TEXT NOT NULL,
                    BatteryProfileId TEXT NULL,
                    BatteryProfileName TEXT NOT NULL DEFAULT '',
                    SampleCount INTEGER NOT NULL,
                    DurationSeconds REAL NOT NULL,
                    PeakPowerWatts REAL NOT NULL,
                    EnergyWh REAL NOT NULL,
                    AlarmCount INTEGER NOT NULL
                );
                CREATE TABLE IF NOT EXISTS Samples (
                    SessionId TEXT NOT NULL,
                    ReadNumber INTEGER NOT NULL,
                    Timestamp TEXT NOT NULL,
                    SetVoltage REAL NOT NULL,
                    SetCurrent REAL NOT NULL,
                    OutputVoltage REAL NOT NULL,
                    OutputCurrent REAL NOT NULL,
                    OutputPower REAL NOT NULL,
                    InputVoltage REAL NOT NULL,
                    SystemTemperatureC REAL NOT NULL,
                    Regulation INTEGER NOT NULL,
                    Protection INTEGER NOT NULL,
                    OutputEnabled INTEGER NOT NULL,
                    BatteryAh REAL NOT NULL,
                    BatteryWh REAL NOT NULL,
                    BatteryVoltage REAL NOT NULL DEFAULT 0,
                    BatteryTemperatureC REAL NULL,
                    BatteryConnected INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY (SessionId, ReadNumber)
                );
                CREATE TABLE IF NOT EXISTS Events (
                    SessionId TEXT NOT NULL,
                    Sequence INTEGER NOT NULL,
                    Timestamp TEXT NOT NULL,
                    Kind TEXT NOT NULL,
                    Message TEXT NOT NULL,
                    PRIMARY KEY (SessionId, Sequence)
                );
                """;
            command.ExecuteNonQuery();
            EnsureSampleColumns(connection);
            EnsureSessionColumns(connection);
            _initialized = true;
        }
    }

    private static void EnsureSampleColumns(SqliteConnection connection)
    {
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var info = connection.CreateCommand())
        {
            info.CommandText = "PRAGMA table_info(Samples);";
            using var reader = info.ExecuteReader();
            while (reader.Read()) columns.Add(reader.GetString(1));
        }
        var additions = new (string Name, string Definition)[]
        {
            ("BatteryVoltage", "REAL NOT NULL DEFAULT 0"),
            ("BatteryTemperatureC", "REAL NULL"),
            ("BatteryConnected", "INTEGER NOT NULL DEFAULT 0"),
        };
        foreach (var (name, definition) in additions)
        {
            if (columns.Contains(name)) continue;
            using var alter = connection.CreateCommand();
            alter.CommandText = $"ALTER TABLE Samples ADD COLUMN {name} {definition};";
            alter.ExecuteNonQuery();
        }
    }

    private static void EnsureSessionColumns(SqliteConnection connection)
    {
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var info = connection.CreateCommand())
        {
            info.CommandText = "PRAGMA table_info(Sessions);";
            using var reader = info.ExecuteReader();
            while (reader.Read()) columns.Add(reader.GetString(1));
        }
        var additions = new (string Name, string Definition)[]
        {
            ("BatteryProfileId", "TEXT NULL"),
            ("BatteryProfileName", "TEXT NOT NULL DEFAULT ''"),
        };
        foreach (var (name, definition) in additions)
        {
            if (columns.Contains(name)) continue;
            using var alter = connection.CreateCommand();
            alter.CommandText = $"ALTER TABLE Sessions ADD COLUMN {name} {definition};";
            alter.ExecuteNonQuery();
        }
    }

    public void SaveSession(SessionRecord session)
    {
        EnsureInitialized();
        var stats = SessionStatisticsCalculator.Calculate(session);
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                INSERT OR REPLACE INTO Sessions
                (Id, Name, StartedAt, EndedAt, DeviceName, SerialNumber, Firmware, ModelId, Operator, Tags, Notes,
                 BatteryProfileId, BatteryProfileName, SampleCount, DurationSeconds, PeakPowerWatts, EnergyWh, AlarmCount)
                VALUES ($id,$name,$started,$ended,$device,$serial,$firmware,$model,$operator,$tags,$notes,$bpid,$bpname,
                        $samples,$duration,$peak,$energy,$alarms);
                DELETE FROM Samples WHERE SessionId = $id;
                DELETE FROM Events WHERE SessionId = $id;
                """;
            command.Parameters.AddWithValue("$id", session.Id.ToString("D"));
            command.Parameters.AddWithValue("$name", session.Name);
            command.Parameters.AddWithValue("$started", ToText(session.StartedAt));
            command.Parameters.AddWithValue("$ended", session.EndedAt.HasValue ? ToText(session.EndedAt.Value) : DBNull.Value);
            command.Parameters.AddWithValue("$device", session.DeviceName);
            command.Parameters.AddWithValue("$serial", session.SerialNumber);
            command.Parameters.AddWithValue("$firmware", session.Firmware);
            command.Parameters.AddWithValue("$model", session.ModelId);
            command.Parameters.AddWithValue("$operator", session.Operator);
            command.Parameters.AddWithValue("$tags", session.Tags);
            command.Parameters.AddWithValue("$notes", session.Notes);
            command.Parameters.AddWithValue("$bpid", session.BatteryProfileId.HasValue
                ? session.BatteryProfileId.Value.ToString("D") : DBNull.Value);
            command.Parameters.AddWithValue("$bpname", session.BatteryProfileName ?? "");
            command.Parameters.AddWithValue("$samples", stats.SampleCount);
            command.Parameters.AddWithValue("$duration", stats.DurationSeconds);
            command.Parameters.AddWithValue("$peak", stats.PeakPowerWatts);
            command.Parameters.AddWithValue("$energy", stats.EnergyWh);
            command.Parameters.AddWithValue("$alarms", stats.AlarmSamples);
            command.ExecuteNonQuery();
        }

        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO Samples
                (SessionId, ReadNumber, Timestamp, SetVoltage, SetCurrent, OutputVoltage, OutputCurrent, OutputPower,
                 InputVoltage, SystemTemperatureC, Regulation, Protection, OutputEnabled, BatteryAh, BatteryWh,
                 BatteryVoltage, BatteryTemperatureC, BatteryConnected)
                VALUES ($sid,$n,$time,$sv,$si,$ov,$oi,$op,$vin,$temp,$mode,$prot,$on,$ah,$wh,$bv,$bt,$bc);
                """;
            var p = command.Parameters;
            p.Add("$sid", SqliteType.Text);
            p.Add("$n", SqliteType.Integer);
            p.Add("$time", SqliteType.Text);
            p.Add("$sv", SqliteType.Real);
            p.Add("$si", SqliteType.Real);
            p.Add("$ov", SqliteType.Real);
            p.Add("$oi", SqliteType.Real);
            p.Add("$op", SqliteType.Real);
            p.Add("$vin", SqliteType.Real);
            p.Add("$temp", SqliteType.Real);
            p.Add("$mode", SqliteType.Integer);
            p.Add("$prot", SqliteType.Integer);
            p.Add("$on", SqliteType.Integer);
            p.Add("$ah", SqliteType.Real);
            p.Add("$wh", SqliteType.Real);
            p.Add("$bv", SqliteType.Real);
            p.Add("$bt", SqliteType.Real);
            p.Add("$bc", SqliteType.Integer);
            foreach (var s in session.Samples)
            {
                p["$sid"].Value = session.Id.ToString("D");
                p["$n"].Value = s.ReadNumber;
                p["$time"].Value = ToText(s.Timestamp);
                p["$sv"].Value = s.SetVoltage;
                p["$si"].Value = s.SetCurrent;
                p["$ov"].Value = s.OutputVoltage;
                p["$oi"].Value = s.OutputCurrent;
                p["$op"].Value = s.OutputPower;
                p["$vin"].Value = s.InputVoltage;
                p["$temp"].Value = s.SystemTemperatureC;
                p["$mode"].Value = (int)s.Regulation;
                p["$prot"].Value = (int)s.Protection;
                p["$on"].Value = s.OutputEnabled ? 1 : 0;
                p["$ah"].Value = s.BatteryAh;
                p["$wh"].Value = s.BatteryWh;
                p["$bv"].Value = s.BatteryVoltage;
                p["$bt"].Value = s.BatteryTemperatureC.HasValue ? s.BatteryTemperatureC.Value : DBNull.Value;
                p["$bc"].Value = s.BatteryConnected ? 1 : 0;
                command.ExecuteNonQuery();
            }
        }

        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO Events (SessionId, Sequence, Timestamp, Kind, Message)
                VALUES ($sid,$seq,$time,$kind,$message);
                """;
            var p = command.Parameters;
            p.Add("$sid", SqliteType.Text);
            p.Add("$seq", SqliteType.Integer);
            p.Add("$time", SqliteType.Text);
            p.Add("$kind", SqliteType.Text);
            p.Add("$message", SqliteType.Text);
            var seq = 0;
            foreach (var ev in session.Events)
            {
                p["$sid"].Value = session.Id.ToString("D");
                p["$seq"].Value = seq++;
                p["$time"].Value = ToText(ev.Timestamp);
                p["$kind"].Value = ev.Kind;
                p["$message"].Value = ev.Message;
                command.ExecuteNonQuery();
            }
        }

        transaction.Commit();
    }

    public List<SessionSummary> GetSummaries()
    {
        EnsureInitialized();
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Id, Name, StartedAt, EndedAt, DeviceName, SerialNumber, Firmware, Operator, Tags, Notes,
                   SampleCount, DurationSeconds, PeakPowerWatts, EnergyWh, AlarmCount
            FROM Sessions ORDER BY StartedAt DESC;
            """;
        var result = new List<SessionSummary>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result.Add(new SessionSummary(
                Guid.Parse(reader.GetString(0)),
                reader.GetString(1),
                FromText(reader.GetString(2)),
                reader.IsDBNull(3) ? null : FromText(reader.GetString(3)),
                reader.GetString(4),
                reader.GetString(5),
                reader.GetString(6),
                reader.GetString(7),
                reader.GetString(8),
                reader.GetString(9),
                reader.GetInt32(10),
                reader.GetDouble(11),
                reader.GetDouble(12),
                reader.GetDouble(13),
                reader.GetInt32(14)));
        }
        return result;
    }

    public SessionRecord? LoadSession(Guid id)
    {
        EnsureInitialized();
        using var connection = Open();
        SessionRecord? session = null;
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT Name, StartedAt, EndedAt, DeviceName, SerialNumber, Firmware, ModelId, Operator, Tags, Notes,
                       BatteryProfileId, BatteryProfileName
                FROM Sessions WHERE Id = $id;
                """;
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            using var reader = command.ExecuteReader();
            if (!reader.Read()) return null;
            session = new SessionRecord
            {
                Id = id,
                Name = reader.GetString(0),
                StartedAt = FromText(reader.GetString(1)),
                EndedAt = reader.IsDBNull(2) ? null : FromText(reader.GetString(2)),
                DeviceName = reader.GetString(3),
                SerialNumber = reader.GetString(4),
                Firmware = reader.GetString(5),
                ModelId = reader.GetString(6),
                Operator = reader.GetString(7),
                Tags = reader.GetString(8),
                Notes = reader.GetString(9),
                BatteryProfileId = reader.IsDBNull(10) ? null : Guid.Parse(reader.GetString(10)),
                BatteryProfileName = reader.IsDBNull(11) ? "" : reader.GetString(11),
            };
        }

        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT ReadNumber, Timestamp, SetVoltage, SetCurrent, OutputVoltage, OutputCurrent, OutputPower,
                       InputVoltage, SystemTemperatureC, Regulation, Protection, OutputEnabled, BatteryAh, BatteryWh,
                       BatteryVoltage, BatteryTemperatureC, BatteryConnected
                FROM Samples WHERE SessionId = $id ORDER BY ReadNumber;
                """;
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                session.Samples.Add(new SampleRecord(
                    reader.GetInt32(0),
                    FromText(reader.GetString(1)),
                    reader.GetDouble(4),
                    reader.GetDouble(5),
                    reader.GetDouble(6),
                    reader.GetDouble(7),
                    reader.GetDouble(2),
                    reader.GetDouble(3),
                    reader.GetDouble(8),
                    (RegulationMode)reader.GetInt32(9),
                    (ProtectionState)reader.GetInt32(10),
                    reader.GetInt32(11) != 0,
                    reader.GetDouble(12),
                    reader.GetDouble(13),
                    reader.GetDouble(14),
                    reader.IsDBNull(15) ? null : (int?)Math.Round(reader.GetDouble(15)),
                    reader.GetInt32(16) != 0));
            }
        }

        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT Timestamp, Kind, Message FROM Events WHERE SessionId = $id ORDER BY Sequence;";
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            using var reader = command.ExecuteReader();
            while (reader.Read())
                session.Events.Add(new SessionEvent(FromText(reader.GetString(0)), reader.GetString(1), reader.GetString(2)));
        }
        return session;
    }

    public List<SessionRecord> LoadSessionsForBatteryProfile(Guid profileId)
    {
        EnsureInitialized();
        var ids = new List<Guid>();
        using (var connection = Open())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT Id FROM Sessions WHERE BatteryProfileId = $pid ORDER BY StartedAt ASC;";
            command.Parameters.AddWithValue("$pid", profileId.ToString("D"));
            using var reader = command.ExecuteReader();
            while (reader.Read()) ids.Add(Guid.Parse(reader.GetString(0)));
        }
        var result = new List<SessionRecord>();
        foreach (var id in ids)
        {
            var session = LoadSession(id);
            if (session is not null) result.Add(session);
        }
        return result;
    }

    public void UpdateSessionInfo(Guid id, string name, string operatorName, string tags, string notes)
    {
        EnsureInitialized();
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE Sessions SET Name=$name, Operator=$op, Tags=$tags, Notes=$notes WHERE Id=$id;";
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$op", operatorName);
        command.Parameters.AddWithValue("$tags", tags);
        command.Parameters.AddWithValue("$notes", notes);
        command.Parameters.AddWithValue("$id", id.ToString("D"));
        command.ExecuteNonQuery();
    }

    public void DeleteSession(Guid id)
    {
        EnsureInitialized();
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            DELETE FROM Samples WHERE SessionId = $id;
            DELETE FROM Events WHERE SessionId = $id;
            DELETE FROM Sessions WHERE Id = $id;
            """;
        command.Parameters.AddWithValue("$id", id.ToString("D"));
        command.ExecuteNonQuery();
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private void EnsureInitialized() => Initialize();

    private static string ToText(DateTimeOffset value) => value.ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset FromText(string value)
        => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
