-- Every print of an invoice (US-06-16, US-06-17). Number 0 is the original; the others are marked as copies.
CREATE TABLE sales.sale_print_records (
    id              uuid        PRIMARY KEY,
    organization_id uuid        NOT NULL,
    sale_id         uuid        NOT NULL,
    copy_number     integer     NOT NULL CHECK (copy_number >= 0),
    format          varchar(20) NOT NULL CHECK (format IN ('Thermal80mm', 'A4')),
    language        varchar(2)  NOT NULL CHECK (language IN ('ar', 'en')),
    printed_at      timestamptz NOT NULL,
    printed_by      uuid        NOT NULL,
    CONSTRAINT uq_sale_print_records_org_id UNIQUE (organization_id, id),
    CONSTRAINT uq_sale_print_records_copy UNIQUE (sale_id, copy_number),
    FOREIGN KEY (organization_id, sale_id) REFERENCES sales.sales (organization_id, id),
    FOREIGN KEY (organization_id, printed_by) REFERENCES identity.users (organization_id, id)
);
CREATE TRIGGER sale_print_records_no_update_delete BEFORE UPDATE OR DELETE ON sales.sale_print_records
    FOR EACH ROW EXECUTE FUNCTION sales.append_only();
CREATE TRIGGER sale_print_records_no_truncate BEFORE TRUNCATE ON sales.sale_print_records
    FOR EACH STATEMENT EXECUTE FUNCTION sales.append_only();
