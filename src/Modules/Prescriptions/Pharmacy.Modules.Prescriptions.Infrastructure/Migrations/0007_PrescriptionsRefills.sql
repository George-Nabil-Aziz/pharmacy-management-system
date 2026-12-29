-- Refills (US-08-19). refills_used is also the number of the present fill: 0 is the first one. The quantities of an item are those of
-- the present fill; what earlier fills got is in dispensing_records, which name their fill.
ALTER TABLE prescriptions.prescriptions
    ADD COLUMN refills_allowed integer NOT NULL DEFAULT 0 CHECK (refills_allowed BETWEEN 0 AND 11),
    ADD COLUMN refills_used    integer NOT NULL DEFAULT 0 CHECK (refills_used >= 0),
    ADD CONSTRAINT ck_prescriptions_refills CHECK (refills_used <= refills_allowed);
