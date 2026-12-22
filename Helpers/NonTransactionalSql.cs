using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Migrations;

namespace garge_api.Helpers
{
    /// <summary>
    /// Raw SQL statements that each run on their own, outside a transaction, as one migration operation.
    /// EF warns about any migration that has a non-transactional operation next to other operations,
    /// since a failure halfway leaves the migration partly applied. Every statement must therefore be
    /// safe to run again after a failed attempt, so the migration can simply be applied once more.
    /// </summary>
    public sealed class NonTransactionalSqlOperation : MigrationOperation
    {
        /// <summary>The statements, run in order.</summary>
        public required IReadOnlyList<string> Statements { get; init; }
    }

    /// <summary>Adds <see cref="NonTransactionalSqlOperation"/> to a migration.</summary>
    public static class NonTransactionalSqlMigrationBuilderExtensions
    {
        /// <summary>Runs each statement on its own, outside a transaction. Each one must be safe to run again.</summary>
        public static void NonTransactionalSql(this MigrationBuilder migrationBuilder, params string[] statements) =>
            migrationBuilder.Operations.Add(new NonTransactionalSqlOperation { Statements = statements });
    }

    /// <summary>
    /// Wraps the Npgsql migrations SQL generator and expands each <see cref="NonTransactionalSqlOperation"/>
    /// into one non-transactional command per statement. The inner generator is built from the EF service
    /// provider, so its constructor can change between Npgsql versions without breaking this class.
    /// </summary>
    public sealed class NonTransactionalSqlGenerator(IServiceProvider services) : IMigrationsSqlGenerator
    {
        private readonly IMigrationsSqlGenerator _inner = ActivatorUtilities.CreateInstance<NpgsqlMigrationsSqlGenerator>(services);

        /// <inheritdoc />
        public IReadOnlyList<MigrationCommand> Generate(
            IReadOnlyList<MigrationOperation> operations,
            IModel? model = null,
            MigrationsSqlGenerationOptions options = MigrationsSqlGenerationOptions.Default) =>
            _inner.Generate(
                [.. operations.SelectMany<MigrationOperation, MigrationOperation>(operation => operation is NonTransactionalSqlOperation sql
                    ? sql.Statements.Select(statement => new SqlOperation { Sql = statement, SuppressTransaction = true })
                    : [operation])],
                model,
                options);
    }
}
