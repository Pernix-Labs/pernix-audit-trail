CREATE SEQUENCE audit.audit_trail_id_seq AS bigint;
CREATE TABLE audit.audit_trail (
    id             bigint      NOT NULL DEFAULT nextval('audit.audit_trail_id_seq'::regclass),
    created_at     timestamptz NOT NULL,
    subject_type   text COLLATE "C" NOT NULL,
    subject_id     text COLLATE "C" NOT NULL,
    action         text        NOT NULL,
    actor_id       text        NOT NULL,
    actor_type     text,
    on_behalf_of   text,
    scope          text,
    correlation_id text,
    source         text,
    state_schema   integer     NOT NULL,
    description    text,
    comment        text,
    before         jsonb,
    after          jsonb,
    CONSTRAINT audit_trail_pkey PRIMARY KEY (created_at, id)
) PARTITION BY RANGE (created_at);
ALTER SEQUENCE audit.audit_trail_id_seq OWNED BY audit.audit_trail.id;
CREATE INDEX audit_trail_subject_idx      ON audit.audit_trail (subject_type, subject_id, created_at, id);
CREATE INDEX audit_trail_subject_type_idx ON audit.audit_trail (subject_type, created_at, id);
CREATE INDEX audit_trail_scope_idx        ON audit.audit_trail (scope, created_at, id);