-- Entity name search that ignores case and accents: «camara» finds «Câmara Municipal».
-- unaccent() is not immutable, so it is wrapped to be usable in an index (the dictionary is fixed).

CREATE EXTENSION IF NOT EXISTS unaccent;

CREATE FUNCTION search_folded(text) RETURNS text
    LANGUAGE sql IMMUTABLE PARALLEL SAFE STRICT
    RETURN public.unaccent('public.unaccent'::regdictionary, lower($1));

DROP INDEX entity_names_name_trgm_idx;
CREATE INDEX entity_names_folded_trgm_idx ON entity_names USING gin (search_folded(name) gin_trgm_ops);
