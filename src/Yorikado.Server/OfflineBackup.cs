using System.Text.Json;

namespace Yorikado.Server;

internal static class OfflineBackup
{
    internal const string Usage = "Offline: --backup NEW.ybak --data-dir SOURCE | --verify-backup FILE.ybak | --restore FILE.ybak --data-dir NEW";
    internal static bool IsCommand(string arg) => arg is "--backup" or "--verify-backup" or "--restore";

    private sealed class Refusal(string message) : Exception(message);

    internal static int Run(string[] args)
    {
        if (args is ["--data-dir", var dir, var command, var file]) args = [command, file, "--data-dir", dir];
        if (args is not (["--verify-backup", _] or ["--backup" or "--restore", _, "--data-dir", _]) ||
            args.Any(string.IsNullOrWhiteSpace) || args[1].StartsWith("--") || (args.Length == 4 && args[3].StartsWith("--")))
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }

        try
        {
            var archive = LocalPath(args[1]);
            if (args[0] == "--backup")
            {
                Create(LocalPath(args[3]), archive);
                Console.WriteLine("Backup created and verified. Keep this unencrypted file private.");
                return 0;
            }

            var target = args[0] == "--restore" ? LocalPath(args[3]) : null;
            if (target != null) RequireNew(target);
            using var input = File.OpenRead(archive);
            var contents = BackupArchive.Verify(input);
            if (target == null)
            {
                Console.WriteLine($"Backup verified. Format {contents.Version}, complete file set, SHA-256 and data checks passed.");
                return 0;
            }
            Restore(contents, target);
            Console.WriteLine("Restored to a new directory. Run --setup-operator with that directory before starting.");
            if (contents.Ids.Length > 1)
                Console.WriteLine("Use the new station profiles from the restored directory. Do not run --setup-stations.");
            return 0;
        }
        catch (Refusal refusal)
        {
            Console.Error.WriteLine(refusal.Message);
            return 3;
        }
        catch (Exception error) when (error is JsonException or InvalidDataException or FormatException or OverflowException)
        {
            Console.Error.WriteLine("Unsupported, incomplete or damaged backup or source data. Check version, files and integrity.");
            return 4;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Console.Error.WriteLine("Offline operation failed. Check local paths, archive integrity, permissions, free space and server shutdown.");
            return 3;
        }
    }

    private static FileAttributes? Attributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static string LocalPath(string value)
    {
        string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
        if (OperatingSystem.IsWindows() && (path.StartsWith(@"\\") || path.AsSpan(2).Contains(':') ||
            new DriveInfo(Path.GetPathRoot(path)!).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram)))
            throw new Refusal("Use local disk paths only.");
        // Check from the root down, before opening a file through a junction or symlink.
        var parts = new Stack<string>();
        for (string? p = path; p != null; p = Path.GetDirectoryName(p)) parts.Push(p);
        foreach (var part in parts)
            if ((Attributes(part) & FileAttributes.ReparsePoint) == FileAttributes.ReparsePoint)
                throw new Refusal("Use direct local paths without links or junctions.");
        return path;
    }

    internal static bool HasFile(string directory, string name)
    {
        var attributes = Attributes(Path.Combine(directory, name));
        if (attributes == null) return false;
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new Refusal("Expected a regular local data file.");
        return true;
    }

    private static void RequireNew(string path)
    {
        if (Attributes(path) != null)
            throw new Refusal("Destination already exists. Nothing overwritten. Choose a new, unused name.");
        string? parent = Path.GetDirectoryName(path);
        if (!Directory.Exists(parent)) throw new Refusal("Choose an existing private parent directory.");
        for (string? p = parent; p != null; p = Path.GetDirectoryName(p))
            if (Attributes(Path.Combine(p, BackupArchive.Seven)) != null || Attributes(Path.Combine(p, "operator.json")) != null)
                throw new Refusal("Choose a destination outside all server data folders.");
    }

    // Use the writer's existing exclusive lock. A detached copy may not have a lock file.
    // In that case only our own newly created lock is removed when its handle closes.
    private static FileStream LockStation(string source, string file)
    {
        string name = file + ".lock";
        bool exists = HasFile(source, name);
        try
        {
            return new FileStream(Path.Combine(source, name), exists ? FileMode.Open : FileMode.CreateNew,
                FileAccess.ReadWrite, FileShare.None, 1, exists ? FileOptions.None : FileOptions.DeleteOnClose);
        }
        catch (IOException)
        {
            throw new Refusal("Cannot lock source. Stop the server and other data operations before backup.");
        }
    }

    private static void Create(string source, string archive)
    {
        if (!archive.EndsWith(".ybak", StringComparison.OrdinalIgnoreCase))
            throw new Refusal("Use the .ybak extension for new backups.");
        RequireNew(archive);
        if (!Directory.Exists(source) || !HasFile(source, BackupArchive.Seven))
            throw new Refusal("No saved station 07 data found. Select a stopped, initialized test instance.");

        using var seven = LockStation(source, BackupArchive.Seven);
        bool configured = HasFile(source, "stations.json");
        var accounts = StationAccounts.Load(source);
        if (configured != (accounts != null)) throw new InvalidDataException();
        string[] ids = accounts == null ? ["07"] : StationRoster.FromData(accounts.Stations.Keys);
        var locks = new List<FileStream>();
        try
        {
            foreach (string id in ids.Skip(1))
                locks.Add(LockStation(source, BackupArchive.StationFile(id)));
            WriteNew(source, archive, ids);
        }
        finally
        {
            foreach (var other in locks.AsEnumerable().Reverse()) other.Dispose();
        }
    }

    private static void WriteNew(string source, string archive, string[] ids)
    {
        string temp = archive + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool owned = false;
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                owned = true;
                BackupArchive.Write(output, source, ids);
                output.Flush(true);
                output.Position = 0;
                BackupArchive.Verify(output);
            }
            File.Move(temp, archive, overwrite: false);
            owned = false;
        }
        finally { if (owned) File.Delete(temp); }
    }

    private static void Restore(BackupArchive.Image contents, string target)
    {
        // Prepare a sibling on the same volume. The final rename must fail if anyone claimed the name.
        var stage = Path.Combine(Path.GetDirectoryName(target)!, ".yorikado-stage-" + Guid.NewGuid().ToString("N"));
        if (Attributes(stage) != null) throw new IOException();
        Directory.CreateDirectory(stage);
        bool published = false;
        try
        {
            foreach (var (name, data) in contents.Files)
            {
                using var output = new FileStream(Path.Combine(stage, name), FileMode.CreateNew, FileAccess.Write, FileShare.None);
                output.Write(data);
                output.Flush(true);
            }
            if (contents.Ids.Length > 1) StationAccounts.Create(stage, contents.Ids);
            // Exercise the real startup path before publishing. No reads that expire guest time.
            using (var stations = new StationSet(stage, TimeProvider.System))
            {
                if (!stations.Stores.Select(s => s.Id).SequenceEqual(contents.Ids)) throw new InvalidDataException();
            }
            RequireNew(target);
            Directory.Move(stage, target);
            published = true;
        }
        finally
        {
            if (!published) RemoveStage(stage, contents.Ids);
        }
    }

    // Only files created by the staging operation. Never recurse into an unknown directory.
    private static void RemoveStage(string stage, string[] ids)
    {
        if (!Directory.Exists(stage) || File.GetAttributes(stage).HasFlag(FileAttributes.ReparsePoint)) return;
        string profiles = Path.Combine(stage, "profiles");
        if (Directory.Exists(profiles) && !File.GetAttributes(profiles).HasFlag(FileAttributes.ReparsePoint))
        {
            foreach (string id in ids) File.Delete(Path.Combine(profiles, BackupArchive.StationFile(id)));
            Directory.Delete(profiles);
        }
        foreach (string id in ids)
        {
            var file = Path.Combine(stage, BackupArchive.StationFile(id));
            File.Delete(file);
            File.Delete(file + ".lock");
        }
        foreach (string name in new[] { BackupArchive.Tariff, BackupArchive.Shifts, "stations.json", "stations.json.tmp" })
            File.Delete(Path.Combine(stage, name));
        Directory.Delete(stage);
    }
}
