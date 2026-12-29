using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Data.SQLite;

namespace KinectSuite.Core.Data
{
    /// <summary>
    /// A real, queryable SQLite database at <c>%AppData%\KinectSuite\kinectsuite.db</c> -
    /// the "db I can access with SQL" layer. This is the first genuinely external
    /// dependency in the project (`System.Data.SQLite.Core` from NuGet) - everything
    /// else in Kinect Suite deliberately avoids third-party packages, but there's no
    /// honest way to offer real SQL without a real SQL engine. See
    /// docs/DATA_AND_AUTOMATION.md for the full picture, including how to remove this
    /// feature if you don't want the dependency.
    ///
    /// Design: rather than rewriting <see cref="Achievements"/> and
    /// <see cref="Fitness.WorkoutHistory"/> to use SQLite as their primary store (a much
    /// bigger, riskier change to code that already works), this database is a
    /// **read-oriented mirror**: call <see cref="SyncFromCsv"/> to (re)populate it from
    /// the existing `scores.csv` / `workout_history.csv` / `achievements_state.csv`
    /// files, then run arbitrary SQL against it - joins, aggregates, whatever the
    /// built-in Achievements/Leaderboard pages don't expose. Nothing you `INSERT`,
    /// `UPDATE`, or `DROP` here feeds back into the game - it's a sandbox for your own
    /// analysis, not a second copy of the source of truth. Feel free to create your own
    /// tables in it too; `SyncFromCsv` only ever touches its own four tables.
    /// </summary>
    public static class Database
    {
        public static string DbPath =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KinectSuite", "kinectsuite.db");

        private static string ConnectionString => $"Data Source={DbPath};Version=3;";

