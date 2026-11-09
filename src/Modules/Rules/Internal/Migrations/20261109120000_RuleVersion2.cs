using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TriageHub.Modules.Rules.Internal.Migrations
{
    /// <summary>
    /// Rule version 2 (step R1): the explicit "No pulse" finding and the cervical-spine answer (No / suspected / not assessed),
    /// taken byte for byte from rules/v2/rule-set.json. Version 1 stays published for replay (ADR 0007: versions are immutable).
    /// Rolling it out to a site is a separate, dated step (the dev seed; a deployment elsewhere). Published at 9 Nov 2026 00:00 IST,
    /// the same moment the dev seed rolls it out.
    /// </summary>
    [DbContext(typeof(RulesDbContext))]
    [Migration("20261109120000_RuleVersion2")]
    internal sealed class RuleVersion2 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql($"""
            insert into rules.rule_version (id, rule_set, version_no, status, definition, retriage_minutes, published_at)
            select '{RulesDbContext.Version2}', d->>'ruleSet', (d->>'versionNo')::integer, 'published', d, d->'retriageMinutes', '2026-11-08T18:30:00Z'
              from (select $rule_set${RulesDbContext.Embedded("rules/v2/rule-set.json")}$rule_set$::jsonb as d) as v2;
            """);

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql($"""
            delete from rules.site_rule_rollout where rule_version_id = '{RulesDbContext.Version2}';
            delete from rules.rule_version where id = '{RulesDbContext.Version2}';
            """);
    }
}
