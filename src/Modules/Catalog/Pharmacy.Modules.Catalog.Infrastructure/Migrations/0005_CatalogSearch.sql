-- Search by normalized words and by trigram similarity (US-03-11, SPEC-03 §13.2).
CREATE EXTENSION IF NOT EXISTS pg_trgm;

-- pg_trgm ignores every letter that the database locale does not know. With the C locale that is all Arabic, so
-- trigrams are built from a Latin transcription, which works with any locale. Letters that are often confused in
-- spelling share a letter. The result only finds and ranks candidates; words are compared in the original text.
CREATE FUNCTION catalog.trigram_key(value text) RETURNS text LANGUAGE sql IMMUTABLE PARALLEL SAFE
RETURN translate(value,
    'ابتثجحخدذرزسشصضطظعغفقكلمنهويپڤچگء',
    'abtsghxdzrzscsdtzejfqklmnhwybvgg');

-- Stored, because computing them for every candidate row costs more than the search itself.
ALTER TABLE catalog.medicines
    ADD COLUMN search_key  text GENERATED ALWAYS AS (catalog.trigram_key(search_text)) STORED,
    ADD COLUMN name_en_key text GENERATED ALWAYS AS (catalog.trigram_key(normalized_name_en)) STORED,
    ADD COLUMN name_ar_key text GENERATED ALWAYS AS (catalog.trigram_key(normalized_name_ar)) STORED,
    ADD COLUMN generic_key text GENERATED ALWAYS AS (catalog.trigram_key(normalized_generic_name)) STORED;

CREATE INDEX ix_medicines_search_key ON catalog.medicines USING gin (search_key gin_trgm_ops);   -- words of all names
CREATE INDEX ix_medicines_name_en_key ON catalog.medicines USING gin (name_en_key gin_trgm_ops); -- similarity
CREATE INDEX ix_medicines_name_ar_key ON catalog.medicines USING gin (name_ar_key gin_trgm_ops); -- similarity
CREATE INDEX ix_medicines_generic_key ON catalog.medicines USING gin (generic_key gin_trgm_ops); -- similarity
