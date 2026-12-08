-- Coverage from parsed bounds, not names: adopter multi-month partitions count.
CREATE FUNCTION audit_schema.audit_trail_month_covered(month_start timestamptz) RETURNS boolean
    LANGUAGE sql STABLE SECURITY INVOKER SET TimeZone = 'UTC'
AS $fn$
    SELECT EXISTS (
        SELECT 1
        FROM pg_catalog.pg_inherits i
        JOIN pg_catalog.pg_class c ON c.oid = i.inhrelid
        CROSS JOIN LATERAL pg_catalog.regexp_match(
            pg_catalog.pg_get_expr(c.relpartbound, c.oid),
            '^FOR VALUES FROM \(''([^'']*)''\) TO \(''([^'']*)''\)$') AS b(v)
        WHERE i.inhparent = 'audit_trail'::regclass
          AND b.v[1]::timestamptz <= month_start
          AND b.v[2]::timestamptz >= month_start + interval '1 month'
    )
$fn$;

CREATE FUNCTION audit_schema.audit_trail_partition_headroom() RETURNS integer
    LANGUAGE plpgsql STABLE SECURITY INVOKER SET TimeZone = 'UTC'
AS $fn$
DECLARE
    months integer := 0;
    m timestamptz := date_trunc('month', now()) + interval '1 month';
BEGIN
    WHILE months < 1200 AND audit_schema.audit_trail_month_covered(m) LOOP
        months := months + 1;
        m := m + interval '1 month';
    END LOOP;
    RETURN months;
END
$fn$;

CREATE FUNCTION audit_schema.audit_trail_create_partitions(months_ahead integer) RETURNS integer
    LANGUAGE plpgsql VOLATILE SECURITY INVOKER SET TimeZone = 'UTC'
AS $fn$
DECLARE
    parent regclass := 'audit_trail'::regclass;
    parent_schema name;
    truncate_function regproc;
    m timestamptz;
    partition_name text;
    created integer := 0;
BEGIN
    IF months_ahead IS NULL OR months_ahead < 0 OR months_ahead > 120 THEN
        RAISE EXCEPTION 'months_ahead must be between 0 and 120, got %', coalesce(months_ahead::text, 'NULL')
            USING ERRCODE = 'invalid_parameter_value';
    END IF;

    LOCK TABLE audit_trail IN SHARE UPDATE EXCLUSIVE MODE;

    SELECT n.nspname INTO parent_schema
    FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
    WHERE c.oid = parent;

    -- Statement triggers are not cloned to partitions.
    SELECT t.tgfoid::regproc INTO truncate_function
    FROM pg_catalog.pg_trigger t
    WHERE t.tgrelid = parent AND t.tgname = lower('audit_trail_no_truncate');

    FOR k IN 0..months_ahead LOOP
        m := date_trunc('month', now()) + make_interval(months => k);
        IF NOT audit_schema.audit_trail_month_covered(m) THEN
            partition_name := lower('audit_trail_') || to_char(m, 'YYYY_MM');
            EXECUTE format('CREATE TABLE %I.%I PARTITION OF %s FOR VALUES FROM (%L) TO (%L)',
                parent_schema, partition_name, parent, m, m + interval '1 month');
            IF truncate_function IS NOT NULL THEN
                EXECUTE format('CREATE TRIGGER %I BEFORE TRUNCATE ON %I.%I FOR EACH STATEMENT EXECUTE FUNCTION %s()',
                    lower('audit_trail_no_truncate'), parent_schema, partition_name, truncate_function);
            END IF;
            created := created + 1;
        END IF;
    END LOOP;

    RETURN created;
END
$fn$;
