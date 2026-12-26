-- Email alerts for a saved search (RF-09, CA-08). There are no accounts: an alert is an email
-- address and a search. The confirmation link carries a random secret, of which only the SHA-256
-- is stored. The link to cancel is signed with a server key, so it needs no stored secret.
-- Cancelling deletes the alert and its address; unconfirmed alerts are deleted after a week.

CREATE TABLE alerts (
    id                   bigint      GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    email                text        NOT NULL CHECK (length(email) <= 254),
    query                text        NOT NULL,   -- the search's filters, as a normalised query string
    created_at           timestamptz NOT NULL DEFAULT now(),
    confirmation_sent_at timestamptz NOT NULL DEFAULT now(),
    confirm_token_hash   bytea       UNIQUE,     -- cleared once the alert is confirmed
    confirmed_at         timestamptz,
    -- Contracts first loaded after this run are new for this alert.
    last_run_id          bigint      REFERENCES ingestion_runs (id),
    UNIQUE (email, query)
);

CREATE INDEX alerts_confirmed_idx ON alerts (id) WHERE confirmed_at IS NOT NULL;

-- One row per alert and run, written before the email is sent: a run never sends an alert twice,
-- even if the worker stops halfway and starts again (RF-09).
CREATE TABLE alert_deliveries (
    alert_id        bigint      NOT NULL REFERENCES alerts (id) ON DELETE CASCADE,
    run_id          bigint      NOT NULL REFERENCES ingestion_runs (id),
    status          text        NOT NULL CHECK (status IN ('sending', 'sent', 'nothing_new', 'failed')),
    contract_count  bigint      NOT NULL DEFAULT 0,
    created_at      timestamptz NOT NULL DEFAULT now(),
    finished_at     timestamptz,
    error           text,
    PRIMARY KEY (alert_id, run_id)
);
