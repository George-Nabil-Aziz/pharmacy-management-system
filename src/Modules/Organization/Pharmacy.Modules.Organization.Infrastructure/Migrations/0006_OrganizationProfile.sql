-- Profile fields of the organization and the branch (US-02-05, US-02-06). "name" is the Arabic name. The new columns are
-- nullable because provisioning does not ask for them; the API requires the mandatory ones on the first update.
ALTER TABLE org.organizations
    ALTER COLUMN legal_name TYPE varchar(250),
    ADD COLUMN name_en                        varchar(150),
    ADD COLUMN tax_registration_number        varchar(20),
    ADD COLUMN commercial_registration_number varchar(30),
    ADD COLUMN governorate                    varchar(30),
    ADD COLUMN city                           varchar(100),
    ADD COLUMN address_line                   varchar(250),
    ADD COLUMN phone                          varchar(20),
    ADD COLUMN email                          varchar(254);

ALTER TABLE org.branches
    ADD COLUMN name_en             varchar(150),
    ADD COLUMN governorate         varchar(30),
    ADD COLUMN city                varchar(100),
    ADD COLUMN address_line        varchar(250),
    ADD COLUMN phone               varchar(20),
    ADD COLUMN email               varchar(254),
    ADD COLUMN license_number      varchar(50),
    ADD COLUMN license_issuer      varchar(150),
    ADD COLUMN license_expiry_date date;

-- Settings use xmin for the ETag like every other table, so the version column is not needed.
ALTER TABLE org.organization_settings
    DROP COLUMN version,
    ADD FOREIGN KEY (organization_id) REFERENCES org.organizations (id);
ALTER TABLE org.branch_settings
    DROP COLUMN version,
    ADD FOREIGN KEY (organization_id, branch_id) REFERENCES org.branches (organization_id, id);
