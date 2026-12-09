-- Replaces the trigger function in place: the triggers stay bound to it, none is dropped or disabled.
DO $do$
DECLARE
    fn_oid oid;
    fn_nsp name;
    fn_name name;
    nsp name;
    sig text;
BEGIN
    SELECT t.tgfoid INTO fn_oid
    FROM pg_catalog.pg_trigger t
    WHERE t.tgrelid = 'audit_trail'::regclass AND t.tgname = pg_catalog.lower('audit_trail_no_update_delete');
    IF fn_oid IS NULL THEN
        RAISE EXCEPTION 'audit immutability V002: trigger % not found, apply immutability V001 first',
            pg_catalog.lower('audit_trail_no_update_delete')
            USING ERRCODE = 'object_not_in_prerequisite_state';
    END IF;

    SELECT n.nspname, p.proname INTO fn_nsp, fn_name
    FROM pg_catalog.pg_proc p JOIN pg_catalog.pg_namespace n ON n.oid = p.pronamespace
    WHERE p.oid = fn_oid;

    SELECT n.nspname INTO nsp
    FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
    WHERE c.oid = 'audit_trail'::regclass;

    sig := pg_catalog.quote_ident(nsp) || '.' || pg_catalog.quote_ident(pg_catalog.lower('audit_trail_redact'))
        || '(text, text, text[], boolean, text, text, timestamptz, text, text, text, text, text, text)';
    IF pg_catalog.to_regprocedure(sig) IS NULL THEN
        RAISE EXCEPTION 'audit immutability V002: % not found, apply mandatory V003 first', sig
            USING ERRCODE = 'object_not_in_prerequisite_state';
    END IF;

    EXECUTE replace(replace(replace(
$fn$
CREATE OR REPLACE FUNCTION @fnnsp@.@fnname@() RETURNS trigger
    LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
AS $body$
BEGIN
    IF TG_OP = 'UPDATE' THEN
        IF NOT coalesce(OLD.before IS NULL AND jsonb_typeof(OLD.after) = 'object' AND OLD.after ? '$redaction', false)
           AND NOT coalesce(NEW.before IS NULL AND jsonb_typeof(NEW.after) = 'object' AND NEW.after ? '$redaction', false)
           AND current_setting('pernix_audit.audit_trail_redact', true) = '1'
           AND (SELECT p.proowner FROM pg_proc p WHERE p.oid = @sig@::regprocedure)
               = (SELECT r.oid FROM pg_roles r WHERE r.rolname = current_user)
           AND to_jsonb(OLD) - ARRAY['before', 'after', 'description', 'comment']
               = to_jsonb(NEW) - ARRAY['before', 'after', 'description', 'comment']
        THEN
            RETURN NEW;
        END IF;
    END IF;
    RAISE EXCEPTION 'audit rows are append-only: % on % rejected', TG_OP, TG_TABLE_NAME
        USING ERRCODE = 'restrict_violation';
END
$body$
$fn$,
        '@sig@', pg_catalog.quote_literal(sig)),
        '@fnnsp@', pg_catalog.quote_ident(fn_nsp)),
        '@fnname@', pg_catalog.quote_ident(fn_name));
END
$do$;
