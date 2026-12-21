using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace garge_api.Migrations;

/// <summary>
/// Adds IX_Switches_Name to the model snapshot only. Migration 20260408192000_AddUniqueSwitchNameAndDeduplicateSocket
/// already creates the index and drops it on rollback.
/// </summary>
public partial class DeclareSwitchesNameIndex : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}
