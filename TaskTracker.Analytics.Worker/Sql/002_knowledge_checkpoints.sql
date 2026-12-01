BEGIN;

-- An observation is written by a transaction that has already read the committed event.
CREATE TABLE analytics.event_availability (
    event_id uuid PRIMARY KEY REFERENCES analytics.events(event_id) ON DELETE CASCADE,
    available_at_utc timestamptz NOT NULL
);

CREATE TABLE analytics.knowledge_checkpoints (
    checkpoint_id uuid PRIMARY KEY,
    created_at_utc timestamptz NOT NULL DEFAULT clock_timestamp(),
    knowledge_cutoff_utc timestamptz NOT NULL,
    requester_user_id integer NOT NULL CHECK (requester_user_id > 0),
    source_task_id integer NOT NULL CHECK (source_task_id > 0),
    workspace_id integer CHECK (workspace_id > 0),
    consent_epoch_sha256 text NOT NULL,
    event_set_sha256 text NOT NULL,
    content_sha256 text NOT NULL,
    event_count integer NOT NULL CHECK (event_count >= 0),
    event_schema_version integer NOT NULL CHECK (event_schema_version > 0),
    projection_version integer NOT NULL CHECK (projection_version > 0),
    has_source_task_snapshot boolean NOT NULL,
    CHECK (knowledge_cutoff_utc <= created_at_utc)
);

-- Deleting a payload removes its membership. The checkpoint's original count/digests then
-- fail validation, even if the task later becomes eligible again.
CREATE TABLE analytics.knowledge_checkpoint_events (
    checkpoint_id uuid NOT NULL REFERENCES analytics.knowledge_checkpoints(checkpoint_id) ON DELETE CASCADE,
    event_id uuid NOT NULL REFERENCES analytics.event_availability(event_id) ON DELETE CASCADE,
    PRIMARY KEY (checkpoint_id, event_id)
);
CREATE INDEX knowledge_checkpoint_events_event_id ON analytics.knowledge_checkpoint_events (event_id);

COMMIT;
