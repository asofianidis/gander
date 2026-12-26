using System.Formats.Tar;
using System.IO.Compression;
using Microsoft.Data.Sqlite;

namespace Gander.Api.Data;

/// <summary>Copies everything Gander knows into one archive, while it keeps running.</summary>
public static class Backup
{
    /// <summary>Run on the server as "backup > FILE". Leaves the app and its log output out of it, since the archive goes to standard output.</summary>
    /// <returns>The exit code.</returns>
    public static async Task<int> RunAsync()
    {
        var dir = Path.GetFullPath(Environment.GetEnvironmentVariable("GANDER_DATADIR") ?? ".data");
        if (!File.Exists(Path.Combine(dir, "gander.db")))
        {
            await Console.Error.WriteLineAsync($"There is no database in {dir}.");
            return 1;
        }
        if (!Console.IsOutputRedirected)
        {
            await Console.Error.WriteLineAsync("Send the output to a file, such as: backup > gander.tar.gz");
            return 1;
        }
        await using var output = Console.OpenStandardOutput();
        await WriteAsync(dir, output);
        return 0;
    }

    public static async Task WriteAsync(string dir, Stream output)
    {
        // Next to the original, because the copy is just as confidential.
        var copy = Path.Combine(dir, $"backup-{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(dir, "gander.db"), Pooling = false }.ToString()))
            {
                await db.OpenAsync();
                await using var command = db.CreateCommand();
                // Unlike copying the file, this is consistent even while something is being written.
                command.CommandText = "VACUUM INTO $path";
                command.Parameters.AddWithValue("$path", copy);
                await command.ExecuteNonQueryAsync();
            }

            await using var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true);
            await using var tar = new TarWriter(gzip);
            await tar.WriteEntryAsync(copy, "gander.db");
            // Without the keys, the credentials in the database cannot be read.
            foreach (var key in Directory.GetFiles(Path.Combine(dir, "keys"))) await tar.WriteEntryAsync(key, $"keys/{Path.GetFileName(key)}");
        }
        finally
        {
            File.Delete(copy);
        }
    }
}
