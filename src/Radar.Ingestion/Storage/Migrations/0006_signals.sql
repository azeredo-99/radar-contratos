-- Signals (RF-10): facts about a contract that are worth a second look, each with a written
-- definition (docs/adr/0008-signals.md and /sinais in the web app). A signal is not evidence of
-- wrongdoing. They are recomputed from the current contracts after each run.

CREATE TABLE contract_signals (
    contract_id  bigint NOT NULL REFERENCES contracts (id) ON DELETE CASCADE,
    signal       text   NOT NULL CHECK (signal IN ('direct_award_after_limit', 'single_bid')),
    details      jsonb  NOT NULL DEFAULT '{}',
    PRIMARY KEY (contract_id, signal)
);

CREATE INDEX contract_signals_signal_idx ON contract_signals (signal);

-- How many contracts each signal looked at and found, by year of signing: the signal page shows
-- a rate, not only a count.
CREATE TABLE signal_years (
    signal     text    NOT NULL,
    year       int     NOT NULL,
    evaluated  int     NOT NULL,
    flagged    int     NOT NULL,
    PRIMARY KEY (signal, year)
);
