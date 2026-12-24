-- Hosted demo only: removes what an earlier image loaded from dev-logins.sql into this database (known password, TOTP secret
-- and one-time device codes of the test logins). The public demo signs in through /api/v1/try; none of these may work there.
-- Runs as triagehub_system on every new commit; safe to re-run.
begin;
select set_config('app.scope', 'system', true);
update identity.staff
   set password_hash = null, totp_secret = null
 where user_name in ('s01.deo', 's01.nurse', 's01.doctor', 's01.manager', 'central.coordinator', 'central.pi', 'central.architect', 'central.admin', 'central.analyst', 'central.biostatistician')
   and (password_hash is not null or totp_secret is not null);
delete from identity.device_enrolment where id::text like '01930000-0004-%';
commit;
