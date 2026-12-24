-- Suppliers and their contacts (US-05-01, US-05-02, US-05-03): organization-level, shared by all branches.
CREATE SCHEMA procurement;

-- Last number used for generated codes (SUP-NNNNN).
CREATE TABLE procurement.supplier_counters (
    organization_id uuid    PRIMARY KEY REFERENCES org.organizations (id),
    last_value      integer NOT NULL
);

CREATE TABLE procurement.suppliers (
    id                             uuid         PRIMARY KEY,
    organization_id                uuid         NOT NULL REFERENCES org.organizations (id),
    code                           varchar(20)  NOT NULL,
    name_ar                        varchar(200),
    name_en                        varchar(200),
    tax_registration_number        varchar(9),
    commercial_registration_number varchar(50),
    payment_terms_days             smallint     NOT NULL DEFAULT 0 CHECK (payment_terms_days BETWEEN 0 AND 365),
    credit_limit                   numeric(19,2) CHECK (credit_limit >= 0),
    phone                          varchar(16),
    email                          varchar(254),
    address                        varchar(500),
    notes                          varchar(1000),
    -- Folded code, names, tax number and phone (SearchText.Normalize), one per line.
    search_text                    text         NOT NULL,
    is_active                      boolean      NOT NULL DEFAULT true,
    deactivated_at                 timestamptz,
    deactivation_reason            varchar(500),
    created_at                     timestamptz  NOT NULL,
    created_by                     uuid         NOT NULL,
    updated_at                     timestamptz  NOT NULL,
    updated_by                     uuid         NOT NULL,
    CONSTRAINT uq_suppliers_org_id UNIQUE (organization_id, id),
    CONSTRAINT ck_suppliers_name CHECK (name_ar IS NOT NULL OR name_en IS NOT NULL),
    CONSTRAINT ck_suppliers_deactivated CHECK (is_active = (deactivated_at IS NULL)),
    FOREIGN KEY (organization_id, created_by) REFERENCES identity.users (organization_id, id),
    FOREIGN KEY (organization_id, updated_by) REFERENCES identity.users (organization_id, id)
);
CREATE UNIQUE INDEX uq_suppliers_code ON procurement.suppliers (organization_id, upper(code));
CREATE UNIQUE INDEX uq_suppliers_tax_number ON procurement.suppliers (organization_id, tax_registration_number) WHERE tax_registration_number IS NOT NULL;

CREATE TABLE procurement.supplier_contacts (
    id              uuid         PRIMARY KEY,
    organization_id uuid         NOT NULL,
    supplier_id     uuid         NOT NULL,
    name            varchar(100) NOT NULL,
    job_title       varchar(100),
    phone           varchar(16),
    email           varchar(254),
    notes           varchar(500),
    is_primary      boolean      NOT NULL,
    created_at      timestamptz  NOT NULL,
    CONSTRAINT uq_supplier_contacts_org_id UNIQUE (organization_id, id),
    FOREIGN KEY (organization_id, supplier_id) REFERENCES procurement.suppliers (organization_id, id)
);
CREATE INDEX ix_supplier_contacts_supplier ON procurement.supplier_contacts (organization_id, supplier_id);
CREATE UNIQUE INDEX uq_supplier_contacts_primary ON procurement.supplier_contacts (supplier_id) WHERE is_primary;
