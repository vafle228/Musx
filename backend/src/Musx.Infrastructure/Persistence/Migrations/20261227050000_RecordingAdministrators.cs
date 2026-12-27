using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Musx.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261227050000_RecordingAdministrators")]
public sealed class RecordingAdministrators : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE recognition.administrators (
                user_id uuid PRIMARY KEY REFERENCES "Accounts" ("UserId") ON DELETE CASCADE,
                grant_id uuid NOT NULL DEFAULT gen_random_uuid(),
                granted_at timestamptz NOT NULL DEFAULT now()
            );
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP TABLE recognition.administrators;");
}
