-- Reference data of the medicine catalog (SPEC-03 §8.2). normalized_* columns hold TextNormalizer output (§13.1).
-- Names are unique among active rows only, so a wrong entry can be deactivated and its name used again.
CREATE SCHEMA IF NOT EXISTS catalog;

CREATE TABLE catalog.manufacturers (
    id                 uuid         PRIMARY KEY,
    organization_id    uuid         NOT NULL REFERENCES org.organizations (id),
    name_en            varchar(150) NOT NULL,
    name_ar            varchar(150),
    normalized_name_en text         NOT NULL,
    normalized_name_ar text,
    country_code       char(2),
    is_active          boolean      NOT NULL DEFAULT true,
    created_at         timestamptz  NOT NULL DEFAULT now(),
    created_by         uuid,
    updated_at         timestamptz,
    updated_by         uuid,
    CONSTRAINT ux_manufacturers_id UNIQUE (organization_id, id)
);
CREATE UNIQUE INDEX ux_manufacturers_name_en ON catalog.manufacturers (organization_id, normalized_name_en) WHERE is_active;
CREATE UNIQUE INDEX ux_manufacturers_name_ar ON catalog.manufacturers (organization_id, normalized_name_ar) WHERE is_active;

CREATE TABLE catalog.active_ingredients (
    id                 uuid         PRIMARY KEY,
    organization_id    uuid         NOT NULL REFERENCES org.organizations (id),
    name_en            varchar(200) NOT NULL,
    name_ar            varchar(200),
    normalized_name_en text         NOT NULL,
    normalized_name_ar text,
    is_active          boolean      NOT NULL DEFAULT true,
    created_at         timestamptz  NOT NULL DEFAULT now(),
    created_by         uuid,
    updated_at         timestamptz,
    updated_by         uuid,
    CONSTRAINT ux_active_ingredients_id UNIQUE (organization_id, id)
);
CREATE UNIQUE INDEX ux_active_ingredients_name_en ON catalog.active_ingredients (organization_id, normalized_name_en) WHERE is_active;
CREATE UNIQUE INDEX ux_active_ingredients_name_ar ON catalog.active_ingredients (organization_id, normalized_name_ar) WHERE is_active;

CREATE TABLE catalog.dosage_forms (
    id                 uuid         PRIMARY KEY,
    organization_id    uuid         NOT NULL REFERENCES org.organizations (id),
    code               varchar(30)  NOT NULL,
    name_en            varchar(100) NOT NULL,
    name_ar            varchar(100),
    normalized_name_en text         NOT NULL,
    normalized_name_ar text,
    is_seeded          boolean      NOT NULL DEFAULT false,
    is_active          boolean      NOT NULL DEFAULT true,
    created_at         timestamptz  NOT NULL DEFAULT now(),
    created_by         uuid,
    updated_at         timestamptz,
    updated_by         uuid,
    CONSTRAINT ux_dosage_forms_id UNIQUE (organization_id, id),
    CONSTRAINT ux_dosage_forms_code UNIQUE (organization_id, code)
);

CREATE TABLE catalog.medicine_categories (
    id                 uuid         PRIMARY KEY,
    organization_id    uuid         NOT NULL REFERENCES org.organizations (id),
    parent_id          uuid,
    name_en            varchar(100) NOT NULL,
    name_ar            varchar(100),
    normalized_name_en text         NOT NULL,
    normalized_name_ar text,
    level              smallint     NOT NULL CHECK (level BETWEEN 1 AND 3),
    sort_order         integer      NOT NULL DEFAULT 0,
    is_active          boolean      NOT NULL DEFAULT true,
    created_at         timestamptz  NOT NULL DEFAULT now(),
    created_by         uuid,
    updated_at         timestamptz,
    updated_by         uuid,
    CONSTRAINT ux_medicine_categories_id UNIQUE (organization_id, id),
    CONSTRAINT fk_medicine_categories_parent FOREIGN KEY (organization_id, parent_id) REFERENCES catalog.medicine_categories (organization_id, id)
);
CREATE UNIQUE INDEX ux_medicine_categories_name_en ON catalog.medicine_categories (organization_id, parent_id, normalized_name_en) NULLS NOT DISTINCT WHERE is_active;
CREATE UNIQUE INDEX ux_medicine_categories_name_ar ON catalog.medicine_categories (organization_id, parent_id, normalized_name_ar) NULLS NOT DISTINCT WHERE is_active AND normalized_name_ar IS NOT NULL;

