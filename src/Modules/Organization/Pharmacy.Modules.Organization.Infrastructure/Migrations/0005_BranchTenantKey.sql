-- Target of the composite (organization_id, branch_id) foreign keys, so a row can never point at another organization's branch.
ALTER TABLE org.branches ADD CONSTRAINT uq_branches_org_id UNIQUE (organization_id, id);
