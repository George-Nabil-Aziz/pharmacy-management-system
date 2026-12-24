-- Roles and branch scope (US-01-08, US-01-10, US-02-09).
-- The permissions of the six system roles live in code (SystemRoles), so a release changes them everywhere at once and
-- OWNER always holds the whole catalog. A role_permissions table is added with custom roles (US-01-09).
CREATE TABLE identity.roles (
    id              uuid        PRIMARY KEY,
    organization_id uuid        NOT NULL,
    system_code     varchar(32),
    name_en         varchar(80) NOT NULL,
    name_ar         varchar(80) NOT NULL,
    is_system       boolean     NOT NULL,
    created_at      timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT uq_roles_org_id UNIQUE (organization_id, id),
    CONSTRAINT uq_roles_org_code UNIQUE (organization_id, system_code)
);

ALTER TABLE identity.users
    ADD COLUMN all_branches boolean NOT NULL DEFAULT false,
    ADD CONSTRAINT uq_users_org_id UNIQUE (organization_id, id);

CREATE TABLE identity.user_roles (
    organization_id uuid NOT NULL,
    user_id         uuid NOT NULL,
    role_id         uuid NOT NULL,
    PRIMARY KEY (user_id, role_id),
    FOREIGN KEY (organization_id, user_id) REFERENCES identity.users (organization_id, id),
    FOREIGN KEY (organization_id, role_id) REFERENCES identity.roles (organization_id, id)
);
CREATE INDEX ix_user_roles_role ON identity.user_roles (organization_id, role_id);

CREATE TABLE identity.user_branches (
    organization_id uuid    NOT NULL,
    user_id         uuid    NOT NULL,
    branch_id       uuid    NOT NULL,
    is_default      boolean NOT NULL,
    PRIMARY KEY (user_id, branch_id),
    FOREIGN KEY (organization_id, user_id) REFERENCES identity.users (organization_id, id),
    FOREIGN KEY (organization_id, branch_id) REFERENCES org.branches (organization_id, id)
);
CREATE UNIQUE INDEX uq_user_branches_default ON identity.user_branches (user_id) WHERE is_default;
CREATE INDEX ix_user_branches_branch ON identity.user_branches (organization_id, branch_id);

-- Databases provisioned before this script: until now only provisioning created users, so every existing user is the Owner.
INSERT INTO identity.roles (id, organization_id, system_code, name_en, name_ar, is_system)
SELECT gen_random_uuid(), o.organization_id, r.code, r.name_en, r.name_ar, true
FROM (SELECT DISTINCT organization_id FROM identity.users) o
CROSS JOIN (VALUES ('OWNER', 'Owner', 'المالك'), ('MANAGER', 'Manager', 'المدير'), ('PHARMACIST', 'Pharmacist', 'الصيدلي'),
                   ('CASHIER', 'Cashier', 'الكاشير'), ('INVENTORY', 'Inventory keeper', 'أمين المخزن'), ('ACCOUNTANT', 'Accountant', 'المحاسب')
           ) AS r (code, name_en, name_ar);
INSERT INTO identity.user_roles (organization_id, user_id, role_id)
SELECT u.organization_id, u.id, r.id FROM identity.users u JOIN identity.roles r ON r.organization_id = u.organization_id AND r.system_code = 'OWNER';
UPDATE identity.users SET all_branches = true;
