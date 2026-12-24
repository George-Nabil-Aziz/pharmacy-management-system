-- Completed sales with their lines, batches and payments (US-06-12, US-06-13, US-06-19). A sale is inserted once, complete.
-- Everything a receipt shows is copied, so later changes of names, prices, tax rates or costs never change a sale (BR-G-20).
CREATE TABLE sales.sales (
    id                      uuid          PRIMARY KEY,
    organization_id         uuid          NOT NULL,
    branch_id               uuid          NOT NULL,
    invoice_number          varchar(40)   NOT NULL,
    status                  varchar(20)   NOT NULL DEFAULT 'Completed' CHECK (status IN ('Completed', 'PartiallyReturned', 'Returned', 'Voided')),
    business_date           date          NOT NULL,
    completed_at            timestamptz   NOT NULL,
    cashier_user_id         uuid          NOT NULL,
    cashier_name            varchar(200)  NOT NULL,
    cash_session_id         uuid          NOT NULL,
    prices_include_tax      boolean       NOT NULL,
    gross_amount            numeric(19,2) NOT NULL CHECK (gross_amount >= 0),
    line_discount_total     numeric(19,2) NOT NULL CHECK (line_discount_total >= 0),
    invoice_discount_amount numeric(19,2) NOT NULL CHECK (invoice_discount_amount >= 0),
    net_amount              numeric(19,2) NOT NULL CHECK (net_amount >= 0),
    tax_amount              numeric(19,2) NOT NULL CHECK (tax_amount >= 0),
    total_amount            numeric(19,2) NOT NULL,
    discount_percent        numeric(5,2)  NOT NULL CHECK (discount_percent BETWEEN 0 AND 100), -- the highest of a line or the sale (BR-06-009)
    discount_override_id    uuid,
    discount_reason         varchar(250),
    seller                  jsonb         NOT NULL, -- pharmacy and branch as printed on the receipt
    voided_at               timestamptz,
    voided_by_user_id       uuid,
    void_reason             varchar(250),
    CONSTRAINT uq_sales_org_id UNIQUE (organization_id, id),
    CONSTRAINT uq_sales_branch_id UNIQUE (organization_id, branch_id, id),
    CONSTRAINT uq_sales_invoice_number UNIQUE (organization_id, branch_id, invoice_number),
    CONSTRAINT ck_sales_total CHECK (total_amount = net_amount + tax_amount),
    CONSTRAINT ck_sales_override_reason CHECK (discount_override_id IS NULL OR discount_reason IS NOT NULL),
    CONSTRAINT ck_sales_void CHECK (num_nonnulls(voided_at, voided_by_user_id, void_reason) = CASE status WHEN 'Voided' THEN 3 ELSE 0 END),
    FOREIGN KEY (organization_id, branch_id) REFERENCES org.branches (organization_id, id),
    FOREIGN KEY (organization_id, branch_id, cash_session_id) REFERENCES sales.cash_sessions (organization_id, branch_id, id),
    FOREIGN KEY (organization_id, cashier_user_id) REFERENCES identity.users (organization_id, id),
    FOREIGN KEY (organization_id, voided_by_user_id) REFERENCES identity.users (organization_id, id),
    FOREIGN KEY (organization_id, discount_override_id) REFERENCES identity.manager_overrides (organization_id, id)
);
CREATE INDEX ix_sales_branch_time ON sales.sales (organization_id, branch_id, completed_at DESC, id);
CREATE INDEX ix_sales_session ON sales.sales (organization_id, cash_session_id);

