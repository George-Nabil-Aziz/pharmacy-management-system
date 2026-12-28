-- Custom roles (US-01-09). The permissions of the system roles stay in code; only custom roles have rows in role_permissions.
ALTER TABLE identity.roles
    ADD COLUMN description          varchar(300),
    ADD COLUMN cloned_from_role_id  uuid,
    ADD COLUMN max_discount_percent numeric(5, 2) NOT NULL DEFAULT 0 CHECK (max_discount_percent BETWEEN 0 AND 100), -- system roles: setting RoleDiscountLimits
    ADD COLUMN updated_at           timestamptz   NOT NULL DEFAULT now(),
    ADD CONSTRAINT ck_roles_system CHECK (is_system = (system_code IS NOT NULL)),
    ADD CONSTRAINT fk_roles_cloned_from FOREIGN KEY (organization_id, cloned_from_role_id) REFERENCES identity.roles (organization_id, id) ON DELETE SET NULL (cloned_from_role_id);
CREATE UNIQUE INDEX uq_roles_org_name_en ON identity.roles (organization_id, lower(name_en));
CREATE UNIQUE INDEX uq_roles_org_name_ar ON identity.roles (organization_id, lower(name_ar));

CREATE TABLE identity.role_permissions (
    organization_id uuid         NOT NULL,
    role_id         uuid         NOT NULL,
    permission_code varchar(100) NOT NULL,
    PRIMARY KEY (role_id, permission_code),
    FOREIGN KEY (organization_id, role_id) REFERENCES identity.roles (organization_id, id) ON DELETE CASCADE
);
