-- Medicines with composition, organization price and price history (SPEC-03 §8.2). Stock, batches and actual cost belong to Inventory.
CREATE TABLE catalog.medicines (
    id                      uuid         PRIMARY KEY,
    organization_id         uuid         NOT NULL REFERENCES org.organizations (id),
    code                    varchar(20)  NOT NULL,
    trade_name_en           varchar(200) NOT NULL,
    trade_name_ar           varchar(200),
    generic_name            varchar(300),
    -- Written by the application with TextNormalizer (§13.1). search_text joins them with the ingredient names.
    normalized_name_en      text         NOT NULL,
    normalized_name_ar      text,
    normalized_generic_name text,
    search_text             text         NOT NULL DEFAULT '',
    category_id             uuid         NOT NULL,
    manufacturer_id         uuid,
    dosage_form_id          uuid         NOT NULL,
    tax_category_id         uuid         NOT NULL,
    strength_text           varchar(100),
    pack_size               integer      NOT NULL CHECK (pack_size BETWEEN 1 AND 10000),
    base_unit_name_en       varchar(30)  NOT NULL,
    base_unit_name_ar       varchar(30),
    allow_split_pack        boolean      NOT NULL DEFAULT false,
    pack_description        varchar(100),
    description_en          varchar(2000),
    description_ar          varchar(2000),
    prescription_class      varchar(24)  NOT NULL DEFAULT 'PrescriptionOnly' CHECK (prescription_class IN ('OTC', 'PrescriptionOnly', 'Controlled')),
    default_min_stock       integer      CHECK (default_min_stock BETWEEN 0 AND 1000000),
    storage_condition       varchar(32)  NOT NULL DEFAULT 'RoomTemperature' CHECK (storage_condition IN ('RoomTemperature', 'Refrigerated2To8C', 'Frozen')),
    protect_from_light      boolean      NOT NULL DEFAULT false,
    storage_instructions_en varchar(500),
    storage_instructions_ar varchar(500),
    -- Per base unit, for information only: valuation and COGS use the batch cost (BR-03-016).
    last_purchase_cost      numeric(19,4),
    last_purchase_cost_at   timestamptz,
    status                  varchar(8)   NOT NULL DEFAULT 'Active' CHECK (status IN ('Active', 'Inactive')),
    deactivated_at          timestamptz,
    deactivated_by          uuid,
    deactivation_reason     varchar(200),
    created_at              timestamptz  NOT NULL DEFAULT now(),
    created_by              uuid,
    updated_at              timestamptz,
    updated_by              uuid,
    CONSTRAINT ux_medicines_id UNIQUE (organization_id, id),
    CONSTRAINT ux_medicines_code UNIQUE (organization_id, code),
    CONSTRAINT fk_medicines_category FOREIGN KEY (organization_id, category_id) REFERENCES catalog.medicine_categories (organization_id, id),
    CONSTRAINT fk_medicines_manufacturer FOREIGN KEY (organization_id, manufacturer_id) REFERENCES catalog.manufacturers (organization_id, id),
    CONSTRAINT fk_medicines_dosage_form FOREIGN KEY (organization_id, dosage_form_id) REFERENCES catalog.dosage_forms (organization_id, id),
    CONSTRAINT fk_medicines_tax_category FOREIGN KEY (organization_id, tax_category_id) REFERENCES catalog.tax_categories (organization_id, id)
);
CREATE INDEX ix_medicines_name ON catalog.medicines (organization_id, normalized_name_en);          -- possible duplicates, default sort
CREATE INDEX ix_medicines_category ON catalog.medicines (organization_id, category_id);             -- list filter, "in use" check
CREATE INDEX ix_medicines_manufacturer ON catalog.medicines (organization_id, manufacturer_id);     -- list filter, "in use" check

