-- Apply to the separate Analytics database. The worker's role needs only DML access.
BEGIN;

DO $$
BEGIN
    IF to_regclass('public."AnalyticsOutboxMessages"') IS NOT NULL OR
       to_regclass('public."TaskRequests"') IS NOT NULL THEN
        RAISE EXCEPTION 'The analytics schema must be installed in a separate database';
    END IF;
END;
$$;

CREATE SCHEMA analytics;

-- Keep the receipt after purging event data so that a stale redelivery cannot restore it.
-- source_sequence_no fences out-of-order pre-revocation events even if consent is later re-granted.
CREATE TABLE analytics.event_receipts (
    event_id uuid PRIMARY KEY,
    disposition text NOT NULL CHECK (disposition IN ('delivered', 'revoked')),
    revoked_task_id integer,
    source_sequence_no bigint NOT NULL DEFAULT 0,
    recorded_at_utc timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,
    CHECK ((disposition = 'revoked') = (revoked_task_id IS NOT NULL))
);
CREATE INDEX event_receipts_revoked_task_seq
    ON analytics.event_receipts (revoked_task_id, source_sequence_no DESC)
    WHERE disposition = 'revoked';

CREATE TABLE analytics.events (
    event_id uuid PRIMARY KEY REFERENCES analytics.event_receipts(event_id),
    event_type varchar(96) NOT NULL,
    schema_version integer NOT NULL CHECK (schema_version > 0),
    aggregate_type varchar(32) NOT NULL,
    aggregate_id integer NOT NULL CHECK (aggregate_id > 0),
    occurred_at_utc timestamptz NOT NULL,
    correlation_id uuid NOT NULL,
    causation_id uuid NOT NULL,
    source_task_id integer NOT NULL CHECK (source_task_id > 0),
    source_sequence_no bigint NOT NULL,
    source_type varchar(48) NOT NULL,
    source_key varchar(48) NOT NULL,
    payload jsonb NOT NULL CHECK (jsonb_typeof(payload) = 'object')
);
CREATE INDEX events_source_task_id ON analytics.events (source_task_id);

CREATE TABLE analytics.event_objects (
    event_id uuid NOT NULL REFERENCES analytics.events(event_id) ON DELETE CASCADE,
    object_type varchar(32) NOT NULL,
    object_id integer NOT NULL CHECK (object_id > 0),
    qualifier varchar(32) NOT NULL,
    PRIMARY KEY (event_id, object_type, object_id, qualifier)
);

COMMIT;
