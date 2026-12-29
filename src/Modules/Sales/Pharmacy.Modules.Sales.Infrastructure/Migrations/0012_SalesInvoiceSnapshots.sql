-- The data of each invoice and return in a form that an electronic invoice can be made from later (US-06-30, REG-07). Nothing is sent
-- to anybody. A snapshot says nothing about the patient: no name, no prescription, no free text. Documents from before have none.
CREATE TABLE sales.invoice_snapshots (
    id                   uuid        PRIMARY KEY,
    organization_id      uuid        NOT NULL,
    branch_id            uuid        NOT NULL,
    document_type        varchar(20) NOT NULL CHECK (document_type IN ('Sale', 'SalesReturn')),
    sale_id              uuid        NOT NULL, -- of a return: the sale it belongs to
    sales_return_id      uuid,
    original_snapshot_id uuid,                 -- of a return: null when the sale is older than the snapshots
    document_number      varchar(40) NOT NULL,
    schema_version       integer     NOT NULL CHECK (schema_version > 0),
    content              jsonb       NOT NULL,
    e_invoice_status     varchar(20) NOT NULL DEFAULT 'NotApplicable' CHECK (e_invoice_status IN ('NotApplicable')), -- a later migration adds the states of a submission
    created_at           timestamptz NOT NULL,
    CONSTRAINT uq_invoice_snapshots_org_id UNIQUE (organization_id, id),
    CONSTRAINT ck_invoice_snapshots_return CHECK ((document_type = 'SalesReturn') = (sales_return_id IS NOT NULL) AND (original_snapshot_id IS NULL OR document_type = 'SalesReturn')),
    FOREIGN KEY (organization_id, branch_id, sale_id) REFERENCES sales.sales (organization_id, branch_id, id),
    FOREIGN KEY (organization_id, sales_return_id) REFERENCES sales.sales_returns (organization_id, id),
    FOREIGN KEY (organization_id, original_snapshot_id) REFERENCES sales.invoice_snapshots (organization_id, id)
);
CREATE UNIQUE INDEX uq_invoice_snapshots_sale ON sales.invoice_snapshots (organization_id, sale_id) WHERE document_type = 'Sale';
CREATE UNIQUE INDEX uq_invoice_snapshots_return ON sales.invoice_snapshots (organization_id, sales_return_id) WHERE document_type = 'SalesReturn';

CREATE TRIGGER invoice_snapshots_immutable BEFORE UPDATE OR DELETE ON sales.invoice_snapshots
    FOR EACH ROW EXECUTE FUNCTION sales.only_these_columns_change('e_invoice_status');
CREATE TRIGGER invoice_snapshots_no_truncate BEFORE TRUNCATE ON sales.invoice_snapshots
    FOR EACH STATEMENT EXECUTE FUNCTION sales.append_only();
