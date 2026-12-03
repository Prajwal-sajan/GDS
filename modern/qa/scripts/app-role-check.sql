\set ON_ERROR_STOP 0
select 'READ ok: tenants=' || count(*) from tenants;
create table pwn(x int);
drop table tenants;
delete from "__EFMigrationsHistory";
select 'LOCK ok' from (select pg_advisory_xact_lock(1)) s;
select 'SUPERUSER=' || rolsuper || ' CREATEROLE=' || rolcreaterole from pg_roles where rolname = current_user;