        public static void EnsureCreated()
        {
            var dir = Path.GetDirectoryName(DbPath);
            if (dir != null && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
            if (!File.Exists(DbPath)) SQLiteConnection.CreateFile(DbPath);

            using (var conn = Open())
            {
                Exec(conn, @"CREATE TABLE IF NOT EXISTS scores (
                    played_at TEXT, game_name TEXT, score INTEGER, player_name TEXT)");
                Exec(conn, @"CREATE TABLE IF NOT EXISTS workouts (
                    started_at TEXT, exercise_name TEXT, reps INTEGER, duration_seconds REAL, calories REAL)");
                Exec(conn, @"CREATE TABLE IF NOT EXISTS badges_unlocked (badge_id TEXT PRIMARY KEY)");
                Exec(conn, @"CREATE TABLE IF NOT EXISTS achievement_totals (
                    key TEXT PRIMARY KEY, value TEXT)");
            }
        }

        /// <summary>Wipes and reloads the four mirror tables from the current CSV files -
        /// call this (e.g. from the Data Explorer page's "Sync" button) any time you want
        /// fresh data to query. Safe to call repeatedly; it never touches tables you
        /// create yourself.</summary>
        public static void SyncFromCsv()
        {
            EnsureCreated();
            using (var conn = Open())
            using (var tx = conn.BeginTransaction())
            {
                Exec(conn, "DELETE FROM scores");
                foreach (var s in Achievements.LoadAllScores())
                {
                    ExecParams(conn, "INSERT INTO scores (played_at, game_name, score, player_name) VALUES (@p,@g,@s,@n)",
                        ("@p", s.PlayedAt.ToString("o")), ("@g", s.GameName), ("@s", s.Score), ("@n", s.PlayerName));
                }

                Exec(conn, "DELETE FROM workouts");
                foreach (var w in Fitness.WorkoutHistory.LoadAll())
                {
                    ExecParams(conn, "INSERT INTO workouts (started_at, exercise_name, reps, duration_seconds, calories) VALUES (@p,@e,@r,@d,@c)",
                        ("@p", w.StartedAt.ToString("o")), ("@e", w.ExerciseName), ("@r", w.Reps), ("@d", w.Duration.TotalSeconds), ("@c", w.EstimatedCalories));
                }

                Exec(conn, "DELETE FROM badges_unlocked");
                foreach (var id in Achievements.UnlockedBadgeIds)
                    ExecParams(conn, "INSERT INTO badges_unlocked (badge_id) VALUES (@id)", ("@id", id));

                Exec(conn, "DELETE FROM achievement_totals");
                ExecParams(conn, "INSERT INTO achievement_totals (key, value) VALUES ('xp', @v)", ("@v", Achievements.TotalXp.ToString()));
                ExecParams(conn, "INSERT INTO achievement_totals (key, value) VALUES ('level', @v)", ("@v", Achievements.Level.ToString()));
                ExecParams(conn, "INSERT INTO achievement_totals (key, value) VALUES ('duelsPlayed', @v)", ("@v", Achievements.DuelsPlayed.ToString()));
                ExecParams(conn, "INSERT INTO achievement_totals (key, value) VALUES ('duelsWon', @v)", ("@v", Achievements.DuelsWon.ToString()));
                ExecParams(conn, "INSERT INTO achievement_totals (key, value) VALUES ('streak', @v)", ("@v", Achievements.CurrentStreak.ToString()));

                tx.Commit();
            }
        }

        /// <summary>Runs arbitrary SQL and returns a result table (for SELECT/PRAGMA) or
        /// a one-row/one-column table reporting rows affected (for INSERT/UPDATE/DELETE/
        /// DDL). Throws <see cref="SQLiteException"/> on invalid SQL - callers (the Data
        /// Explorer page) should catch this and show the message rather than crash, since
        /// this runs whatever the user just typed.</summary>
        public static DataTable RunQuery(string sql)
        {
            EnsureCreated();
            using (var conn = Open())
            {
                string trimmed = sql.TrimStart();
                bool isReadStatement = trimmed.StartsWith("select", StringComparison.OrdinalIgnoreCase)
                    || trimmed.StartsWith("pragma", StringComparison.OrdinalIgnoreCase)
                    || trimmed.StartsWith("explain", StringComparison.OrdinalIgnoreCase)
                    || trimmed.StartsWith("with", StringComparison.OrdinalIgnoreCase);

                if (isReadStatement)
                {
                    var table = new DataTable();
                    using (var cmd = new SQLiteCommand(sql, conn))
                    using (var adapter = new SQLiteDataAdapter(cmd))
                        adapter.Fill(table);
                    return table;
                }

                using (var cmd = new SQLiteCommand(sql, conn))
                {
                    int affected = cmd.ExecuteNonQuery();
                    var result = new DataTable();
                    result.Columns.Add("rows_affected", typeof(int));
                    result.Rows.Add(affected);
                    return result;
                }
            }
        }

        /// <summary>The only entry point the AI agent and the MCP server use. Exactly one SELECT/WITH
        /// statement (see <see cref="Ai.SqlGuard"/>), run on a read-only connection, capped at
        /// <paramref name="maxRows"/> rows. The unrestricted <see cref="RunQuery"/> stays for the
        /// Data Explorer page, where the person at the keyboard is the one typing.</summary>
        public static DataTable RunReadOnlyQuery(string sql, int maxRows = 200)
        {
            string statement = Ai.SqlGuard.ValidateReadOnly(sql);
            EnsureCreated();

            var table = new DataTable();
            using (var conn = new SQLiteConnection(ConnectionString + "Read Only=True;"))
            {
                conn.Open();
                using (var cmd = new SQLiteCommand(statement, conn))
                using (var reader = cmd.ExecuteReader())
                {
                    for (int i = 0; i < reader.FieldCount; i++) table.Columns.Add(reader.GetName(i), typeof(object));
                    while (table.Rows.Count < maxRows && reader.Read())
                    {
                        var values = new object[reader.FieldCount];
                        reader.GetValues(values);
                        table.Rows.Add(values);
                    }
                }
            }
            return table;
        }

        public static List<string> ListTables()
        {
            var result = new List<string>();
            var table = RunQuery("SELECT name FROM sqlite_master WHERE type='table' ORDER BY name");
            foreach (DataRow row in table.Rows) result.Add(row["name"].ToString());
            return result;
        }

        private static SQLiteConnection Open()
        {
            var conn = new SQLiteConnection(ConnectionString);
            conn.Open();
            return conn;
        }

        private static void Exec(SQLiteConnection conn, string sql)
        {
            using (var cmd = new SQLiteCommand(sql, conn)) cmd.ExecuteNonQuery();
        }

        private static void ExecParams(SQLiteConnection conn, string sql, params (string name, object value)[] parameters)
        {
            using (var cmd = new SQLiteCommand(sql, conn))
            {
                foreach (var (name, value) in parameters) cmd.Parameters.AddWithValue(name, value);
                cmd.ExecuteNonQuery();
            }
        }
    }
}
