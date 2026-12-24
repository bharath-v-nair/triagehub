-- Test logins and device codes for the local Compose stack only (README "Sign in on the local stack"; the values are in
-- deploy/db/seed/dev-logins.md). Compose runs this after dev-seed.sql; nothing else loads it. Synthetic only.
-- Every account gets the password "dev-only-pass", hashed in production's format (ASP.NET Core PasswordHasher, V3) with
-- the older 100,000 rounds, so the first sign-in stores it again with today's.
-- The central roles also get the TOTP secret "DEVONLYTOTPKEY23". Runs as triagehub_system; safe to re-run.
begin;
select set_config('app.scope', 'system', true);

update identity.staff
   set password_hash = 'AQAAAAIAAYagAAAAEJqnDSELIHj4ssNucyWY947pVCqvDoZ1EQg/X2yTGbO9WLBmz55ArsoHKNDtJTwJRA=='
 where user_name in ('s01.deo', 's01.nurse', 's01.doctor', 's01.manager', 'central.coordinator', 'central.pi', 'central.architect', 'central.admin', 'central.analyst', 'central.biostatistician')
   and password_hash is null;

update identity.staff
   set totp_secret = 'DEVONLYTOTPKEY23'
 where user_name in ('central.coordinator', 'central.pi', 'central.architect', 'central.admin', 'central.analyst', 'central.biostatistician')
   and totp_secret is null;

-- One-time enrolment codes for site S01 (id block 0004), redeemed at /api/v1/dev/enrol?code=... (Development only).
-- Only the SHA-256 of each code is stored, as for an admin-made code. Each works once; docker compose down -v resets them.
-- 30 days, not the designed 15 minutes, so they last a local session; every start renews the unused ones.
insert into identity.device_enrolment (id, site_id, kind, label, code_hash, expires_at)
select ('01930000-0004-7000-8000-' || lpad(c.n::text, 12, '0'))::uuid,
       '01930000-0000-7000-8000-000000000001', c.kind, c.label, encode(sha256(convert_to(c.code, 'UTF8')), 'hex'), now() + interval '30 days'
  from (values (1, 'dev-laptop-1', 'laptop', 'Dev laptop 1'),
               (2, 'dev-laptop-2', 'laptop', 'Dev laptop 2'),
               (3, 'dev-laptop-3', 'laptop', 'Dev laptop 3'),
               (4, 'dev-phone-1', 'tablet', 'Dev phone 1'),
               (5, 'dev-phone-2', 'tablet', 'Dev phone 2'),
               (6, 'dev-phone-3', 'tablet', 'Dev phone 3')) as c (n, code, kind, label)
on conflict (id) do update set expires_at = excluded.expires_at where identity.device_enrolment.used_at is null;

commit;