CREATE TABLE sales.sale_lines (
    id                           uuid          PRIMARY KEY,
    organization_id              uuid          NOT NULL,
    branch_id                    uuid          NOT NULL,
    sale_id                      uuid          NOT NULL,
    line_number                  integer       NOT NULL CHECK (line_number > 0),
    cart_line                    integer       NOT NULL CHECK (cart_line >= 0), -- several lines come from one cart line when its batches have different prices (BR-06-033)
    medicine_id                  uuid          NOT NULL,
    medicine_name_en             varchar(200)  NOT NULL,
    medicine_name_ar             varchar(200),
    is_rx_only                   boolean       NOT NULL,
    is_controlled                boolean       NOT NULL,
    unit                         varchar(10)   NOT NULL CHECK (unit IN ('Pack', 'BaseUnit')),
    pack_size                    integer       NOT NULL CHECK (pack_size > 0),
    base_unit_name_en            varchar(100)  NOT NULL,
    base_unit_name_ar            varchar(100),
    quantity                     integer       NOT NULL CHECK (quantity > 0),
    quantity_base_units          integer       NOT NULL,
    unit_price                   numeric(19,4) NOT NULL CHECK (unit_price >= 0),
    gross_amount                 numeric(19,2) NOT NULL CHECK (gross_amount >= 0),
    line_discount_amount         numeric(19,2) NOT NULL CHECK (line_discount_amount >= 0),
    invoice_discount_share       numeric(19,2) NOT NULL CHECK (invoice_discount_share >= 0),
    discount_amount_ex_tax       numeric(19,2) NOT NULL CHECK (discount_amount_ex_tax >= 0),
    net_amount                   numeric(19,2) NOT NULL CHECK (net_amount >= 0),
    tax_category_code            varchar(50)   NOT NULL,
    tax_rate_percent             numeric(5,2)  NOT NULL CHECK (tax_rate_percent BETWEEN 0 AND 100),
    tax_amount                   numeric(19,2) NOT NULL CHECK (tax_amount >= 0),
    total_amount                 numeric(19,2) NOT NULL,
    returned_quantity_base_units integer       NOT NULL DEFAULT 0, -- changed by returns, under the lock of the sale
    CONSTRAINT uq_sale_lines_org_id UNIQUE (organization_id, id),
    CONSTRAINT uq_sale_lines_number UNIQUE (sale_id, line_number),
    CONSTRAINT ck_sale_lines_quantity CHECK (quantity_base_units = CASE unit WHEN 'Pack' THEN quantity * pack_size ELSE quantity END),
    CONSTRAINT ck_sale_lines_total CHECK (total_amount = net_amount + tax_amount),
    CONSTRAINT ck_sale_lines_returned CHECK (returned_quantity_base_units BETWEEN 0 AND quantity_base_units),
    FOREIGN KEY (organization_id, branch_id, sale_id) REFERENCES sales.sales (organization_id, branch_id, id),
    FOREIGN KEY (organization_id, medicine_id) REFERENCES catalog.medicines (organization_id, id)
);
CREATE INDEX ix_sale_lines_medicine ON sales.sale_lines (organization_id, medicine_id);

-- Which batches a line came from, at the cost of that moment (BR-06-031). The stock movement has the same line and batch.
CREATE TABLE sales.sale_line_allocations (
    id                            uuid          PRIMARY KEY,
    organization_id               uuid          NOT NULL,
    sale_line_id                  uuid          NOT NULL,
    batch_id                      uuid          NOT NULL,
    batch_number                  varchar(40)   NOT NULL,
    expiry_date                   date          NOT NULL,
    quantity_base_units           integer       NOT NULL CHECK (quantity_base_units > 0),
    unit_cost                     numeric(19,4) NOT NULL CHECK (unit_cost >= 0),
    cost_amount                   numeric(19,2) GENERATED ALWAYS AS (round(quantity_base_units * unit_cost, 2)) STORED,
    returned_quantity_base_units  integer       NOT NULL DEFAULT 0, -- both changed by returns, under the lock of the sale
    restocked_quantity_base_units integer       NOT NULL DEFAULT 0,
    CONSTRAINT uq_sale_line_allocations_org_id UNIQUE (organization_id, id),
    CONSTRAINT uq_sale_line_allocations_batch UNIQUE (sale_line_id, batch_id),
    CONSTRAINT ck_sale_line_allocations_returned CHECK (0 <= restocked_quantity_base_units AND restocked_quantity_base_units <= returned_quantity_base_units
        AND returned_quantity_base_units <= quantity_base_units),
    FOREIGN KEY (organization_id, sale_line_id) REFERENCES sales.sale_lines (organization_id, id),
    FOREIGN KEY (organization_id, batch_id) REFERENCES inventory.batches (organization_id, id)
);
CREATE INDEX ix_sale_line_allocations_batch ON sales.sale_line_allocations (organization_id, batch_id);

