using Microsoft.EntityFrameworkCore;

namespace FixtureManagement.Server.Data;

/// <summary>
/// Adds tables and columns introduced after the original schema to an existing database, at start-up. There are no EF
/// migrations for the app's tables, so this is how production, the test sites and local copies get them.
///
/// Only adds tables, indexes and columns (nullable, or with a default; never changes or drops anything), and only to a database that already has the
/// app's tables: a blank database is left to EnsureCreated (the tests), which skips everything if any table exists.
/// The SQL is EF's own (dotnet ef dbcontext script) with IF NOT EXISTS; SchemaUpgradeTests checks it still
/// matches the model.
/// </summary>
public static class SchemaUpgrade
{
    private const string ReconciliationTables = """
        CREATE TABLE IF NOT EXISTS "SourceUpload" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_SourceUpload" PRIMARY KEY,
            "Source" TEXT NOT NULL,
            "SourceName" TEXT NOT NULL,
            "UploadedAt" TEXT NOT NULL,
            "UploadedBy" TEXT NOT NULL,
            "From" TEXT NOT NULL,
            "To" TEXT NOT NULL,
            "TeamIds" TEXT NOT NULL
        );
        CREATE UNIQUE INDEX IF NOT EXISTS "IX_SourceUpload_Source" ON "SourceUpload" ("Source");

        CREATE TABLE IF NOT EXISTS "UploadedFixture" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_UploadedFixture" PRIMARY KEY,
            "SourceUploadId" TEXT NOT NULL,
            "TeamId" TEXT NULL,
            "SourceTeamName" TEXT NOT NULL,
            "Date" TEXT NULL,
            "IsHome" INTEGER NOT NULL,
            "Opponent" TEXT NOT NULL,
            "FixtureType" INTEGER NOT NULL,
            "Competition" TEXT NOT NULL,
            "SourceFixtureId" TEXT NULL,
            "Status" TEXT NOT NULL,
            CONSTRAINT "FK_UploadedFixture_SourceUpload_SourceUploadId" FOREIGN KEY ("SourceUploadId") REFERENCES "SourceUpload" ("Id") ON DELETE CASCADE
        );
        CREATE INDEX IF NOT EXISTS "IX_UploadedFixture_SourceUploadId" ON "UploadedFixture" ("SourceUploadId");

        CREATE TABLE IF NOT EXISTS "ReconciliationDecision" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_ReconciliationDecision" PRIMARY KEY,
            "Key" TEXT NOT NULL,
            "TeamId" TEXT NOT NULL,
            "Description" TEXT NOT NULL,
            "DecidedAt" TEXT NOT NULL,
            "DecidedBy" TEXT NOT NULL
        );
        CREATE UNIQUE INDEX IF NOT EXISTS "IX_ReconciliationDecision_Key" ON "ReconciliationDecision" ("Key");
        """;

    private const string AllocationTables = """
        CREATE TABLE IF NOT EXISTS "AgeGroupAllocationRule" (
            "AgeGroup" INTEGER NOT NULL CONSTRAINT "PK_AgeGroupAllocationRule" PRIMARY KEY,
            "PitchIds" TEXT NOT NULL,
            "DurationMinutes" INTEGER NOT NULL,
            "FormatSize" INTEGER NULL,
            "FormatGames" INTEGER NULL
        );

        CREATE TABLE IF NOT EXISTS "AllocationOptions" (
            "Id" INTEGER NOT NULL CONSTRAINT "PK_AllocationOptions" PRIMARY KEY,
            "DayStart" TEXT NOT NULL,
            "ChangeoverMinutes" INTEGER NOT NULL,
            "SunsetMarginMinutes" INTEGER NOT NULL,
            "Latitude" REAL NOT NULL,
            "Longitude" REAL NOT NULL
        );

        CREATE TABLE IF NOT EXISTS "LeagueAllocationRule" (
            "League" INTEGER NOT NULL CONSTRAINT "PK_LeagueAllocationRule" PRIMARY KEY,
            "AutoAllocate" INTEGER NOT NULL,
            "EarliestKickOff" TEXT NULL,
            "LatestKickOff" TEXT NULL
        );
        """;

    /// <summary>Columns added to existing tables: (table, column, EF's column definition). Added when missing.</summary>
    private static readonly (string Table, string Column, string Definition)[] NewColumns =
    [
        ("Team", "JplTeamId", "TEXT NULL"),
        ("Team", "JplCompetitionId", "TEXT NULL"),
        // Pitch allocation. NOT NULL columns need a default for the rows already there (EF itself sets no default).
        ("Pitch", "CanAllocate", "INTEGER NOT NULL DEFAULT 1"),
        ("Pitch", "Floodlit", "INTEGER NOT NULL DEFAULT 0"),
        ("Pitch", "Games5v5", "INTEGER NULL"),
        ("Pitch", "Games7v7", "INTEGER NULL"),
        ("Pitch", "Games9v9", "INTEGER NULL"),
        ("Pitch", "Games11v11", "INTEGER NULL"),
        ("Team", "AllocationPitchId", "TEXT NULL"),
        ("Team", "AllocationKickOff", "TEXT NULL"),
        ("Team", "AllocationFormatSize", "INTEGER NULL"),
        ("Team", "AllocationFormatGames", "INTEGER NULL"),
        ("Team", "AutoAllocate", "INTEGER NULL"),
        ("Pitch", "Games3v3", "INTEGER NULL"),
    ];

    /// <returns>True if the database had the app's tables (so the upgrade ran), false if it was left alone.</returns>
    public static bool Apply(AppDBContext db)
    {
        var hasAppTables = db.Database
            .SqlQueryRaw<int>("""SELECT COUNT(*) AS "Value" FROM sqlite_master WHERE type = 'table' AND name = 'Fixture'""")
            .AsEnumerable().Single() > 0;
        if (!hasAppTables) return false;

        db.Database.ExecuteSqlRaw(ReconciliationTables);
        db.Database.ExecuteSqlRaw(AllocationTables);

        foreach (var (table, column, definition) in NewColumns)
        {
            var exists = db.Database
                .SqlQueryRaw<int>($"SELECT COUNT(*) AS \"Value\" FROM pragma_table_info('{table}') WHERE name = '{column}'")
                .AsEnumerable().Single() > 0;
            if (!exists)
                db.Database.ExecuteSqlRaw($"ALTER TABLE \"{table}\" ADD COLUMN \"{column}\" {definition}");
        }
        return true;
    }
}
