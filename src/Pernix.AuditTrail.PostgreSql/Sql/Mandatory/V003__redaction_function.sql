-- Objects are created through EXECUTE with @nsp@, @rel@ and @sig@ resolved here, so the SECURITY DEFINER body never
-- depends on search_path. Placeholders never match a render token.
DO $do$
DECLARE
    nsp  name;
    rel  name;
    sig  text;
    stmt text;
BEGIN
    SELECT n.nspname, c.relname INTO nsp, rel
    FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
    WHERE c.oid = 'audit_trail'::regclass;

    sig := pg_catalog.quote_ident(nsp) || '.' || pg_catalog.quote_ident(pg_catalog.lower('audit_trail_redact'))
        || '(text, text, text[], boolean, text, text, timestamptz, text, text, text, text, text, text)';

    FOREACH stmt IN ARRAY ARRAY[
$fn$
CREATE FUNCTION @nsp@.audit_trail_redact(
    subject_type   text,
    subject_id     text,
    paths          text[],
    clear_text     boolean,
    action         text,
    actor_id       text,
    created_at     timestamptz,
    actor_type     text DEFAULT NULL,
    on_behalf_of   text DEFAULT NULL,
    scope          text DEFAULT NULL,
    correlation_id text DEFAULT NULL,
    source         text DEFAULT NULL,
    comment        text DEFAULT NULL)
RETURNS integer
LANGUAGE plpgsql VOLATILE SECURITY DEFINER
SET search_path = pg_catalog, pg_temp
AS $body$
DECLARE
    v_subject_type   text        := $1;
    v_subject_id     text        := $2;
    v_paths          text[]      := coalesce($3, '{}'::text[]);
    v_clear_text     boolean     := $4;
    v_action         text        := $5;
    v_actor_id       text        := $6;
    v_created_at     timestamptz := $7;
    v_actor_type     text        := $8;
    v_on_behalf_of   text        := $9;
    v_scope          text        := $10;
    v_correlation_id text        := $11;
    v_source         text        := $12;
    v_comment        text        := $13;
    v_patterns       jsonb       := '[]'::jsonb;
    v_segments       jsonb;
    v_raw            text[];
    v_segment        text;
    v_path           text;
    v_rec            record;
    v_match          jsonb;
    v_target         text[];
    v_marker         jsonb;
    v_before         jsonb;
    v_after          jsonb;
    v_ids            bigint[]      := '{}';
    v_ats            timestamptz[] := '{}';
    v_befores        jsonb[]       := '{}';
    v_afters         jsonb[]       := '{}';
    v_rows           integer       := 0;
BEGIN
    IF v_subject_type IS NULL OR v_subject_type = '' THEN
        RAISE EXCEPTION 'audit_trail_redact: subject_type is null or empty' USING ERRCODE = 'invalid_parameter_value';
    END IF;
    IF v_subject_id IS NULL OR v_subject_id = '' THEN
        RAISE EXCEPTION 'audit_trail_redact: subject_id is null or empty' USING ERRCODE = 'invalid_parameter_value';
    END IF;
    IF v_clear_text IS NULL THEN
        RAISE EXCEPTION 'audit_trail_redact: clear_text is null' USING ERRCODE = 'invalid_parameter_value';
    END IF;
    IF v_action IS NULL OR v_action = '' THEN
        RAISE EXCEPTION 'audit_trail_redact: action is null or empty' USING ERRCODE = 'invalid_parameter_value';
    END IF;
    IF v_actor_id IS NULL OR v_actor_id = '' THEN
        RAISE EXCEPTION 'audit_trail_redact: actor_id is null or empty' USING ERRCODE = 'invalid_parameter_value';
    END IF;
    IF v_created_at IS NULL THEN
        RAISE EXCEPTION 'audit_trail_redact: created_at is null' USING ERRCODE = 'invalid_parameter_value';
    END IF;

    FOR i IN 1 .. coalesce(array_length(v_paths, 1), 0) LOOP
        v_path := v_paths[i];
        IF v_path IS NULL OR (v_path <> '' AND left(v_path, 1) <> '/') THEN
            RAISE EXCEPTION 'audit_trail_redact: paths[%] is not a JSON Pointer', i USING ERRCODE = 'invalid_parameter_value';
        END IF;
        v_segments := '[]'::jsonb;
        IF v_path <> '' THEN
            v_raw := regexp_split_to_array(substr(v_path, 2), '/');
            FOREACH v_segment IN ARRAY v_raw LOOP
                IF v_segment ~ '~([^01]|$)' THEN
                    RAISE EXCEPTION 'audit_trail_redact: paths[%] is not a JSON Pointer', i USING ERRCODE = 'invalid_parameter_value';
                END IF;
                v_segments := v_segments || to_jsonb(replace(replace(v_segment, '~1', '/'), '~0', '~'));
            END LOOP;
        END IF;
        v_patterns := v_patterns || jsonb_build_array(v_segments);
    END LOOP;

    IF jsonb_array_length(v_patterns) = 0 AND NOT v_clear_text THEN
        RAISE EXCEPTION 'audit_trail_redact: paths is empty and clear_text is false, nothing to redact'
            USING ERRCODE = 'invalid_parameter_value';
    END IF;

    PERFORM 1
    FROM @nsp@.@rel@ t
    WHERE t.subject_type = v_subject_type COLLATE "C" AND t.subject_id = v_subject_id COLLATE "C"
      AND NOT coalesce(t.before IS NULL AND jsonb_typeof(t.after) = 'object' AND t.after ? '$redaction', false)
    ORDER BY t.created_at, t.id
    FOR UPDATE;

    FOR v_rec IN
        WITH RECURSIVE
        src AS (
            SELECT t.id AS r_id, t.created_at AS r_at, t.before AS r_before, t.after AS r_after,
                   t.description AS r_description, t.comment AS r_comment
            FROM @nsp@.@rel@ t
            WHERE t.subject_type = v_subject_type COLLATE "C" AND t.subject_id = v_subject_id COLLATE "C"
              AND NOT coalesce(t.before IS NULL AND jsonb_typeof(t.after) = 'object' AND t.after ? '$redaction', false)
        ),
        doc AS (
            SELECT s.r_id, s.r_at, d.side, d.val
            FROM src s
            CROSS JOIN LATERAL (VALUES (0, s.r_before), (1, s.r_after)) AS d(side, val)
            WHERE d.val IS NOT NULL
        ),
        pat AS (
            SELECT (e.o - 1)::integer AS pi, e.segs, jsonb_array_length(e.segs) AS depth
            FROM jsonb_array_elements(v_patterns) WITH ORDINALITY AS e(segs, o)
        ),
        walk AS (
            SELECT d.r_id, d.r_at, d.side, p.pi, p.segs, p.depth, 0 AS lvl, '{}'::text[] AS pth, '{}'::text[] AS ord, d.val
            FROM doc d CROSS JOIN pat p
            UNION ALL
            SELECT w.r_id, w.r_at, w.side, w.pi, w.segs, w.depth, w.lvl + 1, w.pth || c.k, w.ord || c.o, c.v
            FROM walk w
            CROSS JOIN LATERAL (
                SELECT o.key AS k, o.key AS o, o.value AS v
                FROM jsonb_each(CASE WHEN jsonb_typeof(w.val) = 'object' THEN w.val END) AS o
                WHERE w.segs ->> w.lvl = '*' OR o.key = w.segs ->> w.lvl
                UNION ALL
                SELECT (a.o - 1)::text, lpad((a.o - 1)::text, 10, '0'), a.v
                FROM jsonb_array_elements(CASE WHEN jsonb_typeof(w.val) = 'array' THEN w.val END) WITH ORDINALITY AS a(v, o)
                WHERE w.segs ->> w.lvl = '*' OR (a.o - 1)::text = w.segs ->> w.lvl
            ) AS c
            WHERE w.lvl < w.depth
        ),
        hit AS (
            SELECT w.r_id, w.r_at, w.side, w.pi, w.pth, w.ord, w.val
            FROM walk w
            WHERE w.lvl = w.depth AND jsonb_typeof(w.val) <> 'null'
        ),
        kept AS (
            SELECT DISTINCT ON (h.r_id, h.r_at, h.side, h.pth) h.r_id, h.r_at, h.side, h.pi, h.pth, h.ord, h.val
            FROM hit h
            WHERE NOT EXISTS (
                SELECT 1 FROM hit d
                WHERE d.r_id = h.r_id AND d.r_at = h.r_at AND d.side = h.side
                  AND cardinality(d.pth) < cardinality(h.pth)
                  AND d.pth = h.pth[1:cardinality(d.pth)])
            ORDER BY h.r_id, h.r_at, h.side, h.pth, h.pi
        ),
        seq AS (
            SELECT k.*, row_number() OVER (ORDER BY k.r_at, k.r_id, k.side, k.ord COLLATE "C") AS occ
            FROM kept k
        ),
        firsts AS (
            SELECT s.pi, s.val, min(s.occ) AS first_occ
            FROM seq s
            GROUP BY s.pi, s.val
        ),
        ranked AS (
            SELECT f.pi, f.val, dense_rank() OVER (PARTITION BY f.pi ORDER BY f.first_occ) AS n
            FROM firsts f
        ),
        matched AS (
            SELECT k.r_id, k.r_at, k.side, jsonb_agg(jsonb_build_array(to_jsonb(k.pth), r.n)) AS matches
            FROM kept k JOIN ranked r ON r.pi = k.pi AND r.val = k.val
            GROUP BY k.r_id, k.r_at, k.side
        )
        SELECT s.r_id, s.r_at, s.r_before, s.r_after, s.r_description, s.r_comment,
               coalesce(pb.matches, '[]'::jsonb) AS before_matches, coalesce(pa.matches, '[]'::jsonb) AS after_matches
        FROM src s
        LEFT JOIN matched pb ON pb.r_id = s.r_id AND pb.r_at = s.r_at AND pb.side = 0
        LEFT JOIN matched pa ON pa.r_id = s.r_id AND pa.r_at = s.r_at AND pa.side = 1
        ORDER BY s.r_at, s.r_id
    LOOP
        v_before := v_rec.r_before;
        FOR v_match IN SELECT m FROM jsonb_array_elements(v_rec.before_matches) AS m LOOP
            v_target := ARRAY(SELECT jsonb_array_elements_text(v_match -> 0));
            v_marker := to_jsonb('$redacted:' || (v_match ->> 1));
            v_before := CASE WHEN cardinality(v_target) = 0 THEN v_marker ELSE jsonb_set(v_before, v_target, v_marker, false) END;
        END LOOP;

        v_after := v_rec.r_after;
        FOR v_match IN SELECT m FROM jsonb_array_elements(v_rec.after_matches) AS m LOOP
            v_target := ARRAY(SELECT jsonb_array_elements_text(v_match -> 0));
            v_marker := to_jsonb('$redacted:' || (v_match ->> 1));
            v_after := CASE WHEN cardinality(v_target) = 0 THEN v_marker ELSE jsonb_set(v_after, v_target, v_marker, false) END;
        END LOOP;

        IF v_before IS DISTINCT FROM v_rec.r_before OR v_after IS DISTINCT FROM v_rec.r_after
           OR (v_clear_text AND (v_rec.r_description IS NOT NULL OR v_rec.r_comment IS NOT NULL)) THEN
            v_ids := v_ids || v_rec.r_id;
            v_ats := v_ats || v_rec.r_at;
            v_befores := v_befores || v_before;
            v_afters := v_afters || v_after;
        END IF;
    END LOOP;

    PERFORM set_config('pernix_audit.audit_trail_redact', '1', true);
    UPDATE @nsp@.@rel@ t
    SET before = u.ub,
        after = u.ua,
        description = CASE WHEN v_clear_text THEN NULL ELSE t.description END,
        comment = CASE WHEN v_clear_text THEN NULL ELSE t.comment END
    FROM unnest(v_ids, v_ats, v_befores, v_afters) AS u(uid, uat, ub, ua)
    WHERE t.created_at = u.uat AND t.id = u.uid
      AND t.subject_type = v_subject_type COLLATE "C" AND t.subject_id = v_subject_id COLLATE "C";
    GET DIAGNOSTICS v_rows = ROW_COUNT;
    PERFORM set_config('pernix_audit.audit_trail_redact', '', true);

    INSERT INTO @nsp@.@rel@ (created_at, subject_type, subject_id, action, actor_id, actor_type, on_behalf_of, scope,
                             correlation_id, source, state_schema, description, comment, before, after)
    VALUES (v_created_at, v_subject_type, v_subject_id, v_action, v_actor_id, v_actor_type, v_on_behalf_of, v_scope,
            v_correlation_id, v_source, 1, NULL, v_comment, NULL,
            jsonb_build_object('$redaction',
                jsonb_build_object('paths', to_jsonb(v_paths), 'clear_text', v_clear_text, 'rows', v_rows)));

    RETURN v_rows;
END
$body$
$fn$,
$fn$
REVOKE ALL ON FUNCTION @sigtext@ FROM PUBLIC
$fn$,
$fn$
COMMENT ON FUNCTION @sigtext@ IS
'Redacts personal data from every row of one subject (exact subject_type and subject_id) in the caller''s transaction and returns the number of rows changed. '
'paths are JSON Pointers into before and after: "" is the whole snapshot, ~0 and ~1 escape ~ and /, a segment * matches every member or element. '
'Absent targets and JSON null stay as they are. Each matched value becomes the JSON string "$redacted:n", n numbered per path from 1 in order of first occurrence, equal values share n. '
'n is assigned over the rows present at the call: a later call does not unify rows added since with markers already written, so an equal value in a later row can get a new n. '
'A redacted object or array becomes that string, so its inner paths collapse into one change at its own path. A literal string "$redacted:n" in data reads the same as a marker. '
'Redacted rows may not deserialize into the original typed snapshot, because a redacted member or a whole snapshot becomes a marker string: read history as raw JSON or through the diff, and tolerate marker strings in typed reads. '
'clear_text true also sets description and comment to NULL. '
'Each call inserts one record row: before NULL, after {"$redaction": {"paths": [...], "clear_text": ..., "rows": n}}. '
'That shape is reserved: only this function inserts it and record rows are never redacted or cleared. '
'A second identical call changes nothing and returns 0. '
'Record paths and comment are never redactable and must hold no personal data: use * instead of member names that are personal values.'
$fn$,
$fn$
CREATE FUNCTION @nsp@.audit_trail_reserve_record() RETURNS trigger
    LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
AS $body$
BEGIN
    IF (SELECT p.proowner FROM pg_catalog.pg_proc p WHERE p.oid = @sig@::pg_catalog.regprocedure)
       = (SELECT r.oid FROM pg_catalog.pg_roles r WHERE r.rolname = current_user) THEN
        RETURN NEW;
    END IF;
    RAISE EXCEPTION 'audit redaction records ("$redaction" in after with no before) are written only by audit_trail_redact: insert on % rejected', TG_TABLE_NAME
        USING ERRCODE = 'insufficient_privilege';
END
$body$
$fn$,
$fn$
CREATE TRIGGER audit_trail_reserve_record BEFORE INSERT ON @nsp@.@rel@ FOR EACH ROW
    WHEN (NEW.before IS NULL AND jsonb_typeof(NEW.after) = 'object' AND NEW.after ? '$redaction')
    EXECUTE FUNCTION @nsp@.audit_trail_reserve_record()
$fn$
    ] LOOP
        EXECUTE replace(replace(replace(replace(stmt,
            '@sigtext@', sig),
            '@sig@', pg_catalog.quote_literal(sig)),
            '@nsp@', pg_catalog.quote_ident(nsp)),
            '@rel@', pg_catalog.quote_ident(rel));
    END LOOP;
END
$do$;