-- Append-only: a void adds a negative row for each payment (BR-06-018). Card numbers are never stored (BR-06-012).
CREATE TABLE sales.payments (
    id                     uuid          PRIMARY KEY,
    organization_id        uuid          NOT NULL,
    sale_id                uuid          NOT NULL,
    sequence               integer       NOT NULL CHECK (sequence > 0),
    method                 varchar(10)   NOT NULL CHECK (method IN ('Cash', 'Card')),
    amount                 numeric(19,2) NOT NULL,
    tendered_amount        numeric(19,2),
    change_amount          numeric(19,2),
    terminal_reference     varchar(40),
    card_last4             char(4),
    reversal_of_payment_id uuid,
    created_at             timestamptz   NOT NULL,
    created_by             uuid          NOT NULL,
    CONSTRAINT uq_payments_org_id UNIQUE (organization_id, id),
    CONSTRAINT uq_payments_sequence UNIQUE (sale_id, sequence),
    CONSTRAINT uq_payments_reversal UNIQUE (reversal_of_payment_id),
    CONSTRAINT ck_payments_kind CHECK ((
        CASE WHEN reversal_of_payment_id IS NOT NULL THEN amount < 0 AND num_nonnulls(tendered_amount, change_amount) = 0
             WHEN method = 'Cash' THEN amount > 0 AND change_amount >= 0 AND tendered_amount = amount + change_amount AND num_nonnulls(terminal_reference, card_last4) = 0
             ELSE amount > 0 AND terminal_reference IS NOT NULL AND num_nonnulls(tendered_amount, change_amount) = 0 END) IS TRUE),
    FOREIGN KEY (organization_id, sale_id) REFERENCES sales.sales (organization_id, id),
    FOREIGN KEY (organization_id, reversal_of_payment_id) REFERENCES sales.payments (organization_id, id),
    FOREIGN KEY (organization_id, created_by) REFERENCES identity.users (organization_id, id)
);

-- A completed sale never changes (BR-06-016). Only the columns named in the trigger may: the status with the void, and what was returned.
CREATE FUNCTION sales.only_these_columns_change() RETURNS trigger AS $$
BEGIN
    IF TG_OP = 'UPDATE' AND to_jsonb(NEW) - TG_ARGV = to_jsonb(OLD) - TG_ARGV THEN
        RETURN NEW;
    END IF;
    RAISE EXCEPTION '%.% is immutable (% is not allowed)', TG_TABLE_SCHEMA, TG_TABLE_NAME, TG_OP USING ERRCODE = 'restrict_violation';
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER sales_immutable BEFORE UPDATE OR DELETE ON sales.sales
    FOR EACH ROW EXECUTE FUNCTION sales.only_these_columns_change('status', 'voided_at', 'voided_by_user_id', 'void_reason');
CREATE TRIGGER sales_final BEFORE UPDATE ON sales.sales
    FOR EACH ROW WHEN (OLD.status IN ('Voided', 'Returned')) EXECUTE FUNCTION sales.append_only();
CREATE TRIGGER sales_no_truncate BEFORE TRUNCATE ON sales.sales
    FOR EACH STATEMENT EXECUTE FUNCTION sales.append_only();
CREATE TRIGGER sale_lines_immutable BEFORE UPDATE OR DELETE ON sales.sale_lines
    FOR EACH ROW EXECUTE FUNCTION sales.only_these_columns_change('returned_quantity_base_units');
CREATE TRIGGER sale_lines_no_truncate BEFORE TRUNCATE ON sales.sale_lines
    FOR EACH STATEMENT EXECUTE FUNCTION sales.append_only();
CREATE TRIGGER sale_line_allocations_immutable BEFORE UPDATE OR DELETE ON sales.sale_line_allocations
    FOR EACH ROW EXECUTE FUNCTION sales.only_these_columns_change('returned_quantity_base_units', 'restocked_quantity_base_units', 'cost_amount'); -- cost_amount is generated, and a BEFORE trigger does not see it yet
CREATE TRIGGER sale_line_allocations_no_truncate BEFORE TRUNCATE ON sales.sale_line_allocations
    FOR EACH STATEMENT EXECUTE FUNCTION sales.append_only();
CREATE TRIGGER payments_no_update_delete BEFORE UPDATE OR DELETE ON sales.payments
    FOR EACH ROW EXECUTE FUNCTION sales.append_only();
CREATE TRIGGER payments_no_truncate BEFORE TRUNCATE ON sales.payments
    FOR EACH STATEMENT EXECUTE FUNCTION sales.append_only();
