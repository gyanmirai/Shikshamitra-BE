using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ShikshaMitra.EntityFrameworkCore.Migrations;

[DbContext(typeof(ShikshaMitraDbContext))]
[Migration("20261215130000_RetireCommunicationPriorityPermissions")]
public class RetireCommunicationPriorityPermissions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DELETE FROM "AbpPermissions"
            WHERE "ResourceName" IS NULL AND "Name" IN (
                'Communication.Settings.Priority',
                'Communication.Settings.Priority.View',
                'Communication.Settings.Priority.Add',
                'Communication.Settings.Priority.Delete'
            );

            DELETE FROM "AbpPermissionGrants"
            WHERE "Name" IN (
                'Communication.Settings.Priority',
                'Communication.Settings.Priority.View',
                'Communication.Settings.Priority.Add',
                'Communication.Settings.Priority.Delete'
            );

            DELETE FROM "UserPermissionDenies"
            WHERE "PermissionName" IN (
                'Communication.Settings.Priority',
                'Communication.Settings.Priority.View',
                'Communication.Settings.Priority.Add',
                'Communication.Settings.Priority.Delete'
            );
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Retired assignments require explicit reassignment if the feature is reintroduced.
    }
}
