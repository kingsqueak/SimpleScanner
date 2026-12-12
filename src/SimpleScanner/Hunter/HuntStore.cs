// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using SimpleScanner.Dsp;

namespace SimpleScanner.Hunter;

/// <summary>What the user has made of a frequency the Signal Hunter heard.</summary>
public enum HuntState
{
    /// <summary>Not looked at yet, or looked at and left.</summary>
    New = 0,
    /// <summary>Of no interest: kept, so that it is known and not offered again, but out of the list.</summary>
    Ignored = 1,
    /// <summary>Saved to the stored channels.</summary>
    Saved = 2,
}

/// <summary>
/// One frequency the Signal Hunter has heard, with everything its hits have said about it, added up: when first and last
/// heard, how often and for how long, how strong, the tones or codes and the digital format it carried, and which radios
/// heard it.
/// </summary>
public sealed class HuntHit
{
    /// <summary>The frequency in units of 100 Hz: one row per frequency.</summary>
    public long Key { get; init; }
    public double FrequencyHz { get; set; }
    public Mode Mode { get; set; }
    public double BandwidthHz { get; set; }
    public DateTime FirstHeard { get; set; }
    public DateTime LastHeard { get; set; }
    /// <summary>How many times it was stopped on.</summary>
    public int Times { get; set; }
    /// <summary>How long it was heard in all (the squelch open), in seconds.</summary>
    public double Seconds { get; set; }
    public double PeakDb { get; set; } = -140;
    /// <summary>The tones, codes, NACs, colour codes and RANs heard ("PL 136.5", "CC 7"), each with how many hits carried it.</summary>
    public Dictionary<string, int> Codes { get; set; } = [];
    /// <summary>The digital format last heard on it ("P25", "DMR" …); null for analogue only.</summary>
    public string? Digital { get; set; }
    public bool Encrypted { get; set; }
    /// <summary>A P25 control channel.</summary>
    public bool Control { get; set; }
    /// <summary>The serial numbers of the radios that heard it.</summary>
    public List<string> Radios { get; set; } = [];
    public HuntState State { get; set; }
    public string? Note { get; set; }
    /// <summary>A stored channel's frequency heard with a tone, code or NAC none of the channels there carries.</summary>
    public bool NewCode { get; set; }
    /// <summary>What RadioReference has on this frequency, in words, when the hunter's county data has it.</summary>
    public string? RrMatch { get; set; }

    /// <summary>How many of its latest hits in a row were a steady carrier with nothing on it (<see cref="SignalHit.Steady"/>).</summary>
    public int SteadyVisits { get; set; }

    /// <summary>Heard as a steady carrier with nothing on it the last three times or more: a spur or a carrier left on. A hunt passes it by.</summary>
    public bool Constant => SteadyVisits >= SteadyPasses;

    /// <summary>How many steady visits in a row make a frequency a steady carrier.</summary>
    public const int SteadyPasses = 3;

    /// <summary>The code heard most often, or null for none.</summary>
    public string? MainCode => Codes.Count == 0 ? null : Codes.MaxBy(c => c.Value).Key;

    public static long KeyOf(double hz) => (long)Math.Round(hz / 100);

    internal HuntHit Copy()
    {
        var c = (HuntHit)MemberwiseClone();
        c.Codes = new Dictionary<string, int>(Codes);
        c.Radios = [.. Radios];
        return c;
    }
}

/// <summary>
/// The Signal Hunter's log: every frequency heard that was not known, one row each, in its own database file
/// (<see cref="AppFiles.HunterDatabase"/>, table "hunt_hits"), apart from the stored channels. The rows are held in
/// memory and changed on the caller's thread (the window's); the file is written behind, on a thread of its own, so
/// that a burst of hits never waits on the disk.
/// </summary>
public sealed class HuntStore : IDisposable
{
    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private readonly Dictionary<long, HuntHit> _hits = [];
    private readonly BlockingCollection<(Action<SqliteConnection>? Work, ManualResetEventSlim? Done)> _writes = new();
    private readonly Thread? _writer;
    private readonly string _path;

