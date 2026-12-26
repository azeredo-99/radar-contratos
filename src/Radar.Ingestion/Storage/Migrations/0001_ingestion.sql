-- Ingestion schema: runs, source files, contracts as published, their parties and their changes.

CREATE TABLE ingestion_runs (
    id           bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    trigger      text        NOT NULL,
    started_at   timestamptz NOT NULL DEFAULT now(),
    finished_at  timestamptz,
    status       text        NOT NULL CHECK (status IN ('running', 'succeeded', 'partial', 'failed', 'cancelled')),
    error        text
);

-- The last version of each yearly file that was loaded successfully.
CREATE TABLE source_files (
    year               int         PRIMARY KEY,
    resource_id        text        NOT NULL,
    url                text        NOT NULL,
    sha1               text        NOT NULL,
    size_bytes         bigint,
    source_modified_at timestamptz,
    loaded_run_id      bigint      NOT NULL REFERENCES ingestion_runs (id),
    loaded_at          timestamptz NOT NULL DEFAULT now(),
    contract_count     int         NOT NULL
);

-- What each run did with each yearly file.
CREATE TABLE ingestion_run_files (
    run_id        bigint NOT NULL REFERENCES ingestion_runs (id),
    year          int    NOT NULL,
    sha1          text   NOT NULL,
    status        text   NOT NULL CHECK (status IN ('loaded', 'skipped', 'failed')),
    read_count    int    NOT NULL DEFAULT 0,
    rejected      int    NOT NULL DEFAULT 0,
    inserted      int    NOT NULL DEFAULT 0,
    updated       int    NOT NULL DEFAULT 0,
    unchanged     int    NOT NULL DEFAULT 0,
    missing       int    NOT NULL DEFAULT 0,
    reappeared    int    NOT NULL DEFAULT 0,
    field_changes int    NOT NULL DEFAULT 0,
    problems      jsonb  NOT NULL DEFAULT '{}',
    rejections    jsonb  NOT NULL DEFAULT '{}',
    duration_ms   bigint NOT NULL DEFAULT 0,
    error         text,
    PRIMARY KEY (run_id, year)
);

CREATE TABLE contracts (
    id                   bigint  PRIMARY KEY,           -- idcontrato
    source_year          int     NOT NULL,              -- the yearly file it was last read from
    year                 int,                           -- Ano, as published
    procedure_id         bigint,
    procedure_type       text,
    object               text,
    description          text,
    contract_types       text[]  NOT NULL,
    published_on         date,
    signed_on            date,
    award_decided_on     date,
    closed_on            date,
    price                numeric,                       -- precoContratual
    base_price           numeric,                       -- precoBaseProcedimento
    effective_price      numeric,                       -- PrecoTotalEfetivo, only filled once closed
    execution_days       int,
    main_cpv             text,
    cpv_codes            text[]  NOT NULL,
    places               text[]  NOT NULL,
    regime               text,
    legal_basis          text,
    centralised          boolean,
    status               text,
    problems             text[]  NOT NULL,
    raw                  jsonb   NOT NULL,              -- the contract exactly as received
    raw_hash             bytea   NOT NULL,
    first_seen_run_id    bigint  NOT NULL REFERENCES ingestion_runs (id),
    changed_run_id       bigint  NOT NULL REFERENCES ingestion_runs (id),
    missing_since_run_id bigint  REFERENCES ingestion_runs (id)
);

CREATE INDEX contracts_source_year_idx ON contracts (source_year);
CREATE INDEX contracts_signed_on_idx ON contracts (signed_on);
CREATE INDEX contracts_main_cpv_idx ON contracts (main_cpv);

CREATE TABLE contract_parties (
    contract_id   bigint   NOT NULL REFERENCES contracts (id) ON DELETE CASCADE,
    role          text     NOT NULL CHECK (role IN ('authority', 'awardee')),
    position      smallint NOT NULL,
    nif           text,
    nif_status    text     NOT NULL CHECK (nif_status IN ('valid', 'invalid', 'missing', 'foreign')),
    country       text,
    name          text,
    is_individual boolean  NOT NULL,
    PRIMARY KEY (contract_id, role, position)
);

CREATE INDEX contract_parties_nif_idx ON contract_parties (nif) WHERE nif_status = 'valid' AND NOT is_individual;

-- Top-level fields that changed between two versions of a contract.
CREATE TABLE contract_changes (
    id          bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    contract_id bigint NOT NULL REFERENCES contracts (id) ON DELETE CASCADE,
    run_id      bigint NOT NULL REFERENCES ingestion_runs (id),
    field       text   NOT NULL,
    old_value   jsonb,
    new_value   jsonb
);

CREATE INDEX contract_changes_contract_idx ON contract_changes (contract_id);
CREATE INDEX contract_changes_run_idx ON contract_changes (run_id);
