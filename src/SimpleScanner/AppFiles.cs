// SPDX-License-Identifier: GPL-3.0-or-later
// SPDX-FileCopyrightText: 2026 KC2RGW Chris

namespace SimpleScanner;

/// <summary>Where the program keeps what it stores, beside the settings.</summary>
public static class AppFiles
{
    /// <summary>The environment variable that names another folder for the settings and the database, for trying things without touching the real ones.</summary>
    public const string FolderVariable = "SIMPLESCANNER_DATA";

    /// <summary>Application Support/SimpleScanner (macOS), unless <see cref="FolderVariable"/> names another folder.</summary>
    public static string Folder { get; } =
        Environment.GetEnvironmentVariable(FolderVariable) is { Length: > 0 } other
            ? Path.GetFullPath(other)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SimpleScanner");

    /// <summary>
    /// The one database (SQLite): the stored channels, and what has been fetched from RadioReference.
    /// It is there whether or not a RadioReference account is used.
    /// </summary>
    public static string Database { get; } = Path.Combine(Folder, "simplescanner.db");

    /// <summary>
    /// The Signal Hunter's own database (SQLite): what it has heard, and the frequencies fetched from RadioReference for it.
    /// Kept apart from <see cref="Database"/>: nothing of it reaches the stored channels until the user saves it there.
    /// </summary>
    public static string HunterDatabase { get; } = Path.Combine(Folder, "hunter.db");

    /// <summary>The stored channels as they were kept before the database: read once, into it.</summary>
    public static string OldChannels { get; } = Path.Combine(Folder, "memories.json");
    /// <summary>What <see cref="OldChannels"/> is renamed to once its channels are in the database.</summary>
    public static string OldChannelsKept { get; } = Path.Combine(Folder, "memories.json.moved-into-database");
    private static string OldDatabase { get; } = Path.Combine(Folder, "radioreference.db");

    /// <summary>
    /// Bring what earlier versions kept into the one database: the RadioReference answers (the file
    /// is renamed) and the channels of memories.json (read in, and the file put aside under another name).
    /// </summary>
    /// <returns>The stored channels.</returns>
    public static MemoryStore OpenStore() => OpenStore(Database, OldDatabase, OldChannels, OldChannelsKept);

    internal static MemoryStore OpenStore(string database, string oldDatabase, string oldChannels, string oldChannelsKept)
    {
        try
        {
            if (!File.Exists(database) && File.Exists(oldDatabase)) File.Move(oldDatabase, database);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        var store = MemoryStore.Load(database);
        try
        {
            // Never migrate into a store whose database could not be read: it is faulted and refuses to save.
            if (!store.LoadFailed && File.Exists(oldChannels))
            {
                var read = store.AddFromJson(oldChannels);
                if (!read.Succeeded)
                {
                    // Leave the unreadable file exactly where it is; it is not a successful migration.
                    store.NoteLegacyImportError(read.Error ?? "The legacy channel file could not be read.");
                    return store;
                }
                store.NoteLegacyImportError(null);
                // Put aside only once the channels are safely in the database. Never overwrite a kept copy.
                if (store.Save()) KeepLegacy(oldChannels, oldChannelsKept);
                else store.NoteLegacyImportError("The legacy channels were read but could not be moved into the database: "
                    + (store.SaveError ?? store.LoadError ?? "the database could not be written."));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return store;
    }

    private static void KeepLegacy(string oldChannels, string keptPath)
    {
        string target = keptPath;
        if (File.Exists(target) || Directory.Exists(target)) target = UniquePath(keptPath);
        File.Move(oldChannels, target, overwrite: false);
    }

    private static string UniquePath(string path)
    {
        string folder = Path.GetDirectoryName(path)!;
        string name = Path.GetFileName(path);
        while (true)
        {
            string candidate = Path.Combine(folder, $"{name}-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }
    }
}