    /// <summary>The file in the program's folder; <paramref name="path"/> is for tests.</summary>
    public HuntStore(string? path = null)
    {
        _path = path ?? AppFiles.HunterDatabase;
        SqliteConnection? db = null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _path }.ToString());
            db.Open();
            using (var cmd = db.CreateCommand())
            {
                // Another program with the file open (the sqlite3 tool, a second copy of the app) is waited for a while.
                cmd.CommandText = "PRAGMA busy_timeout = 3000;" + Schema;
                cmd.ExecuteNonQuery();
            }
            AddColumns(db);
            Read(db);
            ReadRr(db);
        }
        // Without the file the hunter still works for this run; it only keeps nothing.
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException)
        {
            db?.Dispose();
            db = null;
            Problem = e.Message;
        }
        if (db is null) return;
        _writer = new Thread(() => Write(db)) { IsBackground = true, Name = "hunter database" };
        _writer.Start();
    }

    /// <summary>Why the file could not be opened, or null.</summary>
    public string? Problem { get; }

    /// <summary>The database file.</summary>
    public string FilePath => _path;

    /// <summary>Every frequency in the log.</summary>
    public IReadOnlyCollection<HuntHit> Hits => _hits.Values;

    /// <summary>How many are new (not ignored, not saved).</summary>
    public int NewCount => _hits.Values.Count(h => h.State == HuntState.New);

    /// <summary>The log has changed: rows added, changed or removed.</summary>
    public event Action? Changed;

    public HuntHit? Find(double hz) => _hits.GetValueOrDefault(HuntHit.KeyOf(hz));

    /// <summary>Add a hit to its frequency's row (a new row for a frequency not heard before), and keep it.</summary>
    /// <param name="radio">The serial number of the radio that heard it.</param>
    /// <param name="newCode">It is a stored channel's frequency, heard with a code none of the channels there carries.</param>
    public HuntHit Record(SignalHit hit, string? radio, bool newCode = false)
    {
        long key = HuntHit.KeyOf(hit.FrequencyHz);
        var end = hit.StartUtc + TimeSpan.FromSeconds(hit.ListenSeconds);
        if (!_hits.TryGetValue(key, out var row))
        {
            row = new HuntHit { Key = key, FirstHeard = hit.StartUtc };
            _hits[key] = row;
        }
        row.FrequencyHz = hit.FrequencyHz;
        row.Mode = hit.Mode;
        row.BandwidthHz = hit.BandwidthHz;
        if (end > row.LastHeard) row.LastHeard = end;
        if (hit.StartUtc < row.FirstHeard) row.FirstHeard = hit.StartUtc;
        row.Times++;
        row.SteadyVisits = hit.Steady ? row.SteadyVisits + 1 : 0;
        row.Seconds += hit.HeardSeconds;
        row.PeakDb = Math.Max(row.PeakDb, hit.PeakDb);
        if (hit.CodeText is { } code) row.Codes[code] = row.Codes.GetValueOrDefault(code) + 1;
        if (hit.Digital is { } digital) row.Digital = digital;
        row.Encrypted |= hit.Encrypted;
        row.Control |= hit.Control;
        if (radio is { Length: > 0 } && !row.Radios.Contains(radio)) row.Radios.Add(radio);
        row.NewCode |= newCode;
        row.RrMatch = RrMatcher.Summary(RrMatches(row));
        Keep(row);
        Changed?.Invoke();
        return row;
    }

    // ---- RadioReference's entries ------------------------------------------------------------

    private readonly Dictionary<long, List<RrEntry>> _rr = [];
    private readonly Dictionary<int, (string Name, int Count, DateTime Fetched, bool Complete)> _rrCounties = [];

    /// <summary>The home county (RadioReference's number): its entries come first among matches that are otherwise alike.</summary>
    public int RrHome
    {
        get => _rrHome;
        set
        {
            if (value == _rrHome) return;
            _rrHome = value;
            if (_rr.Count > 0) Rematch();
        }
    }
    private int _rrHome;

    /// <summary>The counties fetched: name, how many frequencies, when, and whether the fetch got through all their lists.</summary>
    public IReadOnlyDictionary<int, (string Name, int Count, DateTime Fetched, bool Complete)> RrCounties => _rrCounties;

    /// <summary>How many of RadioReference's entries are kept.</summary>
    public int RrCount => _rr.Values.Sum(l => l.Count);

    /// <summary>RadioReference's entries on a frequency the log has, likeliest first.</summary>
    public List<RrEntry> RrMatches(HuntHit row)
    {
        var near = new List<RrEntry>();
        for (long k = row.Key - 1; k <= row.Key + 1; k++)
            if (_rr.TryGetValue(k, out var list))
                near.AddRange(list.Where(e => Math.Abs(e.FrequencyHz - row.FrequencyHz) <= RrMatcher.ToleranceHz));
        // The same RadioReference entry fetched for two counties is one match.
        return RrMatcher.Order(row, near.DistinctBy(e => e.Freq.Id), RrHome);
    }

    /// <summary>
    /// Keep a county's fetch. One that got through all its lists replaces what that county had; one stopped by the request
    /// limit adds to it (what was there stays, so that a second run, which costs nothing for what is already kept, carries on).
    /// The log's matches are worked out again.
    /// </summary>
    public void KeepRr(RrFillResult fill)
    {
        if (fill.Complete) RemoveRrLocked(fill.CountyId);
        else
        {
            // Entries fetched again replace their old selves, wherever those were (RadioReference may have moved one).
            var again = fill.Entries.Select(e => e.Freq.Id).ToHashSet();
            foreach (var list in _rr.Values) list.RemoveAll(x => x.CountyId == fill.CountyId && again.Contains(x.Freq.Id));
        }
        foreach (var e in fill.Entries)
        {
            var list = _rr.TryGetValue(HuntHit.KeyOf(e.FrequencyHz), out var l) ? l : _rr[HuntHit.KeyOf(e.FrequencyHz)] = [];
            list.Add(e);
        }
        var now = DateTime.UtcNow;
        _rrCounties[fill.CountyId] = (fill.County, _rr.Values.Sum(l => l.Count(e => e.CountyId == fill.CountyId)), now, fill.Complete);
        var entries = fill.Entries.ToList();
        bool replace = fill.Complete;
        // The writer puts each batch in one transaction of its own.
        Queue(db =>
        {
            if (replace)
            {
                using var del = db.CreateCommand();
                del.CommandText = "DELETE FROM rr_entries WHERE county_id = $c";
                del.Parameters.AddWithValue("$c", fill.CountyId);
                del.ExecuteNonQuery();
            }
            using (var county = db.CreateCommand())
            {
                county.CommandText = "INSERT OR REPLACE INTO rr_counties (county_id, name, complete, fetched) VALUES ($c, $name, $complete, $fetched)";
                county.Parameters.AddWithValue("$c", fill.CountyId);
                county.Parameters.AddWithValue("$name", fill.County);
                county.Parameters.AddWithValue("$complete", fill.Complete ? 1 : 0);
                county.Parameters.AddWithValue("$fetched", new DateTimeOffset(now).ToUnixTimeSeconds());
                county.ExecuteNonQuery();
            }
            using var cmd = db.CreateCommand();
            cmd.CommandText = "INSERT OR REPLACE INTO rr_entries (id, county_id, frequency_hz, county, agency, location, freq, fetched) " +
                              "VALUES ($id, $c, $hz, $county, $agency, $location, $freq, $fetched)";
            var id = cmd.Parameters.Add("$id", SqliteType.Integer);
            var hz = cmd.Parameters.Add("$hz", SqliteType.Real);
            var agency = cmd.Parameters.Add("$agency", SqliteType.Text);
            var location = cmd.Parameters.Add("$location", SqliteType.Text);
            var freq = cmd.Parameters.Add("$freq", SqliteType.Text);
            cmd.Parameters.AddWithValue("$c", fill.CountyId);
            cmd.Parameters.AddWithValue("$county", fill.County);
            cmd.Parameters.AddWithValue("$fetched", new DateTimeOffset(now).ToUnixTimeSeconds());
            foreach (var e in entries)
            {
                id.Value = e.Freq.Id;
                hz.Value = e.FrequencyHz;
                agency.Value = e.Agency;
                location.Value = e.Location;
                freq.Value = JsonSerializer.Serialize(e.Freq, Json);
                cmd.ExecuteNonQuery();
            }
        });
        Rematch();
    }

    /// <summary>Forget what was fetched for a county.</summary>
    public void ForgetRr(int countyId)
    {
        RemoveRrLocked(countyId);
        _rrCounties.Remove(countyId);
        Queue(db =>
        {
            using var del = db.CreateCommand();
            del.CommandText = "DELETE FROM rr_entries WHERE county_id = $c; DELETE FROM rr_counties WHERE county_id = $c";
            del.Parameters.AddWithValue("$c", countyId);
            del.ExecuteNonQuery();
        });
        Rematch();
    }

    private void RemoveRrLocked(int countyId)
    {
        foreach (var list in _rr.Values) list.RemoveAll(e => e.CountyId == countyId);
        foreach (long k in _rr.Where(p => p.Value.Count == 0).Select(p => p.Key).ToList()) _rr.Remove(k);
    }

    /// <summary>Every row's match worked out again (after a fetch, or when the home county changes); the rows that change are kept.</summary>
    public void Rematch()
    {
        bool any = false;
        foreach (var row in _hits.Values)
        {
            string? match = RrMatcher.Summary(RrMatches(row));
            if (match == row.RrMatch) continue;
            row.RrMatch = match;
            Keep(row);
            any = true;
        }
        if (any) Changed?.Invoke();
    }

    private void ReadRr(SqliteConnection db)
    {
        using (var counties = db.CreateCommand())
        {
            counties.CommandText = "SELECT county_id, name, complete, fetched FROM rr_counties";
            using var c = counties.ExecuteReader();
            while (c.Read())
                _rrCounties[c.GetInt32(0)] = (c.GetString(1), 0, DateTimeOffset.FromUnixTimeSeconds(c.GetInt64(3)).UtcDateTime, c.GetInt32(2) != 0);
        }
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT county_id, county, agency, location, freq, fetched FROM rr_entries";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            if (FromJson<RadioReference.RrFreq>(r.GetString(4)) is not { } freq) continue;
            var e = new RrEntry(r.GetInt32(0), r.GetString(1), r.GetString(2), r.GetString(3), freq);
            long key = HuntHit.KeyOf(e.FrequencyHz);
            (_rr.TryGetValue(key, out var list) ? list : _rr[key] = []).Add(e);
            var fetched = DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(5)).UtcDateTime;
            (string Name, int Count, DateTime Fetched, bool Complete) was = _rrCounties.GetValueOrDefault(e.CountyId, (e.County, 0, fetched, true));
            _rrCounties[e.CountyId] = (was.Name, was.Count + 1, fetched > was.Fetched ? fetched : was.Fetched, was.Complete);
        }
    }

    public void SetState(IEnumerable<HuntHit> rows, HuntState state)
    {
        foreach (var row in rows.ToList())
        {
            row.State = state;
            Keep(row);
        }
        Changed?.Invoke();
    }

    public void SetNote(HuntHit row, string? note)
    {
        row.Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        Keep(row);
        Changed?.Invoke();
    }

    public void SetRrMatch(HuntHit row, string? match)
    {
        row.RrMatch = match;
        Keep(row);
        Changed?.Invoke();
    }

    /// <summary>Take these rows out of the log. Heard again, a frequency comes back as new.</summary>
    public void Delete(IEnumerable<HuntHit> rows)
    {
        var keys = rows.Select(r => r.Key).ToList();
        foreach (long k in keys) _hits.Remove(k);
        Queue(db =>
        {
            using var cmd = db.CreateCommand();
            cmd.CommandText = "DELETE FROM hunt_hits WHERE key = $k";
            var p = cmd.Parameters.Add("$k", SqliteType.Integer);
            foreach (long k in keys)
            {
                p.Value = k;
                cmd.ExecuteNonQuery();
            }
        });
        Changed?.Invoke();
    }

    /// <summary>Wait until everything changed so far is in the file (for tests, and before the program ends).</summary>
    public void Flush(int milliseconds = 5000)
    {
        if (_writer is null) return;
        var done = new ManualResetEventSlim();
        if (Add((null, done))) done.Wait(milliseconds);
    }

    public void Dispose()
    {
        _writes.CompleteAdding();
        _writer?.Join(5000);
    }

    // ---- the file -----------------------------------------------------------------------------

    private const string Columns =
        "key, frequency_hz, mode, bandwidth_hz, first_heard, last_heard, times, seconds, peak_db, codes, digital, encrypted, control, radios, state, note, new_code, rr_match, steady";

    // hunt_hits: one row per frequency (key: the frequency in units of 100 Hz); times in seconds since 1970 (UTC); codes a
    // JSON object of code and count, radios a JSON list. rr_entries: what was fetched from RadioReference for the hunter,
    // one row per RadioReference frequency (its id) and county fetched for, the frequency itself as JSON. (rr_freqs was its
    // first shape, never written.)
    private const string Schema = """
        CREATE TABLE IF NOT EXISTS hunt_hits (
            key INTEGER PRIMARY KEY, frequency_hz REAL NOT NULL, mode TEXT NOT NULL, bandwidth_hz REAL NOT NULL,
            first_heard INTEGER NOT NULL, last_heard INTEGER NOT NULL, times INTEGER NOT NULL, seconds REAL NOT NULL,
            peak_db REAL NOT NULL, codes TEXT NOT NULL DEFAULT '{}', digital TEXT, encrypted INTEGER NOT NULL DEFAULT 0,
            control INTEGER NOT NULL DEFAULT 0, radios TEXT NOT NULL DEFAULT '[]', state INTEGER NOT NULL DEFAULT 0, note TEXT,
            new_code INTEGER NOT NULL DEFAULT 0, rr_match TEXT, steady INTEGER NOT NULL DEFAULT 0);
        DROP TABLE IF EXISTS rr_freqs;
        CREATE TABLE IF NOT EXISTS rr_entries (
            id INTEGER NOT NULL, county_id INTEGER NOT NULL, frequency_hz REAL NOT NULL, county TEXT NOT NULL, agency TEXT NOT NULL,
            location TEXT NOT NULL, freq TEXT NOT NULL, fetched INTEGER NOT NULL, PRIMARY KEY (id, county_id));
        CREATE INDEX IF NOT EXISTS rr_entries_frequency ON rr_entries (frequency_hz);
        CREATE TABLE IF NOT EXISTS rr_counties (
            county_id INTEGER PRIMARY KEY, name TEXT NOT NULL, complete INTEGER NOT NULL, fetched INTEGER NOT NULL);
        """;

    // A file from an earlier build lacks the columns added since: they are added, empty.
    private static void AddColumns(SqliteConnection db)
    {
        var have = new HashSet<string>();
        using (var info = db.CreateCommand())
        {
            info.CommandText = "PRAGMA table_info(hunt_hits)";
            using var r = info.ExecuteReader();
            while (r.Read()) have.Add(r.GetString(1));
        }
        foreach (var (name, type) in new[] { ("steady", "INTEGER NOT NULL DEFAULT 0") })
        {
            if (have.Contains(name)) continue;
            using var add = db.CreateCommand();
            add.CommandText = $"ALTER TABLE hunt_hits ADD COLUMN {name} {type}";
            add.ExecuteNonQuery();
        }
    }

    private void Read(SqliteConnection db)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = $"SELECT {Columns} FROM hunt_hits";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var row = new HuntHit
            {
                Key = r.GetInt64(0),
                FrequencyHz = r.GetDouble(1),
                Mode = Enum.TryParse<Mode>(r.GetString(2), out var m) ? m : Mode.Nfm,
                BandwidthHz = r.GetDouble(3),
                FirstHeard = DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(4)).UtcDateTime,
                LastHeard = DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(5)).UtcDateTime,
                Times = r.GetInt32(6),
                Seconds = r.GetDouble(7),
                PeakDb = r.GetDouble(8),
                Codes = FromJson<Dictionary<string, int>>(r.GetString(9)) ?? [],
                Digital = r.IsDBNull(10) ? null : r.GetString(10),
                Encrypted = r.GetInt32(11) != 0,
                Control = r.GetInt32(12) != 0,
                Radios = FromJson<List<string>>(r.GetString(13)) ?? [],
                State = (HuntState)Math.Clamp(r.GetInt32(14), 0, 2),
                Note = r.IsDBNull(15) ? null : r.GetString(15),
                NewCode = r.GetInt32(16) != 0,
                RrMatch = r.IsDBNull(17) ? null : r.GetString(17),
                SteadyVisits = r.GetInt32(18),
            };
            _hits[row.Key] = row;
        }
    }

    private static T? FromJson<T>(string text)
    {
        try { return JsonSerializer.Deserialize<T>(text, Json); }
        catch (JsonException) { return default; }
    }

    // The row as it stands now goes to the file.
    private void Keep(HuntHit row)
    {
        var c = row.Copy();
        Queue(db =>
        {
            using var cmd = db.CreateCommand();
            string[] names = Columns.Split(", ");
            cmd.CommandText = $"INSERT OR REPLACE INTO hunt_hits ({Columns}) VALUES ({string.Join(", ", names.Select(n => "$" + n))})";
            object?[] values =
            [
                c.Key, c.FrequencyHz, c.Mode.ToString(), c.BandwidthHz, new DateTimeOffset(c.FirstHeard).ToUnixTimeSeconds(),
                new DateTimeOffset(c.LastHeard).ToUnixTimeSeconds(), c.Times, c.Seconds, c.PeakDb, JsonSerializer.Serialize(c.Codes, Json),
                c.Digital, c.Encrypted ? 1 : 0, c.Control ? 1 : 0, JsonSerializer.Serialize(c.Radios, Json), (int)c.State, c.Note,
                c.NewCode ? 1 : 0, c.RrMatch, c.SteadyVisits,
            ];
            for (int i = 0; i < names.Length; i++) cmd.Parameters.AddWithValue("$" + names[i], values[i] ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        });
    }

    private bool Queue(Action<SqliteConnection> work) => Add((work, null));

    private bool Add((Action<SqliteConnection>? Work, ManualResetEventSlim? Done) item)
    {
        if (_writer is null || _writes.IsAddingCompleted) return false;
        try
        {
            _writes.Add(item);
            return true;
        }
        catch (InvalidOperationException) { return false; }
    }

    // The writer: what has queued up goes in one transaction, so that a burst costs one write to the disk.
    private void Write(SqliteConnection db)
    {
        try
        {
            var batch = new List<(Action<SqliteConnection>? Work, ManualResetEventSlim? Done)>();
            while (!_writes.IsCompleted)
            {
                if (!_writes.TryTake(out var first, Timeout.Infinite)) continue;
                batch.Add(first);
                while (batch.Count < 500 && _writes.TryTake(out var more)) batch.Add(more);
                // A write that fails is tried once more after a moment (the file busy, say); then the batch is given up.
                for (int attempt = 1; attempt <= 2; attempt++)
                {
                    try
                    {
                        using var tx = db.BeginTransaction();
                        foreach (var (work, _) in batch) work?.Invoke(db);
                        tx.Commit();
                        break;
                    }
                    catch (Exception e) when (e is SqliteException or InvalidOperationException or IOException)
                    {
                        Console.Error.WriteLine($"hunter database: {e.Message}{(attempt == 1 ? "; trying again" : "; not written")}");
                        if (attempt == 1) Thread.Sleep(500);
                    }
                }
                // Whoever waits for these to be written may go on.
                foreach (var (_, done) in batch) done?.Set();
                batch.Clear();
            }
        }
        catch (InvalidOperationException) { }       // completed while waiting
        finally { db.Dispose(); }
    }
}
