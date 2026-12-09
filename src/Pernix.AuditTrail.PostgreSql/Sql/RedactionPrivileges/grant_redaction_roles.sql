-- One DO block: a guard failure grants nothing, even when the migration tool runs without a transaction.
DO $do$
DECLARE
    app_oid     oid := 'audit_app_role'::regrole;
    definer_oid oid := 'audit_redaction_definer'::regrole;
    caller_oid  oid := 'audit_redaction_caller'::regrole;
    app         name := pg_catalog.pg_get_userbyid(app_oid);
    definer     name := pg_catalog.pg_get_userbyid(definer_oid);
    caller      name := pg_catalog.pg_get_userbyid(caller_oid);
    nsp         name;
    rel         name;
    redact      text;
    redact_oid  oid;
    owner_oid   oid;
BEGIN
    SELECT n.nspname, c.relname INTO nsp, rel
    FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
    WHERE c.oid = 'audit_trail'::regclass;

    redact := format('%I.%I(text, text, text[], boolean, text, text, timestamptz, text, text, text, text, text, text)',
        nsp, pg_catalog.lower('audit_trail_redact'));
    redact_oid := pg_catalog.to_regprocedure(redact);
    IF redact_oid IS NULL THEN
        RAISE EXCEPTION 'audit redaction privileges: % not found, apply mandatory V003 first', redact
            USING ERRCODE = 'object_not_in_prerequisite_state';
    END IF;

    IF pg_catalog.pg_has_role(app_oid, definer_oid, 'MEMBER') OR pg_catalog.pg_has_role(app_oid, caller_oid, 'MEMBER') THEN
        RAISE EXCEPTION 'audit redaction privileges: app role % is a member of definer role % or caller role %', app, definer, caller
            USING ERRCODE = 'invalid_grant_operation';
    END IF;
    IF pg_catalog.pg_has_role(definer_oid, app_oid, 'MEMBER') OR pg_catalog.pg_has_role(caller_oid, app_oid, 'MEMBER') THEN
        RAISE EXCEPTION 'audit redaction privileges: definer role % or caller role % is a member of app role %', definer, caller, app
            USING ERRCODE = 'invalid_grant_operation';
    END IF;
    IF pg_catalog.pg_has_role(caller_oid, definer_oid, 'MEMBER') THEN
        RAISE EXCEPTION 'audit redaction privileges: caller role % is a member of definer role %', caller, definer
            USING ERRCODE = 'invalid_grant_operation';
    END IF;
    IF (SELECT r.rolcanlogin FROM pg_catalog.pg_roles r WHERE r.oid = definer_oid) THEN
        RAISE EXCEPTION 'audit redaction privileges: definer role % can log in, create it NOLOGIN', definer
            USING ERRCODE = 'invalid_grant_operation';
    END IF;

    SELECT p.proowner INTO owner_oid FROM pg_catalog.pg_proc p WHERE p.oid = redact_oid;
    IF owner_oid = app_oid THEN
        RAISE EXCEPTION 'audit redaction privileges: % is owned by app role %', redact, app
            USING ERRCODE = 'invalid_grant_operation';
    END IF;

    -- The new owner needs CREATE on the function's schema. Grant it only for the transfer.
    IF owner_oid <> definer_oid THEN
        IF pg_catalog.has_schema_privilege(definer_oid, nsp, 'CREATE') THEN
            EXECUTE format('ALTER FUNCTION %s OWNER TO %I', redact, definer);
        ELSE
            EXECUTE format('GRANT CREATE ON SCHEMA %I TO %I', nsp, definer);
            EXECUTE format('ALTER FUNCTION %s OWNER TO %I', redact, definer);
            EXECUTE format('REVOKE CREATE ON SCHEMA %I FROM %I', nsp, definer);
        END IF;
    END IF;

    EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC, %I', redact, app);
    EXECUTE format('GRANT EXECUTE ON FUNCTION %s TO %I', redact, caller);

    EXECUTE format('GRANT USAGE ON SCHEMA %I TO %I, %I', nsp, definer, caller);

    EXECUTE format('REVOKE ALL ON %I.%I FROM %I, %I', nsp, rel, definer, caller);
    EXECUTE format('GRANT SELECT, INSERT, UPDATE (before, after, description, comment) ON %I.%I TO %I', nsp, rel, definer);
    EXECUTE format('GRANT USAGE ON SEQUENCE %I.%I TO %I', nsp, pg_catalog.lower('audit_trail_id_seq'), definer);
END
$do$;
