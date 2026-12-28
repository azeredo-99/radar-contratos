-- Which version of the parser produced a contract's columns (ContractParser.Version). When the
-- parser changes how it reads the raw JSON, the next run re-reads the contracts of an older version
-- from their yearly file, even if the file and the JSON did not change. The raw JSON is not touched,
-- and a re-read is not recorded as a change in contract_changes: the source did not change.
-- Version 1 is every contract loaded before the text cleaning (TextCleaner).

ALTER TABLE contracts ADD COLUMN parse_version smallint NOT NULL DEFAULT 1;
