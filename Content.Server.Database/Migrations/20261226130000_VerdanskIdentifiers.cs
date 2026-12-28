using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Content.Server.Database.Migrations
{
    // SCM-start
    // Both providers store these identifiers as text. Keep both records if a player already has the destination ID.
    public abstract class VerdanskIdentifierMigration : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) => Rename(migrationBuilder, "Crocus", "Verdansk");

        protected override void Down(MigrationBuilder migrationBuilder) => Rename(migrationBuilder, "Verdansk", "Crocus");

        private static void Rename(MigrationBuilder migrationBuilder, string from, string to)
        {
            migrationBuilder.Sql($"""
                UPDATE job SET job_name = '{to}Dockworker'
                WHERE job_name = '{from}Dockworker' AND NOT EXISTS (
                    SELECT 1 FROM job j WHERE j.profile_id = job.profile_id AND j.job_name = '{to}Dockworker'
                );

                UPDATE play_time SET tracker = 'Job{to}Dockworker'
                WHERE tracker = 'Job{from}Dockworker' AND NOT EXISTS (
                    SELECT 1 FROM play_time p WHERE p.player_id = play_time.player_id AND p.tracker = 'Job{to}Dockworker'
                );

                UPDATE role_whitelists SET role_id = '{to}Dockworker'
                WHERE role_id = '{from}Dockworker' AND NOT EXISTS (
                    SELECT 1 FROM role_whitelists w
                    WHERE w.player_user_id = role_whitelists.player_user_id AND w.role_id = '{to}Dockworker'
                );

                UPDATE server_role_ban SET role_id = 'Job:{to}Dockworker'
                WHERE role_id = 'Job:{from}Dockworker';

                UPDATE profile_loadout SET loadout_name = replace(loadout_name, '{from}', '{to}')
                WHERE loadout_name IN (
                    'PDVClothingJumpsuitInfantry{from}', 'TsfmcClothingJumpsuit{from}',
                    'TsfmcClothingJumpsuitType47D{from}', 'TsfmcClothingJumpsuitType47F{from}'
                ) AND NOT EXISTS (
                    SELECT 1 FROM profile_loadout l
                    WHERE l.profile_loadout_group_id = profile_loadout.profile_loadout_group_id
                        AND l.loadout_name = replace(profile_loadout.loadout_name, '{from}', '{to}')
                );
                """);
        }
    }

    namespace Postgres
    {
        [DbContext(typeof(PostgresServerDbContext))]
        [Migration("20261226130000_VerdanskIdentifiers")]
        public sealed class VerdanskIdentifiers : VerdanskIdentifierMigration { }
    }

    namespace Sqlite
    {
        [DbContext(typeof(SqliteServerDbContext))]
        [Migration("20261226130000_VerdanskIdentifiers")]
        public sealed class VerdanskIdentifiers : VerdanskIdentifierMigration { }
    }
    // SCM-end
}
