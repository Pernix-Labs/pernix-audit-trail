DO $do$
BEGIN
    EXECUTE format('GRANT USAGE ON SCHEMA %I TO audit_app_role',
        (SELECT n.nspname
         FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
         WHERE c.oid = 'audit_trail'::regclass));
END
$do$;
REVOKE ALL ON audit_trail FROM audit_app_role;
GRANT SELECT, INSERT ON audit_trail TO audit_app_role;
GRANT USAGE ON SEQUENCE audit_schema.audit_trail_id_seq TO audit_app_role;