CREATE TABLE catalog.medicine_ingredients (
    organization_id      uuid          NOT NULL,
    medicine_id          uuid          NOT NULL,
    active_ingredient_id uuid          NOT NULL,
    strength_value       numeric(12,4) NOT NULL CHECK (strength_value > 0),
    strength_unit        varchar(16)   NOT NULL,
    sort_order           integer       NOT NULL,
    PRIMARY KEY (organization_id, medicine_id, active_ingredient_id),
    CONSTRAINT fk_medicine_ingredients_medicine FOREIGN KEY (organization_id, medicine_id) REFERENCES catalog.medicines (organization_id, id) ON DELETE CASCADE,
    CONSTRAINT fk_medicine_ingredients_ingredient FOREIGN KEY (organization_id, active_ingredient_id) REFERENCES catalog.active_ingredients (organization_id, id)
);
CREATE INDEX ix_medicine_ingredients_ingredient ON catalog.medicine_ingredients (organization_id, active_ingredient_id);

-- Current organization price: one row per medicine.
CREATE TABLE catalog.medicine_prices (
    organization_id uuid          NOT NULL,
    medicine_id     uuid          NOT NULL,
    pack_price      numeric(19,4) NOT NULL CHECK (pack_price > 0),
    base_unit_price numeric(19,4) CHECK (base_unit_price > 0),
    updated_at      timestamptz   NOT NULL DEFAULT now(),
    updated_by      uuid,
    PRIMARY KEY (organization_id, medicine_id),
    CONSTRAINT fk_medicine_prices_medicine FOREIGN KEY (organization_id, medicine_id) REFERENCES catalog.medicines (organization_id, id) ON DELETE CASCADE
);

-- Every price change (BR-03-009). branch_id is null for the organization price; new_pack_price is null when a branch override is removed.
CREATE TABLE catalog.medicine_price_history (
    id                  uuid          PRIMARY KEY,
    organization_id     uuid          NOT NULL,
    medicine_id         uuid          NOT NULL,
    branch_id           uuid,
    change_type         varchar(20)   NOT NULL CHECK (change_type IN ('Initial', 'Change', 'OverrideSet', 'OverrideRemoved')),
    old_pack_price      numeric(19,4),
    new_pack_price      numeric(19,4),
    old_base_unit_price numeric(19,4),
    new_base_unit_price numeric(19,4),
    reason              varchar(200),
    changed_at          timestamptz   NOT NULL DEFAULT now(),
    changed_by          uuid          NOT NULL,
    CONSTRAINT fk_medicine_price_history_medicine FOREIGN KEY (organization_id, medicine_id) REFERENCES catalog.medicines (organization_id, id) ON DELETE CASCADE,
    CONSTRAINT fk_medicine_price_history_branch FOREIGN KEY (organization_id, branch_id) REFERENCES org.branches (organization_id, id)
);
CREATE INDEX ix_medicine_price_history_medicine ON catalog.medicine_price_history (organization_id, medicine_id, changed_at DESC, id DESC);

-- Append-only. The one permitted delete is the cascade of hard-deleting an unreferenced medicine (SPEC-03 §13.3):
-- then the medicine row is already gone.
CREATE FUNCTION catalog.medicine_price_history_append_only() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'DELETE' AND NOT EXISTS (SELECT 1 FROM catalog.medicines WHERE id = OLD.medicine_id) THEN
        RETURN OLD;
    END IF;
    RAISE EXCEPTION 'catalog.medicine_price_history is append-only (% is not allowed)', TG_OP USING ERRCODE = 'restrict_violation';
END;
$$;
CREATE TRIGGER medicine_price_history_no_change BEFORE UPDATE OR DELETE ON catalog.medicine_price_history
    FOR EACH ROW EXECUTE FUNCTION catalog.medicine_price_history_append_only();

-- Last generated MED-NNNNNN number. The row lock makes the numbers sequential without gaps.
CREATE TABLE catalog.medicine_code_counters (
    organization_id uuid    PRIMARY KEY REFERENCES org.organizations (id),
    last_value      integer NOT NULL
);