-- The default tax category is a flag here instead of a settings row, so the database guarantees one existing, active default.
CREATE TABLE catalog.tax_categories (
    id              uuid         PRIMARY KEY,
    organization_id uuid         NOT NULL REFERENCES org.organizations (id),
    code            varchar(20)  NOT NULL,
    name_en         varchar(100) NOT NULL,
    name_ar         varchar(100),
    rate_percent    numeric(5,2) NOT NULL CHECK (rate_percent BETWEEN 0 AND 100),
    requires_review boolean      NOT NULL DEFAULT false,
    is_default      boolean      NOT NULL DEFAULT false,
    is_active       boolean      NOT NULL DEFAULT true,
    created_at      timestamptz  NOT NULL DEFAULT now(),
    created_by      uuid,
    updated_at      timestamptz,
    updated_by      uuid,
    CONSTRAINT ux_tax_categories_id UNIQUE (organization_id, id),
    CONSTRAINT ux_tax_categories_code UNIQUE (organization_id, code),
    CONSTRAINT ck_tax_categories_default_is_active CHECK (is_active OR NOT is_default)
);
CREATE UNIQUE INDEX ux_tax_categories_default ON catalog.tax_categories (organization_id) WHERE is_default;

-- Start data of one organization (SPEC-03 §8.4): called at provisioning and, below, for organizations that already exist.
-- Arabic names are to be reviewed by a pharmacist. The 0% tax category is a placeholder until the tax advisor confirms (REG-06).
CREATE FUNCTION catalog.seed_organization(org uuid) RETURNS void LANGUAGE sql AS $$
    INSERT INTO catalog.dosage_forms (id, organization_id, code, name_en, name_ar, normalized_name_en, normalized_name_ar, is_seeded)
    SELECT gen_random_uuid(), org, f.code, f.en, f.ar, replace(lower(f.en), '-', ' '), translate(f.ar, 'أإآىةؤئ', 'ااايهوي'), true
    FROM (VALUES
        ('TABLET', 'Tablet', 'قرص'),
        ('FILM_COATED_TABLET', 'Film-coated tablet', 'قرص مغلف'),
        ('EFFERVESCENT_TABLET', 'Effervescent tablet', 'قرص فوار'),
        ('CAPSULE', 'Capsule', 'كبسولة'),
        ('SYRUP', 'Syrup', 'شراب'),
        ('SUSPENSION', 'Suspension', 'معلق'),
        ('SOLUTION', 'Oral solution', 'محلول فموي'),
        ('DROPS', 'Drops', 'نقط'),
        ('INJECTION', 'Injection', 'حقن'),
        ('CREAM', 'Cream', 'كريم'),
        ('OINTMENT', 'Ointment', 'مرهم'),
        ('GEL', 'Gel', 'جل'),
        ('SUPPOSITORY', 'Suppository', 'لبوس'),
        ('INHALER', 'Inhaler', 'بخاخة استنشاق'),
        ('SPRAY', 'Spray', 'بخاخ'),
        ('SACHET', 'Sachet', 'كيس'),
        ('LOZENGE', 'Lozenge', 'قرص استحلاب'),
        ('PATCH', 'Patch', 'لصقة'),
        ('OTHER', 'Other', 'أخرى')) AS f (code, en, ar);

    INSERT INTO catalog.tax_categories (id, organization_id, code, name_en, name_ar, rate_percent, requires_review, is_default)
    VALUES (gen_random_uuid(), org, 'DEFAULT', 'Default', 'افتراضي', 0, true, true);
$$;

SELECT catalog.seed_organization(id) FROM org.organizations;
