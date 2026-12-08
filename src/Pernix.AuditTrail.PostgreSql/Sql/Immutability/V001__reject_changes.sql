-- Name and signature fixed: redaction replaces it with CREATE OR REPLACE FUNCTION.
CREATE FUNCTION audit_schema.audit_trail_reject_change() RETURNS trigger
    LANGUAGE plpgsql
AS $fn$
BEGIN
    RAISE EXCEPTION 'audit rows are append-only: % on % rejected', TG_OP, TG_TABLE_NAME
        USING ERRCODE = 'restrict_violation';
END
$fn$;

CREATE TRIGGER audit_trail_no_update_delete BEFORE UPDATE OR DELETE ON audit_trail
    FOR EACH ROW EXECUTE FUNCTION audit_schema.audit_trail_reject_change();

CREATE TRIGGER audit_trail_no_truncate BEFORE TRUNCATE ON audit_trail
    FOR EACH STATEMENT EXECUTE FUNCTION audit_schema.audit_trail_reject_change();

-- Statement triggers are not cloned. Rerun this block after creating a partition outside the helper.
DO $do$
DECLARE
    p regclass;
BEGIN
    FOR p IN
        SELECT i.inhrelid::regclass
        FROM pg_catalog.pg_inherits i
        WHERE i.inhparent = 'audit_trail'::regclass
          AND NOT EXISTS (
              SELECT 1 FROM pg_catalog.pg_trigger t
              WHERE t.tgrelid = i.inhrelid AND t.tgname = lower('audit_trail_no_truncate'))
    LOOP
        EXECUTE format('CREATE TRIGGER %I BEFORE TRUNCATE ON %s FOR EACH STATEMENT EXECUTE FUNCTION %s()',
            lower('audit_trail_no_truncate'), p, 'audit_schema.audit_trail_reject_change'::regproc);
    END LOOP;
END
$do$;
