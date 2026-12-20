using Microsoft.Data.Sqlite;
using System.IO;
namespace FeniksBagan.Data;

public static class SettingsRepository
{
    public static Dictionary<string,string> GetAll()
    {
        using var c=new SqliteConnection(Database.ConnectionString); c.Open();
        using var q=c.CreateCommand(); q.CommandText="SELECT Key,Value FROM AppSettings";
        using var r=q.ExecuteReader(); var d=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        while(r.Read()) d[r.GetString(0)]=r.GetString(1); return d;
    }
    public static void Save(Dictionary<string,string> values)
    {
        using var c=new SqliteConnection(Database.ConnectionString); c.Open(); using var tx=c.BeginTransaction();
        foreach(var item in values)
        {
            using var q=c.CreateCommand(); q.Transaction=tx;
            q.CommandText="INSERT INTO AppSettings(Key,Value,UpdatedAt) VALUES($k,$v,$t) ON CONFLICT(Key) DO UPDATE SET Value=excluded.Value,UpdatedAt=excluded.UpdatedAt";
            q.Parameters.AddWithValue("$k",item.Key); q.Parameters.AddWithValue("$v",item.Value); q.Parameters.AddWithValue("$t",DateTimeOffset.Now.ToString("O")); q.ExecuteNonQuery();
        }
        tx.Commit();
    }
    public static string BackupDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"FeniksBagan","Backups");
    public static string CreateBackup()
    {
        Directory.CreateDirectory(BackupDirectory);
        var path = Path.Combine(BackupDirectory, $"FeniksBagan_{DateTime.Now:yyyyMMdd_HHmmss_fff}.db");
        try
        {
            using (var source = new SqliteConnection(Database.ConnectionString))
            {
                source.Open();
                using (var pragma = source.CreateCommand()) { pragma.CommandText = "PRAGMA wal_checkpoint(FULL);"; pragma.ExecuteNonQuery(); }
                using var dest = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, ForeignKeys = true }.ToString());
                dest.Open();
                source.BackupDatabase(dest);
            }
            if (!IsValidBackup(path)) throw new InvalidDataException("Резервная копия не прошла проверку целостности и внешних ключей.");
            using (var c = new SqliteConnection(Database.ConnectionString))
            {
                c.Open(); using var q = c.CreateCommand();
                q.CommandText = "INSERT INTO BackupLog(FilePath,CreatedAt,Status,ErrorMessage) VALUES($p,$d,'Success',NULL)";
                q.Parameters.AddWithValue("$p", path); q.Parameters.AddWithValue("$d", DateTimeOffset.Now.ToString("O")); q.ExecuteNonQuery();
            }
            // Retain the newest 30 verified database snapshots; do not prune on a failed backup.
            foreach (var old in Directory.GetFiles(BackupDirectory, "*.db").OrderByDescending(File.GetCreationTimeUtc).Skip(30))
                try { File.Delete(old); } catch (Exception ex) { SystemDiagnosticsRepository.WriteEvent("WARN", "BackupRetention", "Не удалось удалить старую копию " + old, ex); }
            SystemDiagnosticsRepository.WriteEvent("INFO", "Backup", "Создана резервная копия: " + path);
            return path;
        }
        catch (Exception ex)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
            SystemDiagnosticsRepository.WriteEvent("ERROR", "Backup", "Ошибка создания резервной копии", ex);
            try
            {
                using var c = new SqliteConnection(Database.ConnectionString); c.Open(); using var q = c.CreateCommand();
                q.CommandText = "INSERT INTO BackupLog(FilePath,CreatedAt,Status,ErrorMessage) VALUES($p,$d,'Failed',$e)";
                q.Parameters.AddWithValue("$p", path); q.Parameters.AddWithValue("$d", DateTimeOffset.Now.ToString("O")); q.Parameters.AddWithValue("$e", ex.Message); q.ExecuteNonQuery();
            }
            catch { }
            throw;
        }
    }

    public static string? LatestBackup() => Directory.Exists(BackupDirectory)
        ? Directory.GetFiles(BackupDirectory, "*.db").OrderByDescending(File.GetCreationTimeUtc).FirstOrDefault()
        : null;

    public static bool IsValidBackup(string path)
    {
        if (!File.Exists(path)) return false;
        try
        {
            using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, ForeignKeys = true }.ToString());
            c.Open();
            using (var q = c.CreateCommand()) { q.CommandText = "PRAGMA integrity_check;"; if (!string.Equals(Convert.ToString(q.ExecuteScalar()), "ok", StringComparison.OrdinalIgnoreCase)) return false; }
            using (var q = c.CreateCommand()) { q.CommandText = "PRAGMA foreign_key_check;"; using var r = q.ExecuteReader(); if (r.Read()) return false; }
            return true;
        }
        catch { return false; }
    }

    public static string ExportBackup(string destinationPath)
    {
        if (string.IsNullOrWhiteSpace(destinationPath)) throw new ArgumentException("Не указан путь для резервной копии.", nameof(destinationPath));
        var fullPath = Path.GetFullPath(destinationPath);
        var directory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrWhiteSpace(directory)) throw new InvalidOperationException("Не удалось определить папку назначения.");
        Directory.CreateDirectory(directory);
        var staged = Path.Combine(BackupDirectory, $"FeniksBagan_Export_{Guid.NewGuid():N}.db");
        try
        {
            using (var source = new SqliteConnection(Database.ConnectionString))
            {
                source.Open();
                using var dest = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = staged, ForeignKeys = true }.ToString());
                dest.Open(); source.BackupDatabase(dest);
            }
            if (!IsValidBackup(staged)) throw new InvalidDataException("Созданная копия не прошла проверку целостности.");
            File.Copy(staged, fullPath, true);
            if (!IsValidBackup(fullPath)) throw new InvalidDataException("Копия на выбранном носителе не прошла проверку.");
            return fullPath;
        }
        finally { try { if (File.Exists(staged)) File.Delete(staged); } catch { } }
    }

    public static void RestoreLatest()
    {
        var path = LatestBackup() ?? throw new FileNotFoundException("Резервные копии не найдены.");
        RestoreFromFile(path);
    }

    public static void RestoreFromFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) throw new FileNotFoundException("Файл резервной копии не найден.", path);
        // Per policy, never skip a damaged latest backup in favour of an older one.
        if (!IsValidBackup(path)) throw new InvalidDataException("Последняя резервная копия повреждена. Восстановление отменено; более старые копии автоматически не используются.");
        // Preserve the current live database before replacing it.
        var safetyCopy = CreateBackup();
        if (!IsValidBackup(safetyCopy)) throw new InvalidDataException("Не удалось создать контрольную копию текущей базы. Восстановление отменено.");
        var preRestoreDirectory = Path.Combine(BackupDirectory, "PreRestore");
        Directory.CreateDirectory(preRestoreDirectory);
        var preservedSafetyCopy = Path.Combine(preRestoreDirectory, Path.GetFileName(safetyCopy));
        File.Move(safetyCopy, preservedSafetyCopy, true);
        safetyCopy = preservedSafetyCopy;
        var target = new SqliteConnectionStringBuilder(Database.ConnectionString).DataSource;
        using (var c = new SqliteConnection(Database.ConnectionString))
        {
            c.Open(); using var q = c.CreateCommand(); q.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);"; q.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();
        var staged = target + ".restore.tmp";
        try
        {
            File.Copy(path, staged, true);
            if (!IsValidBackup(staged)) throw new InvalidDataException("Проверка временной копии перед заменой не пройдена.");
            // SQLite sidecars must not be replayed against the restored main database.
            foreach (var suffix in new[] { "-wal", "-shm" }) { var sidecar = target + suffix; if (File.Exists(sidecar)) File.Delete(sidecar); }
            File.Move(staged, target, true);
            SqliteConnection.ClearAllPools();
            Database.Initialize();
            SystemDiagnosticsRepository.WriteEvent("WARN", "Restore", "База восстановлена из " + Path.GetFileName(path) + "; контрольная копия: " + Path.GetFileName(safetyCopy));
        }
        catch (Exception ex)
        {
            try
            {
                if (File.Exists(staged)) File.Delete(staged);
                SqliteConnection.ClearAllPools();
                if (File.Exists(safetyCopy))
                {
                    foreach (var suffix in new[] { "-wal", "-shm" }) { var sidecar = target + suffix; if (File.Exists(sidecar)) File.Delete(sidecar); }
                    File.Copy(safetyCopy, target, true);
                    SqliteConnection.ClearAllPools();
                    Database.Initialize();
                }
            }
            catch (Exception rollbackError) { SystemDiagnosticsRepository.WriteEvent("FATAL", "RestoreRollback", "Не удалось вернуть контрольную копию", rollbackError); }
            SystemDiagnosticsRepository.WriteEvent("ERROR", "Restore", "Ошибка восстановления базы; выполнена попытка отката", ex);
            throw;
        }
    }

}
