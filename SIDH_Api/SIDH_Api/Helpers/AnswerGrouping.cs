using System.Data.Common;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.SqlServer.Storage.Internal;

namespace SIDH_Api.Helpers
{
    /// <summary>
    /// Makes counting the different answers of a form fast. Answers are stored as text of any length, and comparing a
    /// crore of those takes the database minutes: it sorts them all on disk, and no index can be made on such text. As
    /// text of a fixed length, grouped by hash instead of sorted, the same count takes seconds.
    /// </summary>
    public static class AnswerGrouping
    {
        /// <summary>Characters compared. The few answers that are longer have to be counted on their full text.</summary>
        public const int ShortLength = 200;

        /// <summary>Bytes the database uses for <see cref="ShortLength"/> characters.</summary>
        public const int ShortBytes = ShortLength * 2;

        private const string Tag = "group-by-hash";

        /// <summary>The start of an answer, as CONVERT(nvarchar(200), …). Only for use inside a database query.</summary>
        public static string? Short(string? answer) => throw new InvalidOperationException("Only for database queries.");

        /// <summary>Asks for grouping by hash; see <see cref="HashGroupInterceptor"/>.</summary>
        public static IQueryable<T> GroupedByHash<T>(this IQueryable<T> query) => query.TagWith(Tag);

        public static void Register(ModelBuilder modelBuilder)
        {
            modelBuilder
                .HasDbFunction(typeof(AnswerGrouping).GetMethod(nameof(Short))!)
                .HasTranslation(arguments => new SqlUnaryExpression(
                    ExpressionType.Convert, arguments[0], typeof(string),
                    new SqlServerStringTypeMapping($"nvarchar({ShortLength})", unicode: true, size: ShortLength)));
        }

        /// <summary>The query with its hint, when it asked for one.</summary>
        public static string WithHint(string sql) =>
            sql.StartsWith("-- " + Tag, StringComparison.Ordinal) ? sql.TrimEnd().TrimEnd(';') + "\nOPTION (HASH GROUP)" : sql;
    }

    /// <summary>EF Core cannot write query hints, so this adds the one <see cref="AnswerGrouping.GroupedByHash"/> asked for.</summary>
    public sealed class HashGroupInterceptor : DbCommandInterceptor
    {
        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            command.CommandText = AnswerGrouping.WithHint(command.CommandText);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            command.CommandText = AnswerGrouping.WithHint(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }
}
