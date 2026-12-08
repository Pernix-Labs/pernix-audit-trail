DO $do$
BEGIN
    EXECUTE format('GRANT USAGE ON SCHEMA %I TO audit_app',
        (SELECT n.nspname
         FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
         WHERE c.oid = 'audit.audit_trail'::regclass));
END
$do$;
REVOKE ALL ON audit.audit_trail FROM audit_app;
GRANT SELECT, INSERT ON audit.audit_trail TO audit_app;
GRANT USAGE ON SEQUENCE audit.audit_trail_id_seq TO audit_app;