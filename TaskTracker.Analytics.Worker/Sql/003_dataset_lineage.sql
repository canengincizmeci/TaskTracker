BEGIN;

CREATE TABLE analytics.dataset_lineage_builds (
    dataset_build_id uuid PRIMARY KEY,
    lineage_contract varchar(48) NOT NULL CHECK (length(lineage_contract) > 0),
    lineage_schema_version integer NOT NULL CHECK (lineage_schema_version > 0),
    hash_spec_version varchar(64) NOT NULL CHECK (length(hash_spec_version) > 0),
    dataset_contract_version varchar(64) NOT NULL CHECK (length(dataset_contract_version) > 0),
    created_at_utc timestamptz NOT NULL DEFAULT clock_timestamp(),
    requester_user_id integer NOT NULL CHECK (requester_user_id > 0),
    workspace_id integer CHECK (workspace_id > 0),
    source_task_id integer CHECK (source_task_id > 0),
    scope_kind varchar(24) NOT NULL CHECK (scope_kind IN ('user', 'workspace', 'task', 'workspace_task')),
    workspace_key varchar(64),
    task_key varchar(64),
    scope_hash varchar(64) NOT NULL,
    pinned_knowledge_checkpoint_id uuid,
    expected_checkpoint_count integer NOT NULL CHECK (expected_checkpoint_count >= 0),
    prediction_at_utc timestamptz,
    label_cutoff_at_utc timestamptz,
    consent_epoch_sha256 text NOT NULL,
    event_schema_version integer NOT NULL CHECK (event_schema_version > 0),
    projection_schema_version integer CHECK (projection_schema_version > 0),
    feature_contract varchar(64) NOT NULL,
    feature_schema_version integer NOT NULL CHECK (feature_schema_version > 0),
    label_contract varchar(64),
    label_schema_version integer CHECK (label_schema_version > 0),
    builder_version varchar(128) NOT NULL,
    source_event_count integer NOT NULL CHECK (source_event_count >= 0),
    source_event_membership_sha256 varchar(64) NOT NULL,
    source_payload_sha256 varchar(64) NOT NULL,
    row_count integer NOT NULL CHECK (row_count >= 0),
    dataset_content_sha256 varchar(64) NOT NULL,
    quality_summary jsonb NOT NULL CHECK (jsonb_typeof(quality_summary) = 'object'),
    eligibility_summary jsonb NOT NULL CHECK (jsonb_typeof(eligibility_summary) = 'object'),
    signature_hmac_sha256 varchar(64) NOT NULL,
    CHECK ((scope_kind IN ('workspace', 'workspace_task')) = (workspace_id IS NOT NULL)),
    CHECK ((scope_kind IN ('workspace', 'workspace_task')) = (workspace_key IS NOT NULL)),
    CHECK ((scope_kind IN ('task', 'workspace_task')) = (source_task_id IS NOT NULL)),
    CHECK ((scope_kind IN ('task', 'workspace_task')) = (task_key IS NOT NULL)),
    CHECK ((expected_checkpoint_count = 1) = (pinned_knowledge_checkpoint_id IS NOT NULL)),
    CHECK (prediction_at_utc IS NOT NULL OR label_cutoff_at_utc IS NOT NULL)
);
CREATE INDEX dataset_lineage_builds_scope_idx
    ON analytics.dataset_lineage_builds (requester_user_id, workspace_id, source_task_id, created_at_utc DESC);

-- Deleting a checkpoint cascades here while expected_checkpoint_count on the build detects the loss.
CREATE TABLE analytics.dataset_lineage_checkpoints (
    dataset_build_id uuid NOT NULL REFERENCES analytics.dataset_lineage_builds(dataset_build_id) ON DELETE CASCADE,
    checkpoint_ordinal integer NOT NULL CHECK (checkpoint_ordinal >= 0),
    checkpoint_id uuid NOT NULL REFERENCES analytics.knowledge_checkpoints(checkpoint_id) ON DELETE CASCADE,
    source_task_id integer NOT NULL CHECK (source_task_id > 0),
    task_key varchar(64) NOT NULL,
    pinned_cutoff_utc timestamptz NOT NULL,
    pinned_consent_epoch_sha256 text NOT NULL,
    pinned_event_count integer NOT NULL CHECK (pinned_event_count >= 0),
    pinned_event_set_sha256 varchar(64) NOT NULL,
    payload_sha256 varchar(64) NOT NULL,
    PRIMARY KEY (dataset_build_id, checkpoint_id),
    UNIQUE (dataset_build_id, checkpoint_ordinal),
    UNIQUE (dataset_build_id, source_task_id)
);
CREATE INDEX dataset_lineage_checkpoints_checkpoint_id_idx
    ON analytics.dataset_lineage_checkpoints (checkpoint_id);

CREATE TABLE analytics.dataset_lineage_rows (
    dataset_build_id uuid NOT NULL REFERENCES analytics.dataset_lineage_builds(dataset_build_id) ON DELETE CASCADE,
    row_index integer NOT NULL CHECK (row_index >= 0),
    checkpoint_id uuid NOT NULL,
    source_task_id integer NOT NULL CHECK (source_task_id > 0),
    subject_type varchar(16) NOT NULL CHECK (subject_type IN ('task', 'subtask')),
    subject_key varchar(64) NOT NULL,
    prediction_at_utc timestamptz NOT NULL,
    snapshot_event_id uuid REFERENCES analytics.event_receipts(event_id),
    creation_event_id uuid REFERENCES analytics.event_receipts(event_id),
    completion_event_id uuid REFERENCES analytics.event_receipts(event_id),
    quality_flags text[] NOT NULL,
    missingness_status varchar(32) NOT NULL,
    eligibility_policy varchar(64) NOT NULL,
    eligible boolean NOT NULL,
    eligibility_reason varchar(64) NOT NULL,
    row_content_sha256 varchar(64) NOT NULL,
    PRIMARY KEY (dataset_build_id, row_index),
    UNIQUE (dataset_build_id, subject_type, subject_key, prediction_at_utc),
    FOREIGN KEY (dataset_build_id, checkpoint_id)
        REFERENCES analytics.dataset_lineage_checkpoints(dataset_build_id, checkpoint_id) ON DELETE CASCADE
);

COMMIT;
