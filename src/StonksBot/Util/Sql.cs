using Microsoft.Data.Sqlite;

namespace StonksBot.Util;

public static class Sql
{
    public static async Task ExecuteNonQueryAsync(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync();
    }
}
