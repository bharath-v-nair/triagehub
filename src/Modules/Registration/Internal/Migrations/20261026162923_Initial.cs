using System;
using Microsoft.EntityFrameworkCore.Migrations;
using TriageHub.BuildingBlocks.Persistence;

#nullable disable

namespace TriageHub.Modules.Registration.Internal.Migrations
{
    /// <inheritdoc />
    internal partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "registration");

            migrationBuilder.GrantSchemaToRuntimeRoles("registration");

            migrationBuilder.CreateTable(
                name: "patient",
                schema: "registration",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    uhid = table.Column<string>(type: "text", nullable: true),
                    uhid_source = table.Column<string>(type: "text", nullable: true),
                    name = table.Column<string>(type: "text", nullable: true),
                    sex = table.Column<string>(type: "text", nullable: false),
                    birth_date = table.Column<DateOnly>(type: "date", nullable: true),
                    age_estimate_years = table.Column<int>(type: "integer", nullable: true),
                    phone = table.Column<string>(type: "text", nullable: true),
                    address = table.Column<string>(type: "text", nullable: true),
                    is_unknown = table.Column<bool>(type: "boolean", nullable: false),
                    identifying_marks = table.Column<string>(type: "text", nullable: true),
                    linked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_patient", x => x.id);
                    table.CheckConstraint("ck_patient_age_present", "birth_date is not null or age_estimate_years is not null");
                    table.CheckConstraint("ck_patient_name_present", "is_unknown or name is not null");
                    table.CheckConstraint("ck_patient_sex", "sex in ('male', 'female', 'other')");
                    table.CheckConstraint("ck_patient_uhid_source", "uhid_source in ('ehealth_search', 'linked_later')");
                });

            migrationBuilder.CreateTable(
                name: "token_counter",
                schema: "registration",
                columns: table => new
                {
                    site_id = table.Column<Guid>(type: "uuid", nullable: false),
                    day = table.Column<DateOnly>(type: "date", nullable: false),
                    last_no = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_token_counter", x => new { x.site_id, x.day });
                });

            migrationBuilder.CreateTable(
                name: "arrival",
                schema: "registration",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    site_id = table.Column<Guid>(type: "uuid", nullable: false),
                    patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    token = table.Column<string>(type: "text", nullable: false),
                    token_day = table.Column<DateOnly>(type: "date", nullable: false),
                    arrived_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    mode_of_arrival = table.Column<string>(type: "text", nullable: false),
                    brought_dead_flag = table.Column<bool>(type: "boolean", nullable: false),
                    phone_skip_reason = table.Column<string>(type: "text", nullable: true),
                    address_skip_reason = table.Column<string>(type: "text", nullable: true),
                    brought_by_name = table.Column<string>(type: "text", nullable: true),
                    brought_by_relation = table.Column<string>(type: "text", nullable: true),
                    guardian_name = table.Column<string>(type: "text", nullable: true),
                    guardian_relation = table.Column<string>(type: "text", nullable: true),
                    validation_flags = table.Column<string[]>(type: "text[]", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    is_synthetic = table.Column<bool>(type: "boolean", nullable: false),
                    is_training = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_arrival", x => x.id);
                    table.CheckConstraint("ck_arrival_address_skip", "address_skip_reason in ('no_phone', 'unconscious', 'refused', 'not_known')");
                    table.CheckConstraint("ck_arrival_mode", "mode_of_arrival in ('walk_in', 'ambulance', 'referral', 'police', 'other')");
                    table.CheckConstraint("ck_arrival_phone_skip", "phone_skip_reason in ('no_phone', 'unconscious', 'refused', 'not_known')");
                    table.ForeignKey(
                        name: "FK_arrival_patient_patient_id",
                        column: x => x.patient_id,
                        principalSchema: "registration",
                        principalTable: "patient",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "patient_identity_link",
                schema: "registration",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    unknown_patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    known_patient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    arrival_ids = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    linked_by = table.Column<Guid>(type: "uuid", nullable: false),
                    linked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    reason = table.Column<string>(type: "text", nullable: true),
                    signature = table.Column<string>(type: "text", nullable: true),
                    reversed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    reversed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    reverse_reason = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_patient_identity_link", x => x.id);
                    table.ForeignKey(
                        name: "FK_patient_identity_link_patient_known_patient_id",
                        column: x => x.known_patient_id,
                        principalSchema: "registration",
                        principalTable: "patient",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_patient_identity_link_patient_unknown_patient_id",
                        column: x => x.unknown_patient_id,
                        principalSchema: "registration",
                        principalTable: "patient",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_arrival_patient_id_arrived_at",
                schema: "registration",
                table: "arrival",
                columns: new[] { "patient_id", "arrived_at" });

            migrationBuilder.CreateIndex(
                name: "IX_arrival_site_id_token_day_token",
                schema: "registration",
                table: "arrival",
                columns: new[] { "site_id", "token_day", "token" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_patient_uhid",
                schema: "registration",
                table: "patient",
                column: "uhid",
                unique: true,
                filter: "uhid is not null");

            migrationBuilder.CreateIndex(
                name: "IX_patient_identity_link_known_patient_id",
                schema: "registration",
                table: "patient_identity_link",
                column: "known_patient_id");

            migrationBuilder.CreateIndex(
                name: "IX_patient_identity_link_unknown_patient_id",
                schema: "registration",
                table: "patient_identity_link",
                column: "unknown_patient_id");

            // Defaults for rows written by SQL (seed, tests); the API always sets every column itself.
            migrationBuilder.Sql("""
                alter table registration.arrival
                  alter column brought_dead_flag set default false,
                  alter column version set default 1,
                  alter column is_synthetic set default false,
                  alter column is_training set default false,
                  alter column validation_flags set default '{}';
                """);

            migrationBuilder.EnableSiteIsolation("registration", "arrival");
            migrationBuilder.EnableSiteIsolation("registration", "token_counter");

            // patient has no site_id (one person across sites, ADR 0015 B9), so the generic site policies cannot apply. A patient is
            // visible only through an arrival at the caller's site (arrival's own policy filters that subquery); fail closed with no scope.
            // The owner role reads all: only the migrations and the security-definer lookup below run as owner.
            migrationBuilder.Sql($"""
                create function registration.can_write() returns boolean language sql stable as $$
                  select case current_setting('app.scope', true)
                    when 'site' then nullif(current_setting('app.site_id', true), '') is not null
                    when 'system' then current_user = '{SiteIsolationMigrations.SystemRole}'
                    else false
                  end
                $$;

                alter table registration.patient enable row level security;
                alter table registration.patient force row level security;
                create policy patient_read on registration.patient for select to {SiteIsolationMigrations.AppRole}, {SiteIsolationMigrations.SystemRole}, {SiteIsolationMigrations.OwnerRole}
                  using (current_user = '{SiteIsolationMigrations.OwnerRole}'
                         or exists (select 1 from registration.arrival a where a.patient_id = patient.id));
                create policy patient_insert on registration.patient for insert to {SiteIsolationMigrations.AppRole}, {SiteIsolationMigrations.SystemRole}
                  with check (registration.can_write());
                create policy patient_update on registration.patient for update to {SiteIsolationMigrations.AppRole}, {SiteIsolationMigrations.SystemRole}
                  using (registration.can_write() and exists (select 1 from registration.arrival a where a.patient_id = patient.id))
                  with check (registration.can_write());

                alter table registration.patient_identity_link enable row level security;
                alter table registration.patient_identity_link force row level security;
                create policy link_read on registration.patient_identity_link for select to {SiteIsolationMigrations.AppRole}, {SiteIsolationMigrations.SystemRole}
                  using (exists (select 1 from registration.arrival a where a.id = any (patient_identity_link.arrival_ids)));
                create policy link_insert on registration.patient_identity_link for insert to {SiteIsolationMigrations.AppRole}, {SiteIsolationMigrations.SystemRole}
                  with check (registration.can_write());
                create policy link_update on registration.patient_identity_link for update to {SiteIsolationMigrations.AppRole}, {SiteIsolationMigrations.SystemRole}
                  using (registration.can_write() and exists (select 1 from registration.arrival a where a.id = any (patient_identity_link.arrival_ids)))
                  with check (registration.can_write());
                """);

            // The one way to find a patient of another site: an exact UHID or exact full phone (last 10 digits), masked fields only
            // (initials, sex, age, whether a phone and address exist). Needs a site scope; the API audits every call.
            migrationBuilder.Sql($"""
                create function registration.find_patient_exact(p_uhid text, p_phone text)
                returns table (id uuid, initials text, sex text, age_years integer, is_unknown boolean, has_phone boolean, has_address boolean)
                language sql stable security definer set search_path = pg_catalog, pg_temp as $$
                  select p.id,
                         coalesce((select string_agg(upper(left(w, 1)) || '.', ' ') from unnest(string_to_array(btrim(p.name), ' ')) as w where w <> ''), 'Unknown'),
                         p.sex,
                         coalesce(date_part('year', age(p.birth_date))::integer, p.age_estimate_years),
                         p.is_unknown,
                         btrim(coalesce(p.phone, '')) <> '',
                         btrim(coalesce(p.address, '')) <> ''
                    from registration.patient p
                   where registration.can_write()
                     and ((p_uhid is not null and upper(p.uhid) = upper(btrim(p_uhid)))
                       or (p_phone is not null and length(p_phone) = 10
                           and right(regexp_replace(coalesce(p.phone, ''), '\D', '', 'g'), 10) = p_phone))
                   limit 5
                $$;
                revoke all on function registration.find_patient_exact(text, text) from public;
                revoke all on function registration.can_write() from public;
                grant execute on function registration.find_patient_exact(text, text) to {SiteIsolationMigrations.AppRole}, {SiteIsolationMigrations.SystemRole};
                grant execute on function registration.can_write() to {SiteIsolationMigrations.AppRole}, {SiteIsolationMigrations.SystemRole}, {SiteIsolationMigrations.OwnerRole};
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                drop function registration.find_patient_exact(text, text);
                drop policy patient_read on registration.patient;
                drop policy patient_insert on registration.patient;
                drop policy patient_update on registration.patient;
                drop policy link_read on registration.patient_identity_link;
                drop policy link_insert on registration.patient_identity_link;
                drop policy link_update on registration.patient_identity_link;
                """);
            migrationBuilder.DisableSiteIsolation("registration", "token_counter");
            migrationBuilder.DisableSiteIsolation("registration", "arrival");

            migrationBuilder.DropTable(
                name: "patient_identity_link",
                schema: "registration");

            migrationBuilder.DropTable(
                name: "arrival",
                schema: "registration");

            migrationBuilder.DropTable(
                name: "patient",
                schema: "registration");

            migrationBuilder.DropTable(
                name: "token_counter",
                schema: "registration");

            migrationBuilder.Sql("drop function registration.can_write();");
            migrationBuilder.RevokeSchemaFromRuntimeRoles("registration");
        }
    }
}
