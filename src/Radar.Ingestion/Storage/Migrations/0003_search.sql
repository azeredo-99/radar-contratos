-- What the search index needs: which contracts changed in which run, and entity name search.

-- The last run that inserted, changed, brought back or marked missing a contract.
ALTER TABLE contracts ADD COLUMN touched_run_id bigint REFERENCES ingestion_runs (id);
UPDATE contracts SET touched_run_id = greatest(changed_run_id, missing_since_run_id);
ALTER TABLE contracts ALTER COLUMN touched_run_id SET NOT NULL;
CREATE INDEX contracts_touched_run_idx ON contracts (touched_run_id);

-- The state of the search index, so each run indexes only what changed since the last one.
CREATE TABLE search_index_state (
    alias           text        PRIMARY KEY,
    index_name      text        NOT NULL,
    indexed_run_id  bigint      NOT NULL,
    indexed_at      timestamptz NOT NULL DEFAULT now(),
    document_count  bigint      NOT NULL
);

CREATE EXTENSION IF NOT EXISTS pg_trgm;
CREATE INDEX entity_names_name_trgm_idx ON entity_names USING gin (name gin_trgm_ops);
