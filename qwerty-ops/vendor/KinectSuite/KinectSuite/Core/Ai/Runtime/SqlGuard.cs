using System;
using System.Text.RegularExpressions;

namespace KinectSuite.Core.Ai
{
    /// <summary>
    /// Validates SQL that came from a model or a remote MCP client before it touches the database.
    /// The previous check only required the text to <i>start</i> with "select", which still allowed
    /// stacked statements ("SELECT 1; DROP TABLE scores") because the SQLite adapter executes every
    /// statement in the batch. This accepts exactly one SELECT/WITH statement, no comments, and none
    /// of the verbs that can change or escape the database. The connection is also opened read-only
    /// by <c>Database.RunReadOnlyQuery</c>, so this is defence in depth, not the only wall.
    /// </summary>
    public static class SqlGuard
    {
        private static readonly Regex Forbidden = new Regex(
            @"\b(insert|update|delete|drop|alter|create|attach|detach|pragma|replace|vacuum|reindex|begin|commit|rollback|savepoint|release|load_extension|analyze|truncate)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>Returns the cleaned statement or throws <see cref="ArgumentException"/> with a reason the model can act on.</summary>
        public static string ValidateReadOnly(string sql)
        {
            if (string.IsNullOrWhiteSpace(sql)) throw new ArgumentException("sql is required");

            string s = sql.Trim();
            while (s.EndsWith(";")) s = s.Substring(0, s.Length - 1).TrimEnd();

            if (s.Contains(";")) throw new ArgumentException("only a single statement is allowed (no ';')");
            if (s.Contains("--") || s.Contains("/*")) throw new ArgumentException("SQL comments are not allowed");
            if (!Regex.IsMatch(s, @"^(select|with)\b", RegexOptions.IgnoreCase)) throw new ArgumentException("only read-only SELECT statements are allowed");

            string withoutStrings = Regex.Replace(s, @"'([^']|'')*'", "''");     // ignore words inside string literals
            var m = Forbidden.Match(withoutStrings);
            if (m.Success) throw new ArgumentException("'" + m.Value + "' is not allowed in a read-only query");

            return s;
        }
    }
}
