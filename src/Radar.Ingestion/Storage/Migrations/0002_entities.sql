-- Entities identified by NIF (ADR-0003). Individuals and awardees without a usable
-- identifier never become entities (ADR-0004).

CREATE TABLE entities (
    id                  bigint  GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    country             text    NOT NULL,              -- PRT for Portuguese NIFs
    identifier          text    NOT NULL,              -- the NIF, or the foreign identifier as published
    display_name        text,
    name_count          int     NOT NULL DEFAULT 0,
    authority_contracts int     NOT NULL DEFAULT 0,
    authority_value     numeric NOT NULL DEFAULT 0,    -- sum of positive contract prices, as contracting authority
    awardee_contracts   int     NOT NULL DEFAULT 0,
    awardee_value       numeric NOT NULL DEFAULT 0,    -- sum of positive contract prices, as awardee
    first_signed_on     date,
    last_signed_on      date,
    UNIQUE (country, identifier)
);

-- Every spelling of an entity's name, with how often and when it was used.
CREATE TABLE entity_names (
    entity_id       bigint NOT NULL REFERENCES entities (id) ON DELETE CASCADE,
    name            text   NOT NULL,
    contract_count  int    NOT NULL,
    recent_count    int    NOT NULL,    -- contracts in the two years before the entity's latest one
    first_signed_on date,
    last_signed_on  date,
    PRIMARY KEY (entity_id, name)
);

ALTER TABLE contract_parties ADD COLUMN entity_id bigint REFERENCES entities (id);
CREATE INDEX contract_parties_entity_idx ON contract_parties (entity_id) WHERE entity_id IS NOT NULL;
DROP INDEX contract_parties_nif_idx;

ALTER TABLE ingestion_runs ADD COLUMN entities_duration_ms bigint;
